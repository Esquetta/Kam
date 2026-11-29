using SmartVoiceAgent.Core.Interfaces;
using SmartVoiceAgent.Core.Models.Updates;
using System;
using System.Threading;
using System.Threading.Tasks;

namespace SmartVoiceAgent.Ui.Services;

/// <summary>
/// Looks for a newer release shortly after startup, at most once a day, and reports one through a callback.
/// It never downloads or installs; failures are logged only.
/// </summary>
public sealed class QuietUpdateChecker(
    IApplicationUpdateService updateService,
    ISettingsService settings,
    Action<ApplicationUpdateCheckResult> onUpdateAvailable,
    Func<DateTime>? utcNow = null)
{
    /// <summary>How long after startup the check waits, so it never competes with the first paint.</summary>
    public static readonly TimeSpan StartupDelay = TimeSpan.FromSeconds(30);

    private readonly Func<DateTime> _utcNow = utcNow ?? (() => DateTime.UtcNow);

    /// <summary>
    /// Waits <paramref name="delay"/>, then checks if a day has passed since the last successful check.
    /// </summary>
    public async Task RunAsync(TimeSpan delay, CancellationToken cancellationToken = default)
    {
        try
        {
            if (delay > TimeSpan.Zero)
            {
                await Task.Delay(delay, cancellationToken).ConfigureAwait(false);
            }

            var now = _utcNow();
            if (!UpdateCheckPolicy.IsDue(settings.LastUpdateCheckUtc, now))
            {
                return;
            }

            var result = await updateService.CheckForUpdatesAsync(cancellationToken).ConfigureAwait(false);
            if (!result.Success)
            {
                UiLog.Error(null, $"Quiet update check failed: {result.Message}");
                return;
            }

            settings.LastUpdateCheckUtc = now;
            if (result.IsUpdateAvailable)
            {
                onUpdateAvailable(result);
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            UiLog.Error(ex, "Quiet update check failed");
        }
    }
}
