using System.Globalization;
using System.Text;

namespace RipClipShip.Export;

// Windows' player, which the editor uses, does not open AV1. VLC does.
// The preview is a temporary H.264 copy. The saved clip stays AV1.
public static class PreviewFile
{
    private static readonly object Gate = new();
    public static bool IsAv1(string path)
    {
        try
        {
            using var stream = File.OpenRead(path);
            var buf = new byte[64];
            var read = stream.Read(buf, 0, buf.Length);
            return Encoding.ASCII.GetString(buf, 0, read).Contains("av01", StringComparison.Ordinal);
        }
        catch (IOException)
        {
            return false;
        }
        catch (UnauthorizedAccessException)
        {
            return false;
        }
    }

    public static string Ensure(string ffmpeg, EncoderKind encoder, string source)
    {
        lock (Gate)
            return Build(ffmpeg, encoder, source);
    }

    private static string Build(string ffmpeg, EncoderKind encoder, string source)
    {
        var folder = Path.Combine(Path.GetTempPath(), "RipClipShip");
        Directory.CreateDirectory(folder);
        var dest = Path.Combine(
            folder,
            Path.GetFileNameWithoutExtension(source) + "-" + File.GetLastWriteTimeUtc(source).Ticks.ToString(CultureInfo.InvariantCulture) + "-full.mp4");
        if (File.Exists(dest) && new FileInfo(dest).Length > 0)
            return dest;

        var partial = dest + ".part.mp4";
        var kbps = PictureKbps(ffmpeg, source);
        try
        {
            try
            {
                FfmpegRun.Run(ffmpeg, CaptureArguments.Preview(source, partial, encoder, hardwareDecode: true, kbps));
            }
            catch (FfmpegException)
            {
                TryDelete(partial);
                FfmpegRun.Run(ffmpeg, CaptureArguments.Preview(source, partial, encoder, hardwareDecode: false, kbps));
            }

            if (!File.Exists(partial) || new FileInfo(partial).Length == 0)
                throw new FfmpegException("The preview file is empty.");
            File.Move(partial, dest, overwrite: true);
            return dest;
        }
        catch
        {
            TryDelete(partial);
            throw;
        }
    }

    private static int PictureKbps(string ffmpeg, string source)
    {
        try
        {
            using var process = FfmpegRun.Start(ffmpeg, ["-hide_banner", "-i", source], redirectStdout: true);
            var text = process.StandardError.ReadToEnd();
            process.WaitForExit(8000);
            var mark = text.IndexOf("Video:", StringComparison.Ordinal);
            if (mark < 0)
                return 16000;
            var slice = text[mark..];
            var x = slice.IndexOf('x');
            while (x > 0 && !char.IsDigit(slice[x - 1]))
                x = slice.IndexOf('x', x + 1);
            if (x <= 0)
                return 16000;
            var widthStart = x - 1;
            while (widthStart > 0 && char.IsDigit(slice[widthStart - 1]))
                widthStart--;
            var heightEnd = x + 1;
            while (heightEnd < slice.Length && char.IsDigit(slice[heightEnd]))
                heightEnd++;
            if (!int.TryParse(slice[widthStart..x], out var width) || !int.TryParse(slice[(x + 1)..heightEnd], out var height))
                return 16000;
            return Bitrate.PreviewKbps(width, height);
        }
        catch (Exception ex) when (ex is IOException or FfmpegException)
        {
            return 16000;
        }
    }

    private static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path))
                File.Delete(path);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }
}
