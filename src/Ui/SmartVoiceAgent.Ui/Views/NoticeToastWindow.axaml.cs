using Avalonia;
using Avalonia.Controls;
using System;

namespace SmartVoiceAgent.Ui.Views
{
    /// <summary>
    /// A small always-on-top card in the corner of the screen with one line of text and an optional action.
    /// </summary>
    public partial class NoticeToastWindow : Window
    {
        private const int ScreenMargin = 8;

        public NoticeToastWindow()
        {
            InitializeComponent();
            this.FindControl<Button>("DismissButton")!.Click += (_, _) => DismissRequested?.Invoke(this, EventArgs.Empty);
            this.FindControl<Button>("ActionButton")!.Click += (_, _) => ActionRequested?.Invoke(this, EventArgs.Empty);
            Opened += (_, _) => MoveToCorner();
            SizeChanged += (_, _) => MoveToCorner();
        }

        /// <summary>Raised when the user closes the card.</summary>
        public event EventHandler? DismissRequested;

        /// <summary>Raised when the user presses the action button.</summary>
        public event EventHandler? ActionRequested;

        /// <summary>
        /// Sets the text and, when <paramref name="actionLabel"/> is given, shows the action button.
        /// </summary>
        public void SetNotice(string message, string? actionLabel)
        {
            this.FindControl<TextBlock>("MessageText")!.Text = message;
            var action = this.FindControl<Button>("ActionButton")!;
            action.Content = actionLabel;
            action.IsVisible = !string.IsNullOrEmpty(actionLabel);
        }

        private void MoveToCorner()
        {
            var screen = Screens.ScreenFromWindow(this) ?? Screens.Primary;
            if (screen is null)
            {
                return;
            }

            var area = screen.WorkingArea;
            var scale = screen.Scaling;
            var size = FrameSize ?? Bounds.Size;
            Position = new PixelPoint(
                area.Right - (int)Math.Ceiling(size.Width * scale) - ScreenMargin,
                area.Bottom - (int)Math.Ceiling(size.Height * scale) - ScreenMargin);
        }
    }
}
