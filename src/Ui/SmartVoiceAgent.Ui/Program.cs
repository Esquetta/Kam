using Avalonia;
using Avalonia.Media.Fonts;
using ReactiveUI.Avalonia;
using SmartVoiceAgent.Ui.Services;
using System;
using System.IO;

namespace SmartVoiceAgent.Ui
{
    internal sealed class Program
    {
        // Initialization code. Don't use any Avalonia, third-party APIs or any
        // SynchronizationContext-reliant code before AppMain is called: things aren't initialized
        // yet and stuff might break.
        [STAThread]
        public static void Main(string[] args)
        {
            // A second Kam asks the first to show its window and leaves.
            if (!SingleInstance.TryBecomeFirstInstance())
            {
                return;
            }

            try
            {
                BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
            }
            catch (Exception ex)
            {
                LogFatal(ex);
                throw;
            }
        }

        // The app's own logger may not exist yet, so a startup crash goes to its own file in the same folder.
        internal static void LogFatal(Exception exception)
        {
            try
            {
                var directory = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Kam", "Logs");
                Directory.CreateDirectory(directory);
                File.AppendAllText(
                    Path.Combine(directory, $"kam-fatal-{DateTime.Now:yyyyMMdd}.log"),
                    $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} [FTL] Fatal exception in Main{Environment.NewLine}{exception}{Environment.NewLine}");
            }
            catch (Exception)
            {
                // Nothing more can be done when the log folder itself is unusable.
            }
        }

        // Avalonia configuration, don't remove; also used by visual designer.
        public static AppBuilder BuildAvaloniaApp()
            => AppBuilder.Configure<App>()
                .UsePlatformDetect()
                .ConfigureFonts(fonts => fonts.AddFontCollection(new EmbeddedFontCollection(
                    new Uri("fonts:Geist", UriKind.Absolute),
                    new Uri("avares://SmartVoiceAgent.Ui/Assets/Fonts", UriKind.Absolute))))
                .LogToTrace()
                .UseReactiveUI(builder => builder.WithAvalonia());
    }
}
