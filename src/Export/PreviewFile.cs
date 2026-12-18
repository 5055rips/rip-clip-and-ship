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
            Path.GetFileNameWithoutExtension(source) + "-" + File.GetLastWriteTimeUtc(source).Ticks.ToString(CultureInfo.InvariantCulture) + "-g15.mp4");
        if (File.Exists(dest) && new FileInfo(dest).Length > 0)
            return dest;

        var partial = dest + ".part.mp4";
        try
        {
            try
            {
                FfmpegRun.Run(ffmpeg, CaptureArguments.Preview(source, partial, encoder, hardwareDecode: true));
            }
            catch (FfmpegException)
            {
                TryDelete(partial);
                FfmpegRun.Run(ffmpeg, CaptureArguments.Preview(source, partial, encoder, hardwareDecode: false));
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
