using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace RipClipShip.Ui;

public class ToolWindow : Window
{
    public ToolWindow()
    {
        Background = new SolidColorBrush(Color.FromRgb(0x14, 0x14, 0x14));
        Foreground = new SolidColorBrush(Color.FromRgb(0xF2, 0xF2, 0xF2));
        FontFamily = new System.Windows.Media.FontFamily("Segoe UI");
        FontSize = 14;
        Icon = BitmapFrame.Create(new Uri("pack://application:,,,/Assets/icon.png", UriKind.Absolute));
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        var hwnd = new WindowInteropHelper(this).Handle;
        Native.User32.SetWindowDisplayAffinity(hwnd, Native.User32.ExcludeFromCapture);
    }
}
