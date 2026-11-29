using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;
using SmartVoiceAgent.Core.Interfaces;
using SmartVoiceAgent.Core.Models.Skills;
using SmartVoiceAgent.Infrastructure.Skills.Policy;

namespace SmartVoiceAgent.Infrastructure.Skills.BuiltIn.AgentTools;

public sealed class WebPageSkillExecutor : ISkillExecutor
{
    private const int DefaultTimeoutMilliseconds = 10000;
    private const int MaxTimeoutMilliseconds = 15000;
    private const int DefaultMaxLength = 6000;
    private const int MaxLength = 30000;
    private const int MaxRedirects = 5;

    // web.read_page strips markup before it applies maxLength, so it reads more raw characters than that.
    private const int MaxPageCharacters = 500000;

    private readonly HttpClient _httpClient;
    private readonly ISkillRegistry? _skillRegistry;
    private readonly Func<string, CancellationToken, Task<IPAddress[]>> _resolveHost;

    /// <param name="httpClient">A client that does not follow redirects itself; this executor follows them so
    /// every hop is checked.</param>
    /// <param name="skillRegistry">Supplies the runtime policy options.</param>
    /// <param name="resolveHost">Looks up a host's addresses; tests replace it.</param>
    public WebPageSkillExecutor(
        HttpClient httpClient,
        ISkillRegistry? skillRegistry = null,
        Func<string, CancellationToken, Task<IPAddress[]>>? resolveHost = null)
    {
        _httpClient = httpClient;
        _skillRegistry = skillRegistry;
        _resolveHost = resolveHost ?? ((host, token) => Dns.GetHostAddressesAsync(host, token));
    }

    public bool CanExecute(string skillId)
    {
        return skillId.Equals("web.fetch", StringComparison.OrdinalIgnoreCase)
            || skillId.Equals("web.read_page", StringComparison.OrdinalIgnoreCase);
    }

    public async Task<SkillResult> ExecuteAsync(
        SkillPlan plan,
        CancellationToken cancellationToken = default)
    {
        if (!CanExecute(plan.SkillId))
        {
            return SkillResult.Failed($"Unsupported web page skill: {plan.SkillId}");
        }

        var url = SkillPlanArgumentReader.GetString(plan, "url");
        var runtimeOptions = GetRuntimeOptions(plan.SkillId);
        var allowPrivateNetwork = GetRuntimeBool(runtimeOptions, SkillRuntimePolicyOptions.WebAllowPrivateNetwork);
        var validation = ValidateRequest(url, allowPrivateNetwork, runtimeOptions);
        if (validation is not null)
        {
            return validation;
        }

        var timeoutMilliseconds = Math.Clamp(
            SkillPlanArgumentReader.GetInt(plan, "timeoutMilliseconds", DefaultTimeoutMilliseconds),
            1000,
            MaxTimeoutMilliseconds);
        var maxLength = Math.Clamp(
            SkillPlanArgumentReader.GetInt(plan, "maxLength", DefaultMaxLength),
            1,
            MaxLength);

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(timeoutMilliseconds);

        try
        {
            var (response, failure) = await SendFollowingRedirectsAsync(
                url,
                allowPrivateNetwork,
                runtimeOptions,
                timeoutCts.Token);
            if (failure is not null)
            {
                return failure;
            }

            using (response)
            {
                if (!response!.IsSuccessStatusCode)
                {
                    return SkillResult.Failed(
                        $"Web request failed with status {(int)response.StatusCode} {response.ReasonPhrase}.",
                        SkillExecutionStatus.Failed,
                        "http_status");
                }

                var isReadPage = plan.SkillId.Equals("web.read_page", StringComparison.OrdinalIgnoreCase);
                // One character past the limit tells Truncate the page was longer; the rest is never downloaded.
                var body = await ReadBodyAsync(
                    response,
                    isReadPage ? MaxPageCharacters : maxLength + 1,
                    timeoutCts.Token);

                return isReadPage
                    ? SkillResult.Succeeded(FormatReadablePage(url, body, maxLength))
                    : SkillResult.Succeeded(FormatFetchResult(url, response, body, maxLength));
            }
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return SkillResult.Failed(
                $"Web request timed out after {timeoutMilliseconds} ms.",
                SkillExecutionStatus.TimedOut,
                "timeout");
        }
        catch (Exception ex)
        {
            return SkillResult.Failed(
                $"Web request failed: {ex.Message}",
                SkillExecutionStatus.Failed,
                "web_fetch_exception");
        }
    }

