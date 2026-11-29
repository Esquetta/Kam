using System.Net;
using FluentAssertions;
using SmartVoiceAgent.Core.Models.Skills;
using SmartVoiceAgent.Infrastructure.Skills;
using SmartVoiceAgent.Infrastructure.Skills.BuiltIn.AgentTools;

namespace SmartVoiceAgent.Tests.Infrastructure.Skills.BuiltIn;

public class WebPageSkillExecutorTests
{
    [Fact]
    public async Task ExecuteAsync_WebFetch_ReturnsBoundedResponseContent()
    {
        using var httpClient = new HttpClient(new StaticHttpMessageHandler(
            "<html><body>Codex fetch response body</body></html>",
            "text/html"));
        var executor = new WebPageSkillExecutor(httpClient, resolveHost: PublicHost);

        var result = await executor.ExecuteAsync(SkillPlan.FromObject(
            "web.fetch",
            new
            {
                url = "https://example.com/page",
                maxLength = 25
            }));

        result.Success.Should().BeTrue();
        result.Message.Should().Contain("Status: 200");
        result.Message.Should().Contain("Codex fetch");
        result.Message.Should().Contain("truncated");
    }

    [Fact]
    public async Task ExecuteAsync_WebReadPage_StripsMarkupAndScriptContent()
    {
        using var httpClient = new HttpClient(new StaticHttpMessageHandler(
            """
            <html>
              <head><title>Kam Docs</title><script>ignored()</script></head>
              <body><main><h1>Skill Runtime</h1><p>Readable page text.</p></main></body>
            </html>
            """,
            "text/html"));
        var executor = new WebPageSkillExecutor(httpClient, resolveHost: PublicHost);

        var result = await executor.ExecuteAsync(SkillPlan.FromObject(
            "web.read_page",
            new { url = "https://example.com/docs", maxLength = 500 }));

        result.Success.Should().BeTrue();
        result.Message.Should().Contain("Title: Kam Docs");
        result.Message.Should().Contain("Skill Runtime");
        result.Message.Should().Contain("Readable page text");
        result.Message.Should().NotContain("ignored()");
    }

    [Fact]
    public async Task ExecuteAsync_WebFetch_BlocksHostsOutsideRuntimeAllowList()
    {
        using var httpClient = new HttpClient(new StaticHttpMessageHandler("ok", "text/plain"));
        var registry = new InMemorySkillRegistry();
        registry.Register(new KamSkillManifest
        {
            Id = "web.fetch",
            RuntimeOptions = new Dictionary<string, string>
            {
                ["web.allowedHosts"] = "allowed.example"
            }
        });
        var executor = new WebPageSkillExecutor(httpClient, registry, PublicHost);

        var result = await executor.ExecuteAsync(SkillPlan.FromObject(
            "web.fetch",
            new { url = "https://blocked.example/page" }));

        result.Success.Should().BeFalse();
        result.Status.Should().Be(SkillExecutionStatus.PermissionDenied);
        result.ErrorCode.Should().Be("web_host_not_allowed");
    }

    [Fact]
    public async Task ExecuteAsync_WebFetch_UsesRuntimePolicyForPrivateNetworkAccess()
    {
        using var httpClient = new HttpClient(new StaticHttpMessageHandler("private ok", "text/plain"));
        var registry = new InMemorySkillRegistry();
        registry.Register(new KamSkillManifest
        {
            Id = "web.fetch",
            RuntimeOptions = new Dictionary<string, string>
            {
                ["web.allowPrivateNetwork"] = "true",
                ["web.allowedHosts"] = "localhost"
            }
        });
        var executor = new WebPageSkillExecutor(httpClient, registry, PublicHost);

        var result = await executor.ExecuteAsync(SkillPlan.FromObject(
            "web.fetch",
            new { url = "http://localhost:8080/health" }));

        result.Success.Should().BeTrue();
        result.Message.Should().Contain("private ok");
    }

