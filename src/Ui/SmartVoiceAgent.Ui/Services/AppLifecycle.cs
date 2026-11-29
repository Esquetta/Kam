using Avalonia.Controls;
using System;
using System.Diagnostics;

namespace SmartVoiceAgent.Ui.Services;

/// <summary>
/// Decides what closing the main window does.
/// </summary>
public static class WindowCloseDecision
{
    /// <summary>
    /// Returns whether a close hides the window to the tray: only the user's own close (X, Alt+F4) does.
    /// Application and OS shutdown, and closes made in code, let the window close.
    /// </summary>
    /// <param name="reason">Why the window is closing.</param>
    /// <param name="isProgrammatic">Whether code called Close.</param>
    public static bool ShouldHideToTray(WindowCloseReason reason, bool isProgrammatic)
    {
        return reason == WindowCloseReason.WindowClosing && !isProgrammatic;
    }
}

/// <summary>
/// Lets one notice through per interval, so a repeating failure does not stack toasts.
/// </summary>
public sealed class NoticeRateLimiter(TimeSpan interval)
{
    private readonly object _gate = new();
    private DateTimeOffset? _lastShown;

    /// <summary>
    /// Returns true, and starts a new interval, when the last notice is older than the interval.
    /// </summary>
    public bool TryAcquire(DateTimeOffset now)
    {
        lock (_gate)
        {
            if (_lastShown is { } last && now - last < interval)
            {
                return false;
            }

            _lastShown = now;
            return true;
        }
    }
}

/// <summary>
/// The once-a-day rule for the quiet update check.
/// </summary>
public static class UpdateCheckPolicy
{
    /// <summary>How long after the last check the next one may run.</summary>
    public static readonly TimeSpan MinimumInterval = TimeSpan.FromHours(24);

    /// <summary>
    /// Returns whether a check is due: never ran, last ran at least a day ago, or the saved time is in the future.
    /// </summary>
    public static bool IsDue(DateTime? lastCheckUtc, DateTime nowUtc)
    {
        return lastCheckUtc is not { } last || last > nowUtc || nowUtc - last >= MinimumInterval;
    }
}

/// <summary>
/// The "Kam is still running in the tray" notice, shown the first time the window hides in an install.
/// </summary>
public static class TrayHint
{
    /// <summary>
    /// Returns true once per install and records that the notice was shown.
    /// </summary>
    public static bool TryMarkShown(ISettingsService settings)
    {
        if (settings.TrayHintShown)
        {
            return false;
        }

        settings.TrayHintShown = true;
        return true;
    }
}

/// <summary>
/// Reports exceptions that classes without a logger of their own would otherwise swallow.
/// App points <see cref="Sink"/> at the log file; until then (and in tests) they go to the trace output.
/// </summary>
public static class UiLog
{
    /// <summary>Gets or sets where errors are written.</summary>
    public static Action<Exception?, string>? Sink { get; set; }

    /// <summary>
    /// Records an exception that was handled but should not vanish.
    /// </summary>
    public static void Error(Exception? exception, string message)
    {
        try
        {
            if (Sink is { } sink)
            {
                sink(exception, message);
            }
            else
            {
                Trace.TraceError("{0}: {1}", message, exception);
            }
        }
        catch (Exception)
        {
            // Logging must never throw into the caller.
        }
    }
}
