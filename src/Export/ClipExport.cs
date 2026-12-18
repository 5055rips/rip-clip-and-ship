namespace RipClipShip.Export;

public static class ClipExport
{
    public static string Remux(string ffmpeg, byte[] transportStream, string mp4Path)
    {
        var tsPath = Path.ChangeExtension(mp4Path, ".ts");
        Directory.CreateDirectory(Path.GetDirectoryName(mp4Path)!);
        File.WriteAllBytes(tsPath, transportStream);
        try
        {
            FfmpegRun.Run(ffmpeg, CaptureArguments.Remux(tsPath, mp4Path));
        }
        finally
        {
            TryDelete(tsPath);
        }

        return mp4Path;
    }

    public static string Trim(string ffmpeg, string source, string dest, double startSeconds, double endSeconds)
    {
        FfmpegRun.Run(ffmpeg, CaptureArguments.TrimCopy(source, dest, startSeconds, endSeconds));
        return dest;
    }

    public static string Fit(string ffmpeg, EncoderKind encoder, string source, string dest, long targetBytes, double durationSeconds, IReadOnlyList<int>? audioTracks = null, double startSeconds = 0, double endSeconds = 0)
    {
        var bits = Bitrate.VideoBitsPerSecond(targetBytes, durationSeconds);
        for (var attempt = 0; attempt < 4; attempt++)
        {
            FfmpegRun.Run(ffmpeg, CaptureArguments.Fit(source, dest, encoder, bits, audioTracks, startSeconds, endSeconds));
            var length = new FileInfo(dest).Length;
            if (length <= targetBytes)
                return dest;
            bits = Math.Max(150_000, (long)(bits * 0.85));
        }

        return dest;
    }

    public static void Thumbnail(string ffmpeg, string video, string jpeg)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(jpeg)!);
        try
        {
            FfmpegRun.Run(ffmpeg, Still(video, jpeg, "1"));
        }
        catch (FfmpegException)
        {
            FfmpegRun.Run(ffmpeg, Still(video, jpeg, "0"));
        }
    }

    private static string[] Still(string video, string jpeg, string seconds) =>
    [
        "-y",
        "-ss",
        seconds,
        "-i",
        video,
        "-frames:v",
        "1",
        "-vf",
        "scale=320:-2",
        jpeg,
    ];

    public static void CopyFileToClipboard(string path)
    {
        var files = new System.Collections.Specialized.StringCollection { path };
        var data = new System.Windows.DataObject();
        data.SetFileDropList(files);
        System.Windows.Clipboard.SetDataObject(data, copy: true);
    }

    private static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path))
                File.Delete(path);
        }
        catch
        {
            // The temp transport stream can be removed later.
        }
    }
}