    [Fact]
    public async Task ExecuteAsync_WebFetch_DoesNotLetPlanArgumentBypassPrivateNetworkPolicy()
    {
        using var httpClient = new HttpClient(new StaticHttpMessageHandler("private ok", "text/plain"));
        var executor = new WebPageSkillExecutor(httpClient, resolveHost: PublicHost);

        var result = await executor.ExecuteAsync(SkillPlan.FromObject(
            "web.fetch",
            new
            {
                url = "http://localhost:8080/health",
                allowPrivateNetwork = true
            }));

        result.Success.Should().BeFalse();
        result.Status.Should().Be(SkillExecutionStatus.ValidationFailed);
        result.ErrorCode.Should().Be("invalid_url");
    }

    [Theory]
    [InlineData("127.0.0.1")]
    [InlineData("169.254.169.254")]
    [InlineData("10.1.2.3")]
    [InlineData("172.16.0.1")]
    [InlineData("192.168.1.1")]
    [InlineData("100.64.0.1")]
    [InlineData("100.127.255.255")]
    [InlineData("0.0.0.0")]
    [InlineData("::")]
    [InlineData("::1")]
    [InlineData("fe80::1")]
    [InlineData("fc00::1")]
    [InlineData("fd12:3456::1")]
    [InlineData("::ffff:10.0.0.1")]
    [InlineData("::ffff:127.0.0.1")]
    [InlineData("64:ff9b::a00:1")]
    public void WebAddressGuard_BlocksNonPublicAddresses(string address)
    {
        WebAddressGuard.IsBlockedAddress(IPAddress.Parse(address)).Should().BeTrue();
    }

    [Theory]
    [InlineData("93.184.216.34")]
    [InlineData("8.8.8.8")]
    [InlineData("100.63.255.255")]
    [InlineData("100.128.0.1")]
    [InlineData("172.32.0.1")]
    [InlineData("2606:4700:4700::1111")]
    [InlineData("::ffff:8.8.8.8")]
    public void WebAddressGuard_AllowsPublicAddresses(string address)
    {
        WebAddressGuard.IsBlockedAddress(IPAddress.Parse(address)).Should().BeFalse();
    }

    [Fact]
    public async Task WebAddressGuard_BlocksHostWhenAnyResolvedAddressIsPrivateOrNoneResolve()
    {
        (await WebAddressGuard.ResolvesToBlockedAddressAsync("a", (_, _) => Task.FromResult(new[] { IPAddress.Parse("8.8.8.8"), IPAddress.Parse("10.0.0.1") }))).Should().BeTrue();
        (await WebAddressGuard.ResolvesToBlockedAddressAsync("a", (_, _) => Task.FromResult(Array.Empty<IPAddress>()))).Should().BeTrue();
        (await WebAddressGuard.ResolvesToBlockedAddressAsync("a", (_, _) => Task.FromResult(new[] { IPAddress.Parse("8.8.8.8") }))).Should().BeFalse();
    }

    [Fact]
    public async Task ExecuteAsync_WebFetch_BlocksPublicLookingNameThatResolvesToPrivateAddress()
    {
        var sent = 0;
        using var httpClient = new HttpClient(new RoutingHandler(_ => { sent++; return Ok("secret"); }));
        var executor = new WebPageSkillExecutor(httpClient, resolveHost: (_, _) => Task.FromResult(new[] { IPAddress.Parse("169.254.169.254") }));

        var result = await executor.ExecuteAsync(SkillPlan.FromObject("web.fetch", new { url = "https://metadata.example/latest" }));

        result.Success.Should().BeFalse();
        result.ErrorCode.Should().Be("invalid_url");
        sent.Should().Be(0);
    }

    [Fact]
    public async Task ExecuteAsync_WebFetch_FollowsRedirectsAndChecksEveryHop()
    {
        var requested = new List<string>();
        using var httpClient = new HttpClient(new RoutingHandler(request =>
        {
            requested.Add(request.RequestUri!.Host);
            return request.RequestUri.Host switch
            {
                "start.example" => Redirect("https://middle.example/a"),
                "middle.example" => Redirect("https://evil.example/b"),
                _ => Ok("leaked")
            };
        }));
        var executor = new WebPageSkillExecutor(
            httpClient,
            resolveHost: (host, _) => Task.FromResult(new[] { IPAddress.Parse(host == "evil.example" ? "10.0.0.5" : "93.184.216.34") }));

        var result = await executor.ExecuteAsync(SkillPlan.FromObject("web.fetch", new { url = "https://start.example/" }));

        result.Success.Should().BeFalse();
        result.ErrorCode.Should().Be("invalid_url");
        requested.Should().Equal("start.example", "middle.example");
    }

