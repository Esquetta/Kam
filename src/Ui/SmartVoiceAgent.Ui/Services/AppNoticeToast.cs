using Avalonia.Threading;
using SmartVoiceAgent.Ui.Views;
using System;

namespace SmartVoiceAgent.Ui.Services;

/// <summary>
/// Shows one dismissible line in a corner card, next to the approval card's surface. A new notice
/// replaces the one on screen, and every notice closes itself after a while.
/// </summary>
public sealed class AppNoticeToast
{
    private static readonly TimeSpan Lifetime = TimeSpan.FromSeconds(20);

    private NoticeToastWindow? _toast;
    private DispatcherTimer? _timer;

    /// <summary>
    /// Shows the notice. Safe to call from any thread.
    /// </summary>
    /// <param name="message">The localized line.</param>
    /// <param name="actionLabel">Text of the optional action button.</param>
    /// <param name="action">Runs when the action button is pressed; the notice closes first.</param>
    public void Show(string message, string? actionLabel = null, Action? action = null)
    {
        if (!Dispatcher.UIThread.CheckAccess())
        {
            Dispatcher.UIThread.Post(() => Show(message, actionLabel, action));
            return;
        }

        Close();
        var toast = new NoticeToastWindow();
        toast.SetNotice(message, action is null ? null : actionLabel);
        toast.DismissRequested += (_, _) => Close();
        toast.ActionRequested += (_, _) =>
        {
            Close();
            action?.Invoke();
        };
        toast.Closed += (_, _) =>
        {
            if (ReferenceEquals(_toast, toast))
            {
                _toast = null;
            }
        };
        _toast = toast;
        toast.Show();

        _timer = new DispatcherTimer { Interval = Lifetime };
        _timer.Tick += (_, _) => Close();
        _timer.Start();
    }

    private void Close()
    {
        _timer?.Stop();
        _timer = null;
        var toast = _toast;
        _toast = null;
        toast?.Close();
    }
}
