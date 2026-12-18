using System.Diagnostics;
using RipClipShip.Native;

namespace RipClipShip.Capture;

public static class GameWindow
{
    public static bool TryClient(IEnumerable<string> processNames, out int x, out int y, out int width, out int height)
    {
        var names = processNames as IReadOnlyCollection<string> ?? processNames.ToArray();
        var foreground = User32.GetForegroundWindow();
        if (TryMatch(foreground, names, out x, out y, out width, out height))
            return true;

        var best = 0L;
        var foundX = 0;
        var foundY = 0;
        var foundW = 0;
        var foundH = 0;
        User32.EnumWindows((hwnd, _) =>
        {
            if (!TryMatch(hwnd, names, out var cx, out var cy, out var cw, out var ch))
                return true;
            var area = (long)cw * ch;
            if (area > best)
            {
                best = area;
                foundX = cx;
                foundY = cy;
                foundW = cw;
                foundH = ch;
            }

            return true;
        }, IntPtr.Zero);

        if (best <= 0)
        {
            x = y = width = height = 0;
            return false;
        }

        x = foundX;
        y = foundY;
        width = foundW;
        height = foundH;
        return true;
    }

    private static bool TryMatch(IntPtr hwnd, IEnumerable<string> processNames, out int x, out int y, out int width, out int height)
    {
        x = y = width = height = 0;
        if (hwnd == IntPtr.Zero || !User32.IsWindowVisible(hwnd) || User32.IsIconic(hwnd))
            return false;
        User32.GetWindowThreadProcessId(hwnd, out var pid);
        if (pid == 0)
            return false;
        try
        {
            using var process = Process.GetProcessById((int)pid);
            if (!GameWatch.Matches(process.ProcessName, processNames))
                return false;
        }
        catch
        {
            return false;
        }

        return TryClientRect(hwnd, out x, out y, out width, out height);
    }

    private static bool TryClientRect(IntPtr hwnd, out int x, out int y, out int width, out int height)
    {
        x = y = width = height = 0;
        if (!User32.GetClientRect(hwnd, out var rect))
            return false;
        var origin = new User32.Point();
        if (!User32.ClientToScreen(hwnd, ref origin))
            return false;
        width = rect.Right - rect.Left;
        height = rect.Bottom - rect.Top;
        if (width < 64 || height < 64)
            return false;
        x = origin.X;
        y = origin.Y;
        return true;
    }
}
