using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace RipClipShip.Capture;

public readonly record struct PixelSize(int Width, int Height);

public static class FrameSize
{
    internal static PixelSize ForWindow(System.Windows.Window window)
    {
        var handle = new System.Windows.Interop.WindowInteropHelper(window).Handle;
        var display = System.Windows.Forms.Screen.FromHandle(handle);
        return TryPhysical(display.DeviceName, out var size) ? size :
            new PixelSize(display.Bounds.Width, display.Bounds.Height);
    }

    public static PixelSize Screen(int monitorIndex)
    {
        var screens = System.Windows.Forms.Screen.AllScreens;
        if (screens.Length == 0)
            return new PixelSize(1920, 1080);
        var index = monitorIndex >= 0 && monitorIndex < screens.Length ? monitorIndex : 0;
        var screen = screens[index];
        if (TryPhysical(screen.DeviceName, out var physical))
            return physical;
        var bounds = screen.Bounds;
        return new PixelSize(Math.Max(2, bounds.Width), Math.Max(2, bounds.Height));
    }

    // WinForms can report a scaled size. Capture uses the real pixels, and the estimate has to match.
    private static bool TryPhysical(string deviceName, out PixelSize size)
    {
        size = default;
        var mode = new DevMode { dmSize = (short)Marshal.SizeOf<DevMode>() };
        if (string.IsNullOrWhiteSpace(deviceName) || !EnumDisplaySettings(deviceName, -1, ref mode))
            return false;
        if (mode.dmPelsWidth < 2 || mode.dmPelsHeight < 2)
            return false;
        size = new PixelSize(mode.dmPelsWidth, mode.dmPelsHeight);
        return true;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool EnumDisplaySettings(string deviceName, int modeNum, ref DevMode devMode);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DevMode
    {
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string dmDeviceName;
        public short dmSpecVersion;
        public short dmDriverVersion;
        public short dmSize;
        public short dmDriverExtra;
        public int dmFields;
        public int dmPositionX;
        public int dmPositionY;
        public int dmDisplayOrientation;
        public int dmDisplayFixedOutput;
        public short dmColor;
        public short dmDuplex;
        public short dmYResolution;
        public short dmTTOption;
        public short dmCollate;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string dmFormName;
        public short dmLogPixels;
        public int dmBitsPerPel;
        public int dmPelsWidth;
        public int dmPelsHeight;
        public int dmDisplayFlags;
        public int dmDisplayFrequency;
    }

    internal static int EncoderLimit(string codec) => codec == "AV1" ? 8192 : 4096;

    public static bool TryFit(int screenWidth, int screenHeight, int maxHeight, out int width, out int height, int limit = int.MaxValue)
    {
        width = screenWidth;
        height = screenHeight;
        if (screenWidth < 2 || screenHeight < 2)
            return false;
        maxHeight = maxHeight > 0 ? Math.Min(limit, maxHeight) : limit;
        if (width > limit && (long)limit * height <= (long)maxHeight * width)
        {
            height = (int)((long)height * limit / width);
            width = limit;
        }
        else if (height > maxHeight)
        {
            width = screenWidth * maxHeight / screenHeight;
            height = maxHeight;
        }

        width -= width % 2;
        height -= height % 2;
        return width >= 2 && height >= 2;
    }
}
