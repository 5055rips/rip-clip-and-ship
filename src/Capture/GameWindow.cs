using System.Diagnostics;
using RipClipShip.Native;

namespace RipClipShip.Capture;

public readonly record struct GameClient(IntPtr Window, uint ProcessId, int X, int Y, int Width, int Height);

public static class GameWindow
{
    public static bool TryClient(IEnumerable<string> processNames, uint processId, out GameClient client)
    {
        var names = processNames as IReadOnlyCollection<string> ?? processNames.ToArray();
        var pid = processId != 0 && IsWatched(processId, names) ? processId : ForegroundProcess(names);
        client = default;
        if (pid == 0)
            return false;

        // A small popup of the game can be the foreground window. Record the game's largest window, and nothing else.
        var best = 0L;
        var found = default(GameClient);
        User32.EnumWindows((hwnd, _) =>
        {
            User32.GetWindowThreadProcessId(hwnd, out var windowPid);
            if (windowPid != pid || !TryMatch(hwnd, names, out var cx, out var cy, out var cw, out var ch))
                return true;
            var area = (long)cw * ch;
            if (area > best)
            {
                best = area;
                found = new GameClient(hwnd, windowPid, cx, cy, cw, ch);
            }

            return true;
        }, IntPtr.Zero);

        if (best <= 0)
            return false;
        client = found;
        return true;
    }

    private static bool TryMatch(IntPtr hwnd, IEnumerable<string> processNames, out int x, out int y, out int width, out int height)
    {
        x = y = width = height = 0;
        // A minimized game is still that window. Recording stays on it instead of whatever is now in front.
        if (hwnd == IntPtr.Zero || !User32.IsWindowVisible(hwnd))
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

    private static uint ForegroundProcess(IReadOnlyCollection<string> names)
    {
        var hwnd = User32.GetForegroundWindow();
        if (hwnd == IntPtr.Zero)
            return 0;
        User32.GetWindowThreadProcessId(hwnd, out var pid);
        return IsWatched(pid, names) ? pid : 0;
    }

    internal static bool IsWatched(uint pid, IEnumerable<string> names)
    {
        if (pid == 0)
            return false;
        try
        {
            using var process = Process.GetProcessById((int)pid);
            return GameWatch.Matches(process.ProcessName, names);
        }
        catch
        {
            return false;
        }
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
