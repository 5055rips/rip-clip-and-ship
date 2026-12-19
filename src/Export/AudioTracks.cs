using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace RipClipShip.Export;

public readonly record struct AudioTrack(int Index, string Title);

internal sealed record ClipMetadata(double Duration, bool IsAv1, IReadOnlyList<AudioTrack>? Tracks, int Width, int Height);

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
        return new ClipMetadata(time.TotalSeconds,
            metadata?.IsAv1 ?? streams.Any(line => line.Contains("Video: av1", StringComparison.Ordinal)),
            metadata?.Tracks ?? (streams.Length == 0 ? null : tracks), width, height);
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
                "-show_entries", "format=duration:stream=codec_type,codec_name,width,height:stream_tags=title,name,handler_name",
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
            var av1 = false;
            int width = 0, height = 0;
            foreach (var stream in streams.EnumerateArray())
            {
                if (!stream.TryGetProperty("codec_type", out var kind))
                    continue;
                if (kind.GetString() == "video" && width == 0)
                {
                    av1 = stream.TryGetProperty("codec_name", out var codec) && codec.GetString() == "av1";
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

            return new ClipMetadata(seconds, av1, tracks, width, height);
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or JsonException or FfmpegException or System.ComponentModel.Win32Exception)
        {
            return null;
        }
    }

    private static string RunProbe(string exe, IReadOnlyList<string> args, bool summary = false)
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