    private async Task<(HttpResponseMessage? Response, SkillResult? Failure)> SendFollowingRedirectsAsync(
        string url,
        bool allowPrivateNetwork,
        IReadOnlyDictionary<string, string> runtimeOptions,
        CancellationToken cancellationToken)
    {
        var current = new Uri(url);
        for (var redirects = 0; ; redirects++)
        {
            // The host is checked again on every hop, so a redirect cannot lead somewhere the first URL could not.
            var failure = redirects == 0 ? null : ValidateRequest(current.ToString(), allowPrivateNetwork, runtimeOptions);
            if (failure is null
                && !allowPrivateNetwork
                && await WebAddressGuard.ResolvesToBlockedAddressAsync(current.DnsSafeHost, _resolveHost, cancellationToken))
            {
                failure = SkillResult.Failed(
                    $"Private network and localhost URLs are blocked unless {SkillRuntimePolicyOptions.WebAllowPrivateNetwork} is true.",
                    SkillExecutionStatus.ValidationFailed,
                    "invalid_url");
            }

            if (failure is not null)
            {
                return (null, failure);
            }

            using var request = new HttpRequestMessage(HttpMethod.Get, current);
            request.Headers.UserAgent.ParseAdd("KamSkillRuntime/1.0");
            var response = await _httpClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
            if (response.StatusCode is not (HttpStatusCode.MovedPermanently or HttpStatusCode.Found
                or HttpStatusCode.SeeOther or HttpStatusCode.TemporaryRedirect or HttpStatusCode.PermanentRedirect)
                || response.Headers.Location is not { } location)
            {
                return (response, null);
            }

            response.Dispose();
            if (redirects >= MaxRedirects)
            {
                return (null, SkillResult.Failed(
                    $"The page redirected more than {MaxRedirects} times.",
                    SkillExecutionStatus.Failed,
                    "too_many_redirects"));
            }

            current = new Uri(current, location);
        }
    }

    private static async Task<string> ReadBodyAsync(HttpResponseMessage response, int maxCharacters, CancellationToken cancellationToken)
    {
        Encoding encoding;
        try
        {
            encoding = response.Content.Headers.ContentType?.CharSet is { Length: > 0 } charSet
                ? Encoding.GetEncoding(charSet.Trim('"'))
                : Encoding.UTF8;
        }
        catch (ArgumentException)
        {
            encoding = Encoding.UTF8;
        }

        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
        using var reader = new StreamReader(stream, encoding);
        var builder = new StringBuilder();
        var buffer = new char[4096];
        while (builder.Length < maxCharacters)
        {
            var read = await reader.ReadAsync(buffer.AsMemory(0, Math.Min(buffer.Length, maxCharacters - builder.Length)), cancellationToken);
            if (read == 0)
            {
                break;
            }

            builder.Append(buffer, 0, read);
        }

        return builder.ToString();
    }

    private IReadOnlyDictionary<string, string> GetRuntimeOptions(string skillId)
    {
        return _skillRegistry is not null
            && _skillRegistry.TryGet(skillId, out var manifest)
            && manifest is not null
            ? manifest.RuntimeOptions
            : new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
    }

