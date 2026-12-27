using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace RipClipShip.Export;

public readonly record struct AudioTrack(int Index, string Title);

internal sealed record ClipMetadata(double Duration, string VideoCodec, IReadOnlyList<AudioTrack>? Tracks,
    int Width, int Height, double FrameRate = 0, long VideoBits = 0, bool PlainMp4 = false)
{
    internal bool CanDecodeOnGpu { get; init; }
    public bool IsAv1 => VideoCodec == "av1";
}

public static class AudioTracks
{
    public static IReadOnlyList<AudioTrack> Read(string? ffprobe, string file) =>
        Probe(ffprobe, file)?.Tracks ?? [];

    // Read the timeline and the *audio-relative* stream indices together, off the UI thread.
    internal static ClipMetadata Inspect(string ffmpeg, string? ffprobe, string file)
    {
        if (!File.Exists(file))
            throw new FileNotFoundException("The original clip is no longer available.", file);
        var metadata = Probe(ffprobe, file);
        if (metadata is { Duration: > 0, Width: > 0, Height: > 0 })
            return metadata;

        // Some installations only have ffmpeg. Its input summary also lists the streams.
        var summary = RunProbe(ffmpeg, ["-hide_banner", "-nostdin", "-i", file], summary: true);
        var duration = Regex.Match(summary, @"Duration:\s*(\d+:\d+:[\d.]+)");
        if (!TimeSpan.TryParse(duration.Groups[1].Value, CultureInfo.InvariantCulture, out var time) || time <= TimeSpan.Zero)
            throw new FfmpegException("Could not read the clip duration. Check that the original video plays.");
        var streams = summary.Split('\n').Where(line => line.TrimStart().StartsWith("Stream #0:", StringComparison.Ordinal)).ToArray();
        var tracks = streams.Where(line => line.Contains("Audio:", StringComparison.Ordinal))
            .Select((_, index) => new AudioTrack(index, "Audio " + (index + 1))).ToArray();
        var video = streams.FirstOrDefault(line => line.Contains("Video:", StringComparison.Ordinal)) ?? "";
        // Stream IDs such as [0x1] precede the picture dimensions.
        var size = Regex.Match(video, @"\b([1-9]\d{0,5})x([1-9]\d{0,5})\b");
        int.TryParse(size.Groups[1].Value, out var width);
        int.TryParse(size.Groups[2].Value, out var height);
        var codec = Regex.Match(video, @"Video:\s*(\w+)").Groups[1].Value;
        var rate = Regex.Match(video, @"([\d.]+) tbr\b");
        if (!rate.Success)
            rate = Regex.Match(video, @"([\d.]+) fps\b");
        long.TryParse(Regex.Match(video, @"(\d+) kb/s").Groups[1].Value, out var kbps);
        return new ClipMetadata(time.TotalSeconds, codec, metadata?.Tracks ?? (streams.Length == 0 ? null : tracks),
            width, height, ParseRate(rate.Groups[1].Value), kbps * 1000);
    }

