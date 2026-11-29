using System.Text.Json;
using System.Text.RegularExpressions;

namespace SmartVoiceAgent.Infrastructure.Agent.Runtime;

/// <summary>
/// A saved permission rule: a tool name glob, optionally with a pattern for the call's main argument.
/// <c>shell_run(git status:*)</c> matches <c>git status</c> and <c>git status --short</c>;
/// <c>mcp__github__*</c> matches every tool of the GitHub MCP server.
/// </summary>
public sealed class ToolPermissionRule
{
    // Path-like arguments of the built-in skills. A call that has any of them is matched on all of them.
    private static readonly string[] PathArgumentNames =
        ["path", "filePath", "directoryPath", "sourcePath", "destinationPath", "to"];

    // Other arguments a pattern is matched against, in order of preference, when the call has no command or path.
    private static readonly string[] OtherArgumentNames = ["url", "applicationName", "appName", "query", "name"];

    // Launchers that run whatever code they are given; "node:*" would allow every script.
    private static readonly HashSet<string> Interpreters = new(StringComparer.OrdinalIgnoreCase)
    {
        "node", "python", "python3", "py", "pwsh", "powershell", "cmd", "bash", "sh", "wsl", "dotnet", "npx", "deno",
        "bun", "ruby", "perl", "php"
    };

    private enum ArgumentKind
    {
        None,
        Command,
        Path,
        Other
    }

    private static readonly Regex ShellControl = new(@"[;&|`<>\r\n({]|\$\(", RegexOptions.Compiled);

    private static readonly Regex Whitespace = new(@"\s+", RegexOptions.Compiled);

    private readonly Regex _tool;
    private readonly string? _argumentPattern;

    private ToolPermissionRule(string text, Regex tool, string? argumentPattern)
    {
        Text = text;
        _tool = tool;
        _argumentPattern = argumentPattern;
    }

    /// <summary>Gets the rule as written.</summary>
    public string Text { get; }

    /// <summary>
    /// Parses a rule, or returns <c>null</c> when the text is not a rule.
    /// </summary>
    /// <param name="text">Rule text such as <c>shell_run(git status:*)</c>.</param>
    public static ToolPermissionRule? TryParse(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        var trimmed = text.Trim();
        var open = trimmed.IndexOf('(');
        string toolPart;
        string? argumentPart = null;
        if (open >= 0)
        {
            if (!trimmed.EndsWith(')') || open == 0)
            {
                return null;
            }

            toolPart = trimmed[..open].Trim();
            argumentPart = trimmed[(open + 1)..^1].Trim();
        }
        else
        {
            toolPart = trimmed;
        }

        return toolPart.Length == 0
            ? null
            : new ToolPermissionRule(trimmed, Glob(toolPart, ignoreCase: false), argumentPart);
    }

    /// <summary>
    /// Returns whether the rule covers a call.
    /// </summary>
    /// <param name="toolName">The model-facing tool name.</param>
    /// <param name="argumentsJson">The call arguments as JSON.</param>
    /// <param name="isDenyRule">Deny rules also match any single command inside a chained shell command;
    /// allow rules never match a chained command.</param>
    public bool Matches(string toolName, string argumentsJson, bool isDenyRule)
    {
        if (!_tool.IsMatch(toolName))
        {
            return false;
        }

        if (_argumentPattern is null || _argumentPattern == "*")
        {
            return true;
        }

        var (kind, values) = ReadArguments(argumentsJson);
        switch (kind)
        {
            case ArgumentKind.Command:
                // Keys that differ only in case give several commands and the tool may run any of them:
                // an allow rule must cover every one, a deny rule needs only one.
                return isDenyRule
                    ? values.Any(command => MatchesCommand(command, isDenyRule: true))
                    : values.All(command => MatchesCommand(command, isDenyRule: false));
            case ArgumentKind.Path:
                // An allow rule must cover every path of the call; a deny rule needs only one.
                return isDenyRule
                    ? values.Any(path => MatchesArgument(NormalizePath(path)))
                    : values.All(path => MatchesArgument(NormalizePath(path)));
            case ArgumentKind.Other:
                return isDenyRule
                    ? values.Any(value => MatchesArgument(value.Trim()))
                    : values.All(value => MatchesArgument(value.Trim()));
            default:
                // Nothing recognisable to scope on: deny stays conservative, allow never matches.
                return isDenyRule && MatchesArgument(values[0].Trim());
        }
    }

