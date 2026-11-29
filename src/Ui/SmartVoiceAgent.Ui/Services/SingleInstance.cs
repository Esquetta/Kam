using System;
using System.Threading;

namespace SmartVoiceAgent.Ui.Services;

/// <summary>
/// Keeps one Kam per Windows session. The first instance holds a named mutex and waits on a named event;
/// a second instance sets that event, so the first shows its window, and exits.
/// Only the mutex is used outside Windows. Called from <c>Main</c> only, so tests and the designer never take it.
/// </summary>
internal static class SingleInstance
{
    private const string MutexName = @"Local\Kam.SingleInstance";
    private const string ActivateName = @"Local\Kam.Activate";

    // Held for the life of the process; the OS releases both when it ends.
    private static Mutex? _mutex;
    private static EventWaitHandle? _activate;

    /// <summary>
    /// Takes the instance mutex. Returns false after asking the running instance to show its window.
    /// Any failure to create the mutex lets this instance run rather than blocking the user.
    /// </summary>
    public static bool TryBecomeFirstInstance()
    {
        try
        {
            var mutex = new Mutex(initiallyOwned: true, MutexName, out var createdNew);
            if (createdNew)
            {
                _mutex = mutex;
                if (OperatingSystem.IsWindows())
                {
                    _activate = new EventWaitHandle(false, EventResetMode.AutoReset, ActivateName);
                }

                return true;
            }

            mutex.Dispose();
            if (OperatingSystem.IsWindows())
            {
                using var activate = new EventWaitHandle(false, EventResetMode.AutoReset, ActivateName);
                activate.Set();
            }

            return false;
        }
        catch (Exception)
        {
            return true;
        }
    }

    /// <summary>
    /// Calls <paramref name="onActivate"/> on a background thread each time another Kam asks to be shown.
    /// The callback must marshal to the UI thread itself.
    /// </summary>
    public static void StartActivationListener(Action onActivate)
    {
        var activate = _activate;
        if (activate is null)
        {
            return;
        }

        var thread = new Thread(() =>
        {
            while (true)
            {
                try
                {
                    activate.WaitOne();
                    onActivate();
                }
                catch (Exception ex)
                {
                    UiLog.Error(ex, "Single-instance activation listener stopped");
                    return;
                }
            }
        })
        {
            IsBackground = true,
            Name = "Kam.SingleInstance.Activate"
        };
        thread.Start();
    }
}
