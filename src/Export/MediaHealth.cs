using System.Globalization;
using System.Text.Json;
using static System.FormattableString;

namespace RipClipShip.Export;

// Only numeric stream data and allowlisted codec names enter a report.
internal sealed record MediaHealth(int Width, int Height, string Codec, double? Fps, double? Start,
    double? Duration, double? Mbps, int AudioCount, double? AudioStart, double? AudioEnd)
{
    private static string SafeCodec(string codec) => codec switch
    {
        "h264" => "H.264", "av1" => "AV1", "hevc" => "HEVC", _ => "unknown"
    };

    internal static MediaHealth? Probe(string ffmpeg, string path)
    {
        var probe = FfmpegLocator.ProbeBeside(ffmpeg);
        if (probe == null) return null;
        try
        {
            return Parse(AudioTracks.RunProbe(probe, ["-v", "error", "-show_entries",
                "stream=codec_type,codec_name,width,height,avg_frame_rate,bit_rate,start_time,duration",
                "-of", "json", path]));
        }
        catch (Exception e) when (e is IOException or JsonException or FfmpegException or
            InvalidOperationException or System.ComponentModel.Win32Exception) { return null; }
    }

    internal static MediaHealth? Parse(string json)
    {
        using var doc = JsonDocument.Parse(json);
        if (!doc.RootElement.TryGetProperty("streams", out var streams)) return null;
        string Field(JsonElement item, string key) => item.TryGetProperty(key, out var v) ? v.ToString() : "";
        double? Number(string value) => double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture,
            out var d) && double.IsFinite(d) ? d : null;
        var all = streams.EnumerateArray().ToArray();
        var v = all.FirstOrDefault(s => Field(s, "codec_type") == "video");
        if (v.ValueKind != JsonValueKind.Object) return null;
        var audio = all.Where(s => Field(s, "codec_type") == "audio").ToArray();
        var start = Number(Field(v, "start_time"));
        var duration = Number(Field(v, "duration"));
        var rate = Field(v, "avg_frame_rate").Split('/');
        var divisor = rate.Length == 1 ? 1 : Number(rate[1]);
        var fps = divisor > 0 ? Number(rate[0]) / divisor : null;
        // Signed audio minus video offsets. Use the largest absolute difference across tracks.
        double? Offset(bool end) => audio.Select(a => Number(Field(a, "start_time")) - start +
            (end ? Number(Field(a, "duration")) - duration : 0))
            .MaxBy(d => Math.Abs(d ?? 0) + (d.HasValue ? 1 : 0));
        return new((int)(Number(Field(v, "width")) ?? 0), (int)(Number(Field(v, "height")) ?? 0),
            SafeCodec(Field(v, "codec_name")) == "unknown" ? "unknown" : Field(v, "codec_name"), fps, start, duration, Number(Field(v, "bit_rate")) / 1e6,
            audio.Length, Offset(false), Offset(true));
    }

    public override string ToString()
    {
        string Offset(double? d) => d is not double v ? "unknown" : Math.Abs(v) < .0005 ? "aligned" :
            Invariant($"{Math.Abs(v) * 1000:0} ms {(v < 0 ? "before" : "after")} video");
        return Invariant($"{Width}x{Height} {SafeCodec(Codec)}") +
            (Duration > 0 ? Invariant($" | video {Duration:0.00}s") : "") +
            (Fps > 0 ? Invariant($" | {Fps:0.0} fps encoded") : "") +
            (Mbps > 0 ? Invariant($" | {Mbps:0.00} Mbps") : "") + Environment.NewLine +
            (AudioCount == 0 ? "No audio tracks" :
                $"Audio timing{(AudioCount > 1 ? $" (largest offsets across {AudioCount} tracks)" : "")}: " +
                $"start {Offset(AudioStart)}, end {Offset(AudioEnd)}");
    }
}

internal sealed record MotionScan(int Count, double Total, double Longest)
{
    internal static MotionScan? Analyze(string ffmpeg, string path, double? end, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        using var process = FfmpegRun.Start(ffmpeg, ["-nostdin", "-v", "error", "-threads", "2", "-filter_threads", "1",
            "-i", path, "-map", "0:v:0", "-an", "-vf",
            "fps=10,scale=320:-2:flags=area,freezedetect=n=-45dB:d=0.5,metadata=mode=print:file=-",
            "-f", "null", "-"], redirectStdout: true);
        using var registration = token.Register(() =>
        {
            try { process.Kill(); }
            catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception) { }
        });
        var errors = process.StandardError.BaseStream.CopyToAsync(Stream.Null);
        var scan = Parse(process.StandardOutput, end);
        process.WaitForExit();
        token.ThrowIfCancellationRequested();
        errors.GetAwaiter().GetResult();
        return process.ExitCode == 0 ? scan : null;
    }

    internal static MotionScan Parse(TextReader output, double? end)
    {
        int count = 0;
        double total = 0, longest = 0;
        double? start = null;
        void Add(double duration)
        {
            if (duration < 0.499) return;
            count++;
            total += duration;
            longest = Math.Max(longest, duration);
        }
        while (output.ReadLine() is { } line)
        {
            var pair = line.Split('=', 2);
            if (pair.Length != 2 || !double.TryParse(pair[1], NumberStyles.Float, CultureInfo.InvariantCulture,
                    out var value) || !double.IsFinite(value)) continue;
            if (pair[0] == "lavfi.freezedetect.freeze_start") start = value;
            if (pair[0] == "lavfi.freezedetect.freeze_duration") { Add(value); start = null; }
        }
        if (end - start is double trailing) Add(trailing);
        return new(count, total, longest);
    }

    public override string ToString() =>
        Invariant($"Near-still periods (>=0.5s): {Count}, ~{Total:0.0}s total, longest ~{Longest:0.0}s") +
        Environment.NewLine + "Static scenes and menus also count.";
}
