using static System.FormattableString;

namespace RipClipShip.Capture;

// Read on demand only. Inspecting the replay must never create a snapshot,
// since handing out a snapshot prevents those pages from being reused.
internal readonly record struct ReplayMemory(double Seconds, double LimitSeconds, long Payload, long Pages, long Spare)
{
    public override string ToString() => Invariant(
        $"Replay: {Seconds:0.0}/{LimitSeconds:0} s | encoded data {MemoryReport.MiB(Payload)} | active pages {MemoryReport.MiB(Pages)} | reusable pages {MemoryReport.MiB(Spare)}");
}

internal static class MemoryReport
{
    internal static string MiB(long bytes) => Invariant($"{bytes / 1048576d:0.0} MiB");

    private static string Measure(string label, Process? process)
    {
        try
        {
            if (process != null && !process.HasExited)
            {
                process.Refresh();
                return $"{label}: working set {MiB(process.WorkingSet64)} | process peak {MiB(process.PeakWorkingSet64)} | private commit {MiB(process.PrivateMemorySize64)}";
            }
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException) { }
        return $"{label}: memory unavailable";
    }

    internal static string App()
    {
        using var host = Process.GetCurrentProcess();
        return Measure("Rip Clip & Ship", host) + Environment.NewLine +
            $"Managed heap: {MiB(GC.GetTotalMemory(false))} | full collections: {GC.CollectionCount(GC.MaxGeneration)}";
    }

    internal static string Recorder(Process? process, ReplayMemory replay, int tracks) =>
        Measure("FFmpeg", process) + Environment.NewLine + replay + $" | audio tracks: {tracks}";

    internal static string Obs(Process? process) => Measure("OBS", process) + Environment.NewLine +
        "Replay managed by OBS. Buffer size unavailable.";
}
