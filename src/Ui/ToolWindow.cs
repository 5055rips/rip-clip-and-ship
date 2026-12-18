using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace RipClipShip.Ui;

public class ToolWindow : Window
{
    private const int WmSetIcon = 0x0080;
    private static readonly List<System.Drawing.Bitmap> IconBitmaps = new();
    private static readonly Dictionary<int, IntPtr> Icons = new();
    private static System.Drawing.Bitmap? Png;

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
        Dispatcher.BeginInvoke(DispatcherPriority.ContextIdle, () => SetTaskbarIcon(hwnd));
    }

    private static void SetTaskbarIcon(IntPtr hwnd)
    {
        var dpi = GetDpiForWindow(hwnd);
        if (dpi < 96)
            dpi = 96;
        var size = Math.Max(32, (int)Math.Round(32.0 * dpi / 96.0));
        var icon = IconFor(size);
        SendMessage(hwnd, WmSetIcon, (IntPtr)1, icon);
        SendMessage(hwnd, WmSetIcon, (IntPtr)0, icon);
    }

    private static IntPtr IconFor(int size)
    {
        if (Icons.TryGetValue(size, out var existing))
            return existing;
        var bitmap = new System.Drawing.Bitmap(size, size, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
        using (var graphics = System.Drawing.Graphics.FromImage(bitmap))
        {
            graphics.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
            graphics.PixelOffsetMode = System.Drawing.Drawing2D.PixelOffsetMode.HighQuality;
            graphics.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.HighQuality;
            graphics.Clear(System.Drawing.Color.Transparent);
            graphics.DrawImage(SourcePng(), new System.Drawing.Rectangle(0, 0, size, size));
        }

        IconBitmaps.Add(bitmap);
        var handle = bitmap.GetHicon();
        Icons[size] = handle;
        return handle;
    }

    private static System.Drawing.Bitmap SourcePng()
    {
        if (Png != null)
            return Png;
        var info = Application.GetResourceStream(new Uri("pack://application:,,,/Assets/icon.png", UriKind.Absolute));
        Png = new System.Drawing.Bitmap(info!.Stream);
        return Png;
    }

    [DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(IntPtr hwnd);

    [DllImport("user32.dll")]
    private static extern IntPtr SendMessage(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam);
}
