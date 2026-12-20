using System.Globalization;

namespace RipClipShip.Export;

internal static class DiscordTrim
{
    // Reject pre-roll, packet reordering and ambiguous timestamps. A successful
    // remux must contain exactly the selected video packets, in the same order.
    internal static bool TryCopy(string ffmpeg, string source, string temp, EncoderKind encoder,
        IReadOnlyList<int>? tracks, double start, double end, long cap, CancellationToken cancel)
    {
        if (FfmpegLocator.ProbeBeside(ffmpeg) is not { } probe) return false;
        try
        {
            var from = start.ToString("F6", CultureInfo.InvariantCulture);
            var to = end.ToString("F6", CultureInfo.InvariantCulture);
            if (start > 0 && Packets(probe, source, from + "%+#1", start, end, cancel) == null) return false;
            var expected = Packets(probe, source, from + "%" + to, start, end, cancel);
            if (expected == null) return false;
            var args = CaptureArguments.Fit(source, temp, encoder, 0, tracks, start, end,
                copyVideo: true, verifiedCut: true);
            FfmpegRun.Run(ffmpeg, args, cancel);
            if (new FileInfo(temp).Length > cap) return false;
            var actual = Packets(probe, temp, null, 0, end - start, cancel);
            return actual != null && expected.SequenceEqual(actual);
        }
        catch (Exception ex) when (ex is FfmpegException or IOException or System.ComponentModel.Win32Exception)
        {
            return false;
        }
    }

    private static List<string>? Packets(string probe, string path, string? range,
        double start, double end, CancellationToken cancel)
    {
        cancel.ThrowIfCancellationRequested();
        var args = new List<string> { "-v", "error", "-select_streams", "v:0", "-show_entries",
            "packet=pts_time,dts_time,flags,data_hash", "-show_data_hash", "crc32", "-of", "compact=p=0:nk=1" };
        if (range != null) args.AddRange(["-read_intervals", range]);
        args.Add(path);
        var data = AudioTracks.RunProbe(probe, args);
        cancel.ThrowIfCancellationRequested();
        var packets = new List<string>();
        foreach (var line in data.Split(['\r','\n'], StringSplitOptions.RemoveEmptyEntries))
        {
            var fields = line.Split('|');
            if (fields.Length != 4 || fields[0] != fields[1] || !fields[3].StartsWith("CRC32:") ||
                !double.TryParse(fields[0], NumberStyles.Float, CultureInfo.InvariantCulture, out var pts) ||
                !double.IsFinite(pts) || pts < start || pts >= end || fields[2].Contains('D')) return null;
            if (packets.Count == 0 && (!fields[2].StartsWith('K') || pts - start > (start == 0 ? .05 : .000001)))
                return null;
            packets.Add(fields[3]);
        }
        return packets.Count > 0 ? packets : null;
    }
}
