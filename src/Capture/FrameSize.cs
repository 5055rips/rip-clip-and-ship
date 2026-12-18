using System.Windows.Forms;

namespace RipClipShip.Capture;

public readonly record struct PixelSize(int Width, int Height);

public static class FrameSize
{
    public static PixelSize Screen(int monitorIndex)
    {
        var screens = System.Windows.Forms.Screen.AllScreens;
        if (screens.Length == 0)
            return new PixelSize(1920, 1080);
        var index = monitorIndex >= 0 && monitorIndex < screens.Length ? monitorIndex : 0;
        var bounds = screens[index].Bounds;
        return new PixelSize(Math.Max(2, bounds.Width), Math.Max(2, bounds.Height));
    }

    public static bool TryFit(int screenWidth, int screenHeight, int maxHeight, out int width, out int height)
    {
        width = screenWidth;
        height = screenHeight;
        if (screenWidth < 2 || screenHeight < 2)
            return false;
        if (maxHeight > 0 && height > maxHeight)
        {
            width = screenWidth * maxHeight / screenHeight;
            height = maxHeight;
        }

        width -= width % 2;
        height -= height % 2;
        return width >= 2 && height >= 2;
    }
}
