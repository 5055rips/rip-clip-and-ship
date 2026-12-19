namespace RipClipShip.Export;

public static class ClipExport
{
    public static string Remux(string ffmpeg, byte[] media, string mp4Path, bool fragmentedMp4 = false, IReadOnlyList<string>? titles = null)
    {
        var folder = Path.GetDirectoryName(mp4Path)!;
        var tsPath = fragmentedMp4
            ? Path.Combine(folder, Path.GetFileNameWithoutExtension(mp4Path) + ".frag.mp4")
            : Path.ChangeExtension(mp4Path, ".ts");
        Directory.CreateDirectory(folder);
        File.WriteAllBytes(tsPath, media);
        try
        {
            FfmpegRun.Run(ffmpeg, CaptureArguments.Remux(tsPath, mp4Path, titles));
        }
        finally
        {
            TryDelete(tsPath);
        }

        return mp4Path;
    }

    public static string Trim(string ffmpeg, string source, string dest, double startSeconds, double endSeconds)
    {
        var probe = Path.Combine(Path.GetDirectoryName(ffmpeg) ?? "", "ffprobe.exe");
        var titles = AudioTracks.Read(File.Exists(probe) ? probe : null, source).Select(track => track.Title).ToList();
        FfmpegRun.Run(ffmpeg, CaptureArguments.TrimCopy(source, dest, startSeconds, endSeconds, titles));
        return dest;
    }

    public static string Fit(string ffmpeg, EncoderKind encoder, string source, string dest, long targetBytes, double durationSeconds, IReadOnlyList<int>? audioTracks = null, double startSeconds = 0, double endSeconds = 0, string codec = "H.264", long selectionBytes = 0)
    {
        var bits = Bitrate.VideoBitsPerSecond(Bitrate.ShareBudget(targetBytes, selectionBytes), durationSeconds);
        for (var attempt = 0; attempt < 4; attempt++)
        {
            FfmpegRun.Run(ffmpeg, CaptureArguments.Fit(source, dest, encoder, bits, audioTracks, startSeconds, endSeconds, codec));
            var length = new FileInfo(dest).Length;
            if (length <= targetBytes)
                return dest;
            bits = Math.Max(150_000, (long)(bits * 0.85));
        }

        return dest;
    }

    public static byte[]? Frame(string ffmpeg, string video)
    {
        if (string.IsNullOrEmpty(ffmpeg) || !File.Exists(video))
            return null;
        try
        {
            // The instant the recording starts is often a black frame. One second in is the picture.
            var picture = Grab(ffmpeg, video, "1");
            return picture ?? Grab(ffmpeg, video, "0");
        }
        catch (Exception ex) when (ex is IOException or FfmpegException)
        {
            return null;
        }
    }

    private static byte[]? Grab(string ffmpeg, string video, string seconds)
    {
        using var process = FfmpegRun.Start(ffmpeg, Still(video, seconds), redirectStdout: true);
        var stderr = Task.Run(() => process.StandardError.ReadToEnd());
        using var copy = new MemoryStream();
        process.StandardOutput.BaseStream.CopyTo(copy);
        process.WaitForExit();
        stderr.Wait(2000);
        if (process.ExitCode != 0 || copy.Length == 0)
            return null;
        return copy.ToArray();
    }

    public static IReadOnlyList<string> Still(string video, string seconds = "1") =>
    [
        "-hide_banner",
        "-loglevel", "error",
        "-nostdin",
        "-ss", seconds,
        "-i", video,
        "-frames:v", "1",
        // The card and the player show this still until playback starts. 320 wide was being stretched over the whole frame.
        "-vf", "scale=min(1920\\,iw):-2",
        "-q:v", "2",
        "-f", "image2pipe",
        "-c:v", "mjpeg",
        "pipe:1",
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
