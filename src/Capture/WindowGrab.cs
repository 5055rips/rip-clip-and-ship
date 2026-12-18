namespace RipClipShip.Capture;

public readonly record struct MonitorSpan(int X, int Y, int Width, int Height);

public readonly record struct GrabRect(int OffsetX, int OffsetY, int Width, int Height);

public static class WindowGrab
{
    public static int MonitorFor(int left, int top, int width, int height, IReadOnlyList<MonitorSpan> monitors, int fallback)
    {
        var best = -1;
        var bestArea = 0L;
        for (var i = 0; i < monitors.Count; i++)
        {
            var area = Overlap(left, top, width, height, monitors[i]);
            if (area > bestArea)
            {
                bestArea = area;
                best = i;
            }
        }

        if (best >= 0)
            return best;
        return fallback >= 0 && fallback < monitors.Count ? fallback : 0;
    }

    // Exclusive fullscreen reports a window the size of its monitor. A title bar is larger than this gap.
    public static bool FillsMonitor(int width, int height, int monitorWidth, int monitorHeight)
    {
        if (width < 64 || height < 64 || monitorWidth < 64 || monitorHeight < 64)
            return false;
        return Math.Abs(width - monitorWidth) <= 8 && Math.Abs(height - monitorHeight) <= 8;
    }

    public static bool TryRegion(
        int windowLeft,
        int windowTop,
        int windowWidth,
        int windowHeight,
        int monitorLeft,
        int monitorTop,
        int monitorWidth,
        int monitorHeight,
        out GrabRect region)
    {
        region = default;
        if (windowWidth < 2 || windowHeight < 2 || monitorWidth < 2 || monitorHeight < 2)
            return false;
        var left = Math.Max(windowLeft, monitorLeft);
        var top = Math.Max(windowTop, monitorTop);
        var right = Math.Min(windowLeft + windowWidth, monitorLeft + monitorWidth);
        var bottom = Math.Min(windowTop + windowHeight, monitorTop + monitorHeight);
        var width = right - left;
        var height = bottom - top;
        if (width < 64 || height < 64)
            return false;
        region = new GrabRect(left - monitorLeft, top - monitorTop, width, height);
        return true;
    }

    public static bool TryCrop(
        int windowLeft,
        int windowTop,
        int windowWidth,
        int windowHeight,
        int monitorLeft,
        int monitorTop,
        int monitorWidth,
        int monitorHeight,
        out GrabRect crop)
    {
        crop = default;
        if (!TryRegion(windowLeft, windowTop, windowWidth, windowHeight, monitorLeft, monitorTop, monitorWidth, monitorHeight, out var region))
            return false;
        var xEven = region.OffsetX & ~1;
        var yEven = region.OffsetY & ~1;
        var width = (region.OffsetX + region.Width - xEven) & ~1;
        var height = (region.OffsetY + region.Height - yEven) & ~1;
        if (width < 64 || height < 64)
            return false;
        if (xEven <= 8 && yEven <= 8 && xEven + width >= monitorWidth - 8 && yEven + height >= monitorHeight - 8)
            return false;

        crop = new GrabRect(xEven, yEven, width, height);
        return true;
    }

    // Another window counts as covering the game when a real patch of it sits on the game.
    public static bool Overlaps(int left, int top, int width, int height, int otherLeft, int otherTop, int otherWidth, int otherHeight)
    {
        var x0 = Math.Max(left, otherLeft);
        var y0 = Math.Max(top, otherTop);
        var x1 = Math.Min(left + width, otherLeft + otherWidth);
        var y1 = Math.Min(top + height, otherTop + otherHeight);
        return x1 - x0 >= 32 && y1 - y0 >= 32;
    }

    private static long Overlap(int left, int top, int width, int height, MonitorSpan monitor)
    {
        var x0 = Math.Max(left, monitor.X);
        var y0 = Math.Max(top, monitor.Y);
        var x1 = Math.Min(left + width, monitor.X + monitor.Width);
        var y1 = Math.Min(top + height, monitor.Y + monitor.Height);
        if (x1 <= x0 || y1 <= y0)
            return 0;
        return (long)(x1 - x0) * (y1 - y0);
    }
}