    private static SkillResult? ValidateRequest(
        string url,
        bool allowPrivateNetwork,
        IReadOnlyDictionary<string, string> runtimeOptions)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri))
        {
            return SkillResult.Failed(
                "Argument 'url' must be an absolute URL.",
                SkillExecutionStatus.ValidationFailed,
                "invalid_url");
        }

        if (uri.Scheme is not ("http" or "https"))
        {
            return SkillResult.Failed(
                "Only http and https URLs are supported.",
                SkillExecutionStatus.ValidationFailed,
                "invalid_url");
        }

        if (!allowPrivateNetwork && IsPrivateNetworkTarget(uri.Host))
        {
            return SkillResult.Failed(
                $"Private network and localhost URLs are blocked unless {SkillRuntimePolicyOptions.WebAllowPrivateNetwork} is true.",
                SkillExecutionStatus.ValidationFailed,
                "invalid_url");
        }

        if (MatchesHostList(uri.Host, runtimeOptions, SkillRuntimePolicyOptions.WebBlockedHosts))
        {
            return SkillResult.Failed(
                "Web host blocked by runtime policy.",
                SkillExecutionStatus.PermissionDenied,
                "web_host_blocked");
        }

        var allowedHosts = GetRuntimeList(runtimeOptions, SkillRuntimePolicyOptions.WebAllowedHosts);
        if (allowedHosts.Count > 0 && !allowedHosts.Any(allowedHost => HostMatches(uri.Host, allowedHost)))
        {
            return SkillResult.Failed(
                "Web host is not in the configured allow list.",
                SkillExecutionStatus.PermissionDenied,
                "web_host_not_allowed");
        }

        return null;
    }

    private static bool MatchesHostList(
        string host,
        IReadOnlyDictionary<string, string> runtimeOptions,
        string key)
    {
        return GetRuntimeList(runtimeOptions, key)
            .Any(candidate => HostMatches(host, candidate));
    }

    private static IReadOnlyCollection<string> GetRuntimeList(
        IReadOnlyDictionary<string, string> runtimeOptions,
        string key)
    {
        return runtimeOptions.TryGetValue(key, out var value)
            ? SkillRuntimePolicyOptions.SplitList(value)
            : [];
    }

    private static bool GetRuntimeBool(
        IReadOnlyDictionary<string, string> runtimeOptions,
        string key)
    {
        return runtimeOptions.TryGetValue(key, out var value)
            && bool.TryParse(value, out var parsed)
            && parsed;
    }

    private static bool HostMatches(string host, string configuredHost)
    {
        var normalizedHost = host.Trim().TrimEnd('.').ToLowerInvariant();
        var normalizedConfiguredHost = NormalizeConfiguredHost(configuredHost);

        return normalizedConfiguredHost == "*"
            || normalizedHost.Equals(normalizedConfiguredHost, StringComparison.OrdinalIgnoreCase)
            || normalizedHost.EndsWith($".{normalizedConfiguredHost}", StringComparison.OrdinalIgnoreCase);
    }

    private static string NormalizeConfiguredHost(string configuredHost)
    {
        var candidate = configuredHost.Trim().TrimEnd('.');
        if (Uri.TryCreate(candidate, UriKind.Absolute, out var uri))
        {
            candidate = uri.Host;
        }

        return candidate.Trim().TrimEnd('.').ToLowerInvariant();
    }

    private static bool IsPrivateNetworkTarget(string host)
    {
        if (host.Equals("localhost", StringComparison.OrdinalIgnoreCase)
            || host.EndsWith(".localhost", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        return IPAddress.TryParse(host, out var address) && WebAddressGuard.IsBlockedAddress(address);
    }

    private static string FormatFetchResult(
        string url,
        HttpResponseMessage response,
        string body,
        int maxLength)
    {
        var truncatedBody = Truncate(body, maxLength, out var truncated);
        var builder = new StringBuilder();
        builder.AppendLine($"URL: {url}");
        builder.AppendLine($"Status: {(int)response.StatusCode}");
        builder.AppendLine($"Content-Type: {response.Content.Headers.ContentType?.MediaType ?? "unknown"}");
        builder.AppendLine("Content:");
        builder.AppendLine(truncatedBody);
        if (truncated)
        {
            builder.AppendLine("[truncated]");
        }

        return builder.ToString();
    }

    private static string FormatReadablePage(string url, string html, int maxLength)
    {
        var title = ExtractTitle(html);
        var text = ExtractReadableText(html);
        var truncatedText = Truncate(text, maxLength, out var truncated);
        var builder = new StringBuilder();
        builder.AppendLine($"URL: {url}");
        if (!string.IsNullOrWhiteSpace(title))
        {
            builder.AppendLine($"Title: {title}");
        }

        builder.AppendLine("Readable Text:");
        builder.AppendLine(truncatedText);
        if (truncated)
        {
            builder.AppendLine("[truncated]");
        }

        return builder.ToString();
    }

    private static string ExtractTitle(string html)
    {
        var match = Regex.Match(
            html,
            @"<title[^>]*>(?<title>.*?)</title>",
            RegexOptions.IgnoreCase | RegexOptions.Singleline);
        return match.Success
            ? NormalizeWhitespace(WebUtility.HtmlDecode(match.Groups["title"].Value))
            : string.Empty;
    }

    private static string ExtractReadableText(string html)
    {
        var withoutScripts = Regex.Replace(
            html,
            @"<(script|style|noscript)[^>]*>.*?</\1>",
            " ",
            RegexOptions.IgnoreCase | RegexOptions.Singleline);
        var withBreaks = Regex.Replace(
            withoutScripts,
            @"</?(p|br|div|section|article|main|header|footer|li|h[1-6])[^>]*>",
            "\n",
            RegexOptions.IgnoreCase);
        var withoutTags = Regex.Replace(withBreaks, "<[^>]+>", " ");
        return NormalizeWhitespace(WebUtility.HtmlDecode(withoutTags));
    }

    private static string NormalizeWhitespace(string value)
    {
        var lines = value
            .Replace("\r", "\n")
            .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(line => Regex.Replace(line, @"\s+", " "))
            .Where(line => !string.IsNullOrWhiteSpace(line));

        return string.Join(Environment.NewLine, lines);
    }

    private static string Truncate(string value, int maxLength, out bool truncated)
    {
        truncated = value.Length > maxLength;
        return truncated ? value[..maxLength] : value;
    }
}

/// <summary>
/// Decides whether a web fetch may reach an address. A hostname can point at a private address, so the answer
/// comes from every address the host resolves to, not from the text of the URL.
/// </summary>
public static class WebAddressGuard
{
    /// <summary>
    /// Returns whether a host resolves to any address a fetch must not reach, or to none at all.
    /// </summary>
    /// <param name="host">The host name or address literal.</param>
    /// <param name="resolve">Looks up the host's addresses.</param>
    /// <param name="cancellationToken">Cancels the lookup.</param>
    public static async Task<bool> ResolvesToBlockedAddressAsync(
        string host,
        Func<string, CancellationToken, Task<IPAddress[]>> resolve,
        CancellationToken cancellationToken = default)
    {
        var addresses = await resolve(host, cancellationToken);
        return addresses.Length == 0 || addresses.Any(IsBlockedAddress);
    }

    /// <summary>
    /// Returns whether an address is loopback, link-local, private, shared (CGNAT), unspecified or otherwise not
    /// a public unicast address, including IPv4 addresses written as IPv4-mapped or NAT64 IPv6.
    /// </summary>
    /// <param name="address">The address to check.</param>
    public static bool IsBlockedAddress(IPAddress address)
    {
        if (address.IsIPv4MappedToIPv6)
        {
            address = address.MapToIPv4();
        }

        var bytes = address.GetAddressBytes();
        if (address.AddressFamily == AddressFamily.InterNetwork)
        {
            return bytes[0] is 0 or 10 or 127 or >= 224
                || bytes[0] == 100 && bytes[1] is >= 64 and <= 127
                || bytes[0] == 169 && bytes[1] == 254
                || bytes[0] == 172 && bytes[1] is >= 16 and <= 31
                || bytes[0] == 192 && bytes[1] == 168;
        }

        if (address.AddressFamily != AddressFamily.InterNetworkV6)
        {
            return true;
        }

        // 64:ff9b::/96 carries an IPv4 address in its last four bytes.
        if (bytes[0] == 0x00 && bytes[1] == 0x64 && bytes[2] == 0xff && bytes[3] == 0x9b && bytes[4..12].All(b => b == 0))
        {
            return IsBlockedAddress(new IPAddress(bytes[12..]));
        }

        return address.Equals(IPAddress.IPv6Any)
            || address.Equals(IPAddress.IPv6Loopback)
            || address.IsIPv6LinkLocal
            || address.IsIPv6SiteLocal
            || address.IsIPv6Multicast
            || (bytes[0] & 0xFE) == 0xFC;
    }
}
