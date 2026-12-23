using System.Windows;
using System.Windows.Controls;
using System.Windows.Automation;
using Display = System.Windows.Forms.Screen;

namespace RipClipShip.Ui;

public sealed class DisplayPreview : StackPanel
{
    private readonly System.Windows.Controls.ComboBox _choices = new();
    private readonly TextBlock _info = new() { TextWrapping = TextWrapping.Wrap };
    private bool _refreshing;
    private string? _layout;
    internal event Action? Changed;

    public DisplayPreview()
    {
        Margin = new Thickness(0, 0, 0, 12);
        AutomationProperties.SetName(_choices, "Preview display");
        Children.Add(_info);
        Children.Add(_choices);
        _choices.SelectionChanged += (_, _) => { if (!_refreshing) Changed?.Invoke(); };
        _choices.DropDownOpened += (_, _) => Changed?.Invoke();
        Loaded += (_, _) => Changed?.Invoke();
    }

    internal PixelSize Estimate(Window owner, GameClient? game = null)
    {
        var screens = Display.AllScreens;
        if (screens.Length == 0) return FrameSize.Screen(0);
        if (game is { } client)
        {
            _choices.Visibility = Visibility.Collapsed;
            var monitor = Display.FromHandle(client.Window);
            var index = Array.FindIndex(screens, s => s.DeviceName == monitor.DeviceName);
            _info.Text = $"Following the game window on {Describe(monitor, index)}";
            return new PixelSize(client.Width, client.Height);
        }
        var key = string.Join("|", screens.Select(s => $"{s.DeviceName}{s.Bounds}{s.Primary}"));
        if (key != _layout)
        {
            _refreshing = true;
            try
            {
                _choices.Items.Clear();
                _choices.Items.Add("Automatic (this display)");
                for (var i = 0; i < screens.Length; i++) _choices.Items.Add(Describe(screens[i], i));
                _choices.SelectedIndex = 0;
                _layout = key;
            }
            finally { _refreshing = false; }
        }
        _choices.Visibility = screens.Length > 1 ? Visibility.Visible : Visibility.Collapsed;
        _info.Text = screens.Length > 1
            ? "Preview a display. Recording always follows the game window."
            : "Recording follows the game window.";
        return _choices.SelectedIndex > 0 ? FrameSize.Screen(_choices.SelectedIndex - 1) : FrameSize.ForWindow(owner);
    }

    private static string Describe(Display screen, int index)
    {
        var size = FrameSize.Screen(index);
        var name = screen.DeviceName.Split('\\').Last().Replace("DISPLAY", "Display ");
        return $"{name} ({size.Width}×{size.Height})" + (screen.Primary ? " Primary" : "");
    }
}
