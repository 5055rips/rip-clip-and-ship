using System.Text;
using RipClipShip.Native;

namespace RipClipShip.Capture;

internal readonly record struct ObsTarget(string Window, string Exe, uint ProcessId, int Width, int Height);

internal static class ObsWindow
{
    public static string Encode(string title, string windowClass, string exe) =>
        Escape(title) + ":" + Escape(windowClass) + ":" + Escape(exe);

    public static string Escape(string value) =>
        (value ?? "").Replace("#", "#22", StringComparison.Ordinal).Replace(":", "#3A", StringComparison.Ordinal);

    public static bool TryTarget(AppSettings settings, uint gameProcessId, out ObsTarget target)
    {
        target = default;
        if (!GameWindow.TryClient(settings.WatchedProcesses, gameProcessId, out var client))
            return false;

        var title = new StringBuilder(512);
        var windowClass = new StringBuilder(256);
        User32.GetWindowText(client.Window, title, title.Capacity);
        User32.GetClassName(client.Window, windowClass, windowClass.Capacity);
        var exe = ExeName(client.ProcessId);
        if (string.IsNullOrWhiteSpace(exe))
            return false;

        target = new ObsTarget(Encode(title.ToString(), windowClass.ToString(), exe), exe, client.ProcessId, client.Width, client.Height);
        return true;
    }

    public static string ExeName(uint processId)
    {
        try
        {
            using var process = Process.GetProcessById((int)processId);
            var path = process.MainModule?.FileName;
            if (!string.IsNullOrWhiteSpace(path))
                return Path.GetFileName(path);
            return process.ProcessName.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
                ? process.ProcessName
                : process.ProcessName + ".exe";
        }
        catch
        {
            return "";
        }
    }

    public static string? DiscordWindow()
    {
        var pid = LoopbackFeed.FindDiscord();
        if (pid == 0)
            return null;
        var exe = ExeName(pid);
        return string.IsNullOrWhiteSpace(exe) ? null : Encode("Discord", "Chrome_WidgetWin_1", exe);
    }
}