    private static double ParseRate(string? text)
    {
        if (string.IsNullOrEmpty(text))
            return 0;
        var parts = text.Split('/');
        if (!double.TryParse(parts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out var rate))
            return 0;
        if (parts.Length == 2)
        {
            if (!double.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var denominator) || denominator <= 0)
                return 0;
            rate /= denominator;
        }
        return rate is > 0 and <= 1000 ? rate : 0;
    }

    private static ClipMetadata? Probe(string? ffprobe, string file)
    {
        if (string.IsNullOrEmpty(ffprobe) || !File.Exists(file))
            return null;
        try
        {
            var json = RunProbe(ffprobe,
            [
                "-v", "error",
                "-show_entries", "format=duration:stream=codec_type,codec_name,pix_fmt,width,height,r_frame_rate,avg_frame_rate,bit_rate:stream_tags=title,name,handler_name",
                "-of", "json",
                file,
            ]);
            using var doc = JsonDocument.Parse(json);
            if (!doc.RootElement.TryGetProperty("streams", out var streams) || streams.GetArrayLength() == 0)
                return null;
            var seconds = 0d;
            if (doc.RootElement.TryGetProperty("format", out var format) && format.TryGetProperty("duration", out var duration))
                double.TryParse(duration.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out seconds);
            if (!double.IsFinite(seconds) || seconds >= TimeSpan.MaxValue.TotalSeconds)
                seconds = 0;
            var tracks = new List<AudioTrack>();
            var videoCodec = "";
            bool yuv420 = false;
            double frameRate = 0;
            long videoBits = 0;
            int width = 0, height = 0;
            foreach (var stream in streams.EnumerateArray())
            {
                if (!stream.TryGetProperty("codec_type", out var kind))
                    continue;
                if (kind.GetString() == "video" && width == 0)
                {
                    videoCodec = stream.TryGetProperty("codec_name", out var codec) ? codec.GetString() ?? "" : "";
                    yuv420 = stream.TryGetProperty("pix_fmt", out var formatName) && formatName.GetString() == "yuv420p";
                    if (stream.TryGetProperty("r_frame_rate", out var rate))
                        frameRate = ParseRate(rate.GetString());
                    if (frameRate == 0 && stream.TryGetProperty("avg_frame_rate", out var average))
                        frameRate = ParseRate(average.GetString());
                    if (stream.TryGetProperty("bit_rate", out var bits))
                        long.TryParse(bits.ToString(), out videoBits);
                    if (stream.TryGetProperty("width", out var w) && stream.TryGetProperty("height", out var h))
                    {
                        width = w.GetInt32();
                        height = h.GetInt32();
                    }
                }
                if (kind.GetString() != "audio")
                    continue;
                var index = tracks.Count;
                var title = index == 0 ? "Game" : "Audio " + (index + 1);
                if (stream.TryGetProperty("tags", out var tags))
                    title = Named(tags) ?? title;
                tracks.Add(new AudioTrack(index, title));
            }

            // Only a fully enumerated single-video file with no extra streams is eligible
            // for sharing unchanged. Never infer this from the fallback text probe.
            var plain = streams.GetArrayLength() == 1 + tracks.Count && tracks.Count <= 1 &&
                streams.EnumerateArray().All(s => s.TryGetProperty("codec_name", out var c) &&
                    c.GetString() is "aac" or "h264" or "av1") &&
                (tracks.Count == 0 || streams.EnumerateArray().Any(s => s.GetProperty("codec_name").GetString() == "aac"));
            return new ClipMetadata(seconds, videoCodec, tracks, width, height, frameRate, videoBits, plain)
                { CanDecodeOnGpu = yuv420 && videoCodec is "av1" or "h264" };
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or JsonException or FfmpegException or System.ComponentModel.Win32Exception)
        {
            return null;
        }
    }

    internal static string RunProbe(string exe, IReadOnlyList<string> args, bool summary = false)
    {
        using var process = FfmpegRun.Start(exe, args, redirectStdout: true);
        var stdout = process.StandardOutput.ReadToEndAsync();
        var stderr = process.StandardError.ReadToEndAsync();
        if (!process.WaitForExit(8000))
        {
            process.Kill(entireProcessTree: true);
            throw new FfmpegException("Reading the clip details timed out.");
        }

        // ffmpeg -i intentionally exits nonzero because there is no output.
        if (summary)
            return stderr.GetAwaiter().GetResult();
        if (process.ExitCode != 0)
            throw new FfmpegException(FfmpegRun.Tail(stderr.GetAwaiter().GetResult()));
        return stdout.GetAwaiter().GetResult();
    }

    private static string? Named(JsonElement tags)
    {
        foreach (var key in new[] { "title", "name" })
        {
            if (tags.TryGetProperty(key, out var named))
            {
                var text = named.GetString();
                if (!string.IsNullOrWhiteSpace(text))
                    return text;
            }
        }

        if (tags.TryGetProperty("handler_name", out var handler))
        {
            var text = handler.GetString();
            if (!string.IsNullOrWhiteSpace(text) && text != "SoundHandler" && text != "VideoHandler")
                return text;
        }

        return null;
    }
}