    private bool MatchesCommand(string command, bool isDenyRule)
    {
        // Chaining is checked on the command as written: a newline separates commands, so it must not be
        // collapsed away with the other whitespace first.
        var trimmed = command.Trim();
        if (ShellControl.IsMatch(trimmed))
        {
            // Chained and nested commands: allow rules never match them, deny rules look at every piece.
            return isDenyRule
                && (MatchesArgument(CollapseWhitespace(trimmed))
                    || ShellControl.Split(trimmed).Any(part => MatchesArgument(CollapseWhitespace(part))));
        }

        // "git  push" is the same command as "git push".
        return MatchesArgument(CollapseWhitespace(trimmed));
    }

    private static string CollapseWhitespace(string text) => Whitespace.Replace(text.Trim(), " ");

    /// <summary>
    /// Builds the allow rule "Always allow" saves for a call: a command prefix for shell commands, the parent
    /// folder for paths, the site for URLs. Returns an empty string when no rule would cover the call safely.
    /// </summary>
    /// <param name="toolName">The model-facing tool name.</param>
    /// <param name="argumentsJson">The call arguments as JSON.</param>
    public static string Suggest(string toolName, string argumentsJson)
    {
        var (kind, values) = ReadArguments(argumentsJson);
        switch (kind)
        {
            case ArgumentKind.Command or ArgumentKind.Other when values.Count > 1:
                // Several values for one argument: no single rule describes the call.
                return string.Empty;
            case ArgumentKind.Command when !string.IsNullOrWhiteSpace(values[0]):
                return SuggestCommand(toolName, values[0]);
            case ArgumentKind.Path:
                return SuggestPath(toolName, values.Select(NormalizePath).ToList());
            case ArgumentKind.Other when values[0].Contains("://", StringComparison.Ordinal):
                var url = values[0].Trim();
                return Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https"
                    ? $"{toolName}({uri.GetLeftPart(UriPartial.Authority)}/*)"
                    : $"{toolName}({url})";
            default:
                return toolName;
        }
    }

    /// <summary>
    /// Lexically normalizes a path for matching: forward slashes, no <c>.</c> or <c>..</c> segments. The disk is not
    /// touched, and relative paths stay relative.
    /// </summary>
    /// <param name="path">The path as the model wrote it.</param>
    internal static string NormalizePath(string path)
    {
        var text = path.Trim().Replace('\\', '/');
        var prefix = text.StartsWith("//", StringComparison.Ordinal) ? "//" : text.StartsWith('/') ? "/" : string.Empty;
        var segments = new List<string>();
        foreach (var segment in text.Split('/', StringSplitOptions.RemoveEmptyEntries))
        {
            if (segment == ".")
            {
                continue;
            }

            if (segment != "..")
            {
                segments.Add(segment);
                continue;
            }

            var top = segments.Count > 0 ? segments[^1] : null;
            var rooted = prefix.Length > 0 || (segments.Count > 0 && IsDrive(segments[0]));
            if (top is not null && top != ".." && !(segments.Count == 1 && IsDrive(top)))
            {
                segments.RemoveAt(segments.Count - 1);
            }
            else if (!rooted)
            {
                segments.Add("..");
            }
        }

        return prefix + string.Join('/', segments);
    }

    private static bool IsDrive(string segment) =>
        segment.Length == 2 && segment[1] == ':' && char.IsAsciiLetter(segment[0]);

    private static string SuggestCommand(string toolName, string value)
    {
        // "git status --short" becomes "git status:*", "ls -la" becomes "ls:*". Only the first command of a
        // chain counts; allow rules never match chained commands anyway.
        var firstCommand = ShellControl.Split(value)[0];
        var words = firstCommand.Split((char[]?)null, 3, StringSplitOptions.RemoveEmptyEntries);
        if (words.Length == 0)
        {
            return toolName;
        }

        var launcher = Path.GetFileNameWithoutExtension(words[0].Trim('"', '\''));
        var exact = $"{toolName}({Whitespace.Replace(value.Trim(), " ")})";
        if ((Interpreters.Contains(launcher) && words.Length == 1)
            || (words.Length > 1 && (words[1].StartsWith('-') || words[1].StartsWith('/'))))
        {
            // "node -e <code>", "cmd /c dir" or "git -c alias.x=!cmd x" must not turn into "node:*", "cmd /c:*"
            // or "git:*", which would allow every later invocation of that program.
            return exact;
        }

        var prefix = words.Length > 1 && !words[1].StartsWith('-') ? $"{words[0]} {words[1]}" : words[0];
        return $"{toolName}({prefix}:*)";
    }

