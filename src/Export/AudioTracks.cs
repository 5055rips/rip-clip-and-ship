using System.Text.Json;

namespace RipClipShip.Export;

public readonly record struct AudioTrack(int Index, string Title);

public static class AudioTracks
{
    public static IReadOnlyList<AudioTrack> Read(string? ffprobe, string file)
    {
        if (string.IsNullOrEmpty(ffprobe) || !File.Exists(file))
            return [];
        try
        {
            using var process = FfmpegRun.Start(ffprobe,
            [
                "-v", "error",
                "-select_streams", "a",
                "-show_entries", "stream_tags=title,name,handler_name",
                "-of", "json",
                file,
            ], redirectStdout: true);
            var json = process.StandardOutput.ReadToEnd();
            process.WaitForExit();
            using var doc = JsonDocument.Parse(json);
            if (!doc.RootElement.TryGetProperty("streams", out var streams))
                return [];
            var tracks = new List<AudioTrack>();
            var index = 0;
            foreach (var stream in streams.EnumerateArray())
            {
                var title = index == 0 ? "Game" : "Audio " + (index + 1);
                if (stream.TryGetProperty("tags", out var tags))
                    title = Named(tags) ?? title;
                tracks.Add(new AudioTrack(index, title));
                index++;
            }

            return tracks;
        }
        catch
        {
            return [];
        }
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
