using Avalonia.Controls;
using FluentAssertions;
using SmartVoiceAgent.Core.Interfaces;
using SmartVoiceAgent.Core.Models.Updates;
using SmartVoiceAgent.Ui.Services;
using SmartVoiceAgent.Ui.ViewModels;

namespace SmartVoiceAgent.Tests.Ui.Services;

public sealed class AppLifecycleTests : IDisposable
{
    private readonly string _settingsDirectory = Path.Combine(
        Path.GetTempPath(),
        "kam-lifecycle-tests",
        Guid.NewGuid().ToString("N"));

    [Theory]
    [InlineData(WindowCloseReason.WindowClosing, false, true)]
    [InlineData(WindowCloseReason.WindowClosing, true, false)]
    [InlineData(WindowCloseReason.ApplicationShutdown, false, false)]
    [InlineData(WindowCloseReason.OSShutdown, false, false)]
    [InlineData(WindowCloseReason.OwnerWindowClosing, false, false)]
    public void WindowCloseDecision_HidesOnlyTheUsersOwnClose(WindowCloseReason reason, bool programmatic, bool hides)
    {
        WindowCloseDecision.ShouldHideToTray(reason, programmatic).Should().Be(hides);
    }

    [Fact]
    public void NoticeRateLimiter_AllowsOneNoticePerInterval()
    {
        var limiter = new NoticeRateLimiter(TimeSpan.FromSeconds(10));
        var start = new DateTimeOffset(2026, 11, 29, 10, 0, 0, TimeSpan.Zero);

        limiter.TryAcquire(start).Should().BeTrue();
        limiter.TryAcquire(start.AddSeconds(3)).Should().BeFalse();
        limiter.TryAcquire(start.AddSeconds(9.9)).Should().BeFalse("a refused notice does not restart the interval");
        limiter.TryAcquire(start.AddSeconds(10)).Should().BeTrue();
        limiter.TryAcquire(start.AddSeconds(11)).Should().BeFalse();
    }

    [Fact]
    public void UpdateCheckPolicy_RunsOnlyOncePer24Hours()
    {
        var now = new DateTime(2026, 11, 29, 10, 0, 0, DateTimeKind.Utc);

        UpdateCheckPolicy.IsDue(null, now).Should().BeTrue();
        UpdateCheckPolicy.IsDue(now.AddHours(-23), now).Should().BeFalse();
        UpdateCheckPolicy.IsDue(now.AddHours(-24), now).Should().BeTrue();
        UpdateCheckPolicy.IsDue(now.AddHours(1), now).Should().BeTrue("a clock that moved back must not block checks for good");
    }

    [Fact]
    public void TrayHint_ShowsOnceAndSurvivesARestart()
    {
        using (var settings = new JsonSettingsService(_settingsDirectory))
        {
            TrayHint.TryMarkShown(settings).Should().BeTrue();
            TrayHint.TryMarkShown(settings).Should().BeFalse();
        }

        using var reloaded = new JsonSettingsService(_settingsDirectory);
        TrayHint.TryMarkShown(reloaded).Should().BeFalse("the flag is saved with the settings");
    }

    [Fact]
    public async Task QuietUpdateChecker_ReportsANewerReleaseAndRemembersTheCheck()
    {
        using var settings = new JsonSettingsService(_settingsDirectory);
        var now = new DateTime(2026, 11, 29, 10, 0, 0, DateTimeKind.Utc);
        var service = new FakeUpdateService(ApplicationUpdateCheckResult.UpdateAvailable("0.1.0", "0.2.0", null, null, null, null));
        var found = new List<ApplicationUpdateCheckResult>();
        var checker = new QuietUpdateChecker(service, settings, found.Add, () => now);

        await checker.RunAsync(TimeSpan.Zero);
        await checker.RunAsync(TimeSpan.Zero);

        service.Calls.Should().Be(1, "the second run is inside 24 hours");
        found.Should().ContainSingle().Which.LatestVersion.Should().Be("0.2.0");
        settings.LastUpdateCheckUtc.Should().Be(now);
    }

    [Fact]
    public async Task QuietUpdateChecker_StaysQuietWhenUpToDate()
    {
        using var settings = new JsonSettingsService(_settingsDirectory);
        var service = new FakeUpdateService(ApplicationUpdateCheckResult.UpToDate("0.2.0", "0.2.0", null, null, null));
        var found = new List<ApplicationUpdateCheckResult>();

        await new QuietUpdateChecker(service, settings, found.Add).RunAsync(TimeSpan.Zero);

        found.Should().BeEmpty();
        settings.LastUpdateCheckUtc.Should().NotBeNull();
    }

    [Fact]
    public async Task QuietUpdateChecker_FailureIsLoggedNotShownAndRetriesNextStart()
    {
        using var settings = new JsonSettingsService(_settingsDirectory);
        var logged = new List<string>();
        var previousSink = UiLog.Sink;
        UiLog.Sink = (_, message) => logged.Add(message);
        try
        {
            var service = new FakeUpdateService(ApplicationUpdateCheckResult.Failed("0.1.0", "offline"));
            var found = new List<ApplicationUpdateCheckResult>();

            await new QuietUpdateChecker(service, settings, found.Add).RunAsync(TimeSpan.Zero);

            found.Should().BeEmpty();
            settings.LastUpdateCheckUtc.Should().BeNull("a failed check does not use up the day");
            logged.Should().ContainSingle().Which.Should().Contain("offline");
        }
        finally
        {
            UiLog.Sink = previousSink;
        }
    }

    [Fact]
    public async Task QuietUpdateChecker_ThrowingServiceDoesNotEscape()
    {
        using var settings = new JsonSettingsService(_settingsDirectory);
        var service = new FakeUpdateService(null);

        var act = () => new QuietUpdateChecker(service, settings, _ => { }).RunAsync(TimeSpan.Zero);

        await act.Should().NotThrowAsync();
    }

    [Fact]
    public async Task ToggleHostAsync_WhenTheHostThrows_ShowsAFailureInTheStatus()
    {
        using var settings = new JsonSettingsService(_settingsDirectory);
        var viewModel = new MainWindowViewModel(settings);
        viewModel.SetVoiceAgentHostControl(new ThrowingHostControl());

        await viewModel.ToggleHostAsync();

        viewModel.CurrentHeaderStatus.Should().Be(MainWindowViewModel.HeaderStatus.FailedToStart);
        viewModel.StatusToolTip.Should().Contain("boom");
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_settingsDirectory))
            {
                Directory.Delete(_settingsDirectory, recursive: true);
            }
        }
        catch (IOException)
        {
        }
    }

    private sealed class FakeUpdateService(ApplicationUpdateCheckResult? result) : IApplicationUpdateService
    {
        public int Calls { get; private set; }

        public string CurrentVersion => "0.1.0";

        public Task<ApplicationUpdateCheckResult> CheckForUpdatesAsync(CancellationToken cancellationToken = default)
        {
            Calls++;
            return result is null
                ? throw new InvalidOperationException("network down")
                : Task.FromResult(result);
        }

        public Task<ApplicationUpdateDownloadResult> DownloadLatestAsync(CancellationToken cancellationToken = default)
            => throw new NotSupportedException("The quiet check never downloads.");
    }

    private sealed class ThrowingHostControl : IVoiceAgentHostControl
    {
        public bool IsRunning => false;

        public event EventHandler<bool>? StateChanged
        {
            add { }
            remove { }
        }

        public Task StartAsync() => throw new InvalidOperationException("boom");

        public Task StopAsync() => Task.CompletedTask;
    }
}