    private static string SuggestPath(string toolName, IReadOnlyList<string> paths)
    {
        var parents = paths.Select(ParentOf).ToList();
        if (parents.Any(parent => parent is null))
        {
            // A file at the root or a bare value such as an address: only that exact value.
            return paths.Count == 1 && paths[0].Length > 0 ? $"{toolName}({paths[0]})" : string.Empty;
        }

        // One pattern has to cover every path of the call, so take their common folder.
        var common = parents[0]!.Split('/');
        foreach (var parent in parents.Skip(1))
        {
            var parts = parent!.Split('/');
            var length = 0;
            while (length < common.Length && length < parts.Length
                && string.Equals(common[length], parts[length], StringComparison.OrdinalIgnoreCase))
            {
                length++;
            }

            common = common[..length];
        }

        // "../*" would also match "../../anything", so a folder above the working directory gets no rule.
        var folder = string.Join('/', common);
        return folder.Length == 0 || IsDrive(folder) || common[0] == ".." ? string.Empty : $"{toolName}({folder}/*)";
    }

    private static string? ParentOf(string path)
    {
        var slash = path.LastIndexOf('/');
        if (slash <= 0)
        {
            return null;
        }

        var parent = path[..slash];
        return parent is "/" || IsDrive(parent) ? null : parent;
    }

    private bool MatchesArgument(string value)
    {
        var pattern = _argumentPattern!;
        if (pattern.EndsWith(":*", StringComparison.Ordinal))
        {
            var prefix = Whitespace.Replace(pattern[..^2].Trim(), " ");
            return value.Equals(prefix, StringComparison.OrdinalIgnoreCase)
                || value.StartsWith(prefix + " ", StringComparison.OrdinalIgnoreCase);
        }

        // A rule written with backslashes still matches a call that uses slashes.
        return Glob(pattern.Replace('\\', '/'), ignoreCase: true).IsMatch(value.Replace('\\', '/'))
            || Glob(pattern, ignoreCase: true).IsMatch(value);
    }

    private static (ArgumentKind Kind, IReadOnlyList<string> Values) ReadArguments(string argumentsJson)
    {
        try
        {
            using var document = JsonDocument.Parse(string.IsNullOrWhiteSpace(argumentsJson) ? "{}" : argumentsJson);
            if (document.RootElement.ValueKind == JsonValueKind.Object)
            {
                var properties = document.RootElement.EnumerateObject()
                    .Where(property => property.Value.ValueKind != JsonValueKind.Null)
                    .ToList();

                // Every key that matches without regard to case counts: the tool reads the exact name first,
                // so "COMMAND" beside "command" must not hide the value that runs. A value that is not a
                // string reaches the tool as its JSON text, so that text is what the rule judges.
                List<string> Find(string candidate) => properties
                    .Where(property => property.Name.Equals(candidate, StringComparison.OrdinalIgnoreCase))
                    .Select(property => property.Value.ValueKind == JsonValueKind.String
                        ? property.Value.GetString() ?? string.Empty
                        : property.Value.GetRawText())
                    .ToList();

                if (Find("command") is { Count: > 0 } commands)
                {
                    return (ArgumentKind.Command, commands);
                }

                var paths = PathArgumentNames.SelectMany(Find).ToList();
                if (paths.Count > 0)
                {
                    return (ArgumentKind.Path, paths);
                }

                if (OtherArgumentNames.Select(Find).FirstOrDefault(found => found.Count > 0) is { } others)
                {
                    return (ArgumentKind.Other, others);
                }
            }

            return (ArgumentKind.None, [document.RootElement.GetRawText()]);
        }
        catch (JsonException)
        {
            return (ArgumentKind.None, [argumentsJson]);
        }
    }

    private static Regex Glob(string pattern, bool ignoreCase)
    {
        var expression = "^" + Regex.Escape(pattern).Replace(@"\*", ".*") + "$";
        return new Regex(expression, ignoreCase ? RegexOptions.IgnoreCase | RegexOptions.CultureInvariant : RegexOptions.CultureInvariant);
    }
}