    [Fact]
    public async Task ExecuteAsync_WebFetch_BlocksRedirectToLiteralPrivateAddress()
    {
        using var httpClient = new HttpClient(new RoutingHandler(request =>
            request.RequestUri!.Host == "start.example" ? Redirect("http://169.254.169.254/latest/meta-data") : Ok("leaked")));
        var executor = new WebPageSkillExecutor(httpClient, resolveHost: PublicHost);

        var result = await executor.ExecuteAsync(SkillPlan.FromObject("web.fetch", new { url = "https://start.example/" }));

        result.Success.Should().BeFalse();
        result.Message.Should().NotContain("leaked");
    }

    [Fact]
    public async Task ExecuteAsync_WebFetch_FollowsAPublicRedirect()
    {
        using var httpClient = new HttpClient(new RoutingHandler(request =>
            request.RequestUri!.AbsolutePath == "/old" ? Redirect("/new") : Ok("moved content")));
        var executor = new WebPageSkillExecutor(httpClient, resolveHost: PublicHost);

        var result = await executor.ExecuteAsync(SkillPlan.FromObject("web.fetch", new { url = "https://example.com/old" }));

        result.Success.Should().BeTrue();
        result.Message.Should().Contain("moved content");
    }

    [Fact]
    public async Task ExecuteAsync_WebFetch_StopsAfterFiveRedirects()
    {
        var requests = 0;
        using var httpClient = new HttpClient(new RoutingHandler(_ => { requests++; return Redirect("/again"); }));
        var executor = new WebPageSkillExecutor(httpClient, resolveHost: PublicHost);

        var result = await executor.ExecuteAsync(SkillPlan.FromObject("web.fetch", new { url = "https://example.com/start" }));

        result.Success.Should().BeFalse();
        result.ErrorCode.Should().Be("too_many_redirects");
        requests.Should().Be(6);
    }

    [Fact]
    public async Task ExecuteAsync_WebFetch_StopsReadingAtTheSizeLimit()
    {
        using var httpClient = new HttpClient(new RoutingHandler(_ =>
            new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(new EndlessStream()) }));
        var executor = new WebPageSkillExecutor(httpClient, resolveHost: PublicHost);

        var result = await executor.ExecuteAsync(SkillPlan.FromObject("web.fetch", new { url = "https://example.com/big", maxLength = 100 }));

        result.Success.Should().BeTrue();
        result.Message.Should().Contain("[truncated]");
    }

    private static Task<IPAddress[]> PublicHost(string host, CancellationToken cancellationToken) =>
        Task.FromResult(new[] { IPAddress.Parse("93.184.216.34") });

    private static HttpResponseMessage Ok(string content) => new(HttpStatusCode.OK) { Content = new StringContent(content) };

    private static HttpResponseMessage Redirect(string location)
    {
        var response = new HttpResponseMessage(HttpStatusCode.Found);
        response.Headers.Location = new Uri(location, UriKind.RelativeOrAbsolute);
        return response;
    }

    private sealed class RoutingHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(respond(request));
    }

    // Never ends; reading all of it would not finish before the request timeout.
    private sealed class EndlessStream : Stream
    {
        public override bool CanRead => true;

        public override bool CanSeek => false;

        public override bool CanWrite => false;

        public override long Length => throw new NotSupportedException();

        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

        public override void Flush()
        {
        }

        public override int Read(byte[] buffer, int offset, int count)
        {
            Array.Fill(buffer, (byte)'a', offset, count);
            return count;
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    private sealed class StaticHttpMessageHandler : HttpMessageHandler
    {
        private readonly string _content;
        private readonly string _mediaType;

        public StaticHttpMessageHandler(string content, string mediaType)
        {
            _content = content;
            _mediaType = mediaType;
        }

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            var response = new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(_content)
            };
            response.Content.Headers.ContentType = new(_mediaType);
            return Task.FromResult(response);
        }
    }
}
