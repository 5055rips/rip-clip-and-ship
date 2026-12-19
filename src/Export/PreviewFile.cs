using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace RipClipShip.Export;

// Windows' player, which the editor uses, does not open AV1. VLC does.
// The preview is a temporary H.264 copy. The saved clip stays AV1.
public static class PreviewFile
{
    private static readonly SemaphoreSlim Gate = new(1);
    private static readonly string Folder = Path.Combine(Path.GetTempPath(), "RipClipShip", "previews-v1");
    private const long MaxBytes = 2L * 1024 * 1024 * 1024;
    private const int MaxEntries = 6;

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

    public static bool NeedsPreview(string ffmpeg, string path)
    {
        var info = AudioTracks.Inspect(ffmpeg, FfmpegLocator.ProbeBeside(ffmpeg), path);
        return info.IsAv1 || info.Tracks?.Count > 1;
    }

    public static string Ensure(string ffmpeg, EncoderKind encoder, string source) =>
        Ensure(ffmpeg, encoder, source, AudioTracks.Inspect(ffmpeg, FfmpegLocator.ProbeBeside(ffmpeg), source), CancellationToken.None);

    internal static string Ensure(string ffmpeg, EncoderKind encoder, string source, ClipMetadata info, CancellationToken token,
        string? previousVideo = null, int[]? selected = null)
    {
        var tracks = info.Tracks?.Count ?? 1;
        if (!info.IsAv1 && tracks <= 1)
            return source;

        Gate.Wait(token);
        try
        {
            Directory.CreateDirectory(Folder);
            var file = new FileInfo(source);
            var key = $"{SourceKey(source)}-{file.Length:X16}-{file.LastWriteTimeUtc.Ticks:X16}";
            if (selected != null && selected.Length != tracks)
                key += "-mix" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join(",", selected))))[..16];
            var dest = Path.Combine(Folder, key + ".mp4");
            if (File.Exists(dest) && new FileInfo(dest).Length > 0)
            {
                File.SetLastWriteTimeUtc(dest, DateTime.UtcNow);
                Prune(dest);
                return dest;
            }

            var partial = Path.Combine(Folder, $"{key}-{Guid.NewGuid():N}.part.mp4");
            try
            {
                // Copy H.264 without re-encoding unless the video alone risks
                // exhausting the cache (e.g. five minutes of high-rate 4K).
                var copyMaster = !info.IsAv1 && file.Length < MaxBytes - 16 * 1024 * 1024;
                if (previousVideo != null && selected != null)
                {
                    var video = copyMaster ? source : previousVideo;
                    Run(ffmpeg, CaptureArguments.RemixPreview(source, video, partial, selected), token);
                }
                else if (copyMaster)
                {
                    Run(ffmpeg, CaptureArguments.PreviewMix(source, partial, tracks), token);
                }
                else
                {
                    var kbps = Bitrate.PreviewKbps(1920, 1080);
                    try
                    {
                        Run(ffmpeg, CaptureArguments.Preview(source, partial, encoder, info.IsAv1, kbps, tracks, maxHeight: 1080), token);
                    }
                    catch (FfmpegException) when (info.IsAv1)
                    {
                        Run(ffmpeg, CaptureArguments.Preview(source, partial, encoder, false, kbps, tracks, maxHeight: 1080), token);
                    }
                }

                token.ThrowIfCancellationRequested();
                var length = new FileInfo(partial).Length;
                if (length == 0 || length > MaxBytes)
                    throw new FfmpegException(length == 0 ? "The preview is empty." : "The preview exceeds the 2 GB cache limit.");
                File.Move(partial, dest, overwrite: true);
                Prune(dest);
                return dest;
            }
            finally
            {
                TryDelete(partial);
            }
        }
        finally
        {
            Gate.Release();
        }
    }

    private static void Run(string ffmpeg, IReadOnlyList<string> args, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        using var process = FfmpegRun.Start(ffmpeg, args, redirectStdout: false);
        using var registration = token.Register(() =>
        {
            try { process.Kill(); }
            catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception) { }
        });
        var error = process.StandardError.ReadToEnd();
        process.WaitForExit();
        token.ThrowIfCancellationRequested();
        if (process.ExitCode != 0)
            throw new FfmpegException(FfmpegRun.Tail(error));
    }

    private static string SourceKey(string source) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Path.GetFullPath(source).ToUpperInvariant())));

    internal static void Discard(string source)
    {
        Gate.Wait();
        try { Prune(null, SourceKey(source)); }
        finally { Gate.Release(); }
    }

    // Never sweep the save folder or the shared temp directory. Only recognize our exact file names.
    private static void Prune(string? current, string? discardKey = null)
    {
        try
        {
            var files = new DirectoryInfo(Folder).EnumerateFiles("*.mp4")
                .Where(f => Regex.IsMatch(f.Name, @"^[A-F0-9]{64}-[A-F0-9]{16}-[A-F0-9]{16}(-mix[A-F0-9]{16})?(-[a-f0-9]{32}\.part)?\.mp4$"))
                .OrderByDescending(f => f.FullName == current).ThenByDescending(f => f.LastWriteTimeUtc);
            long bytes = 0;
            var count = 0;
            foreach (var file in files)
            {
                if (discardKey != null)
                {
                    if (file.Name.StartsWith(discardKey + "-", StringComparison.Ordinal))
                        TryDelete(file.FullName);
                    continue;
                }
                if (file.Name.EndsWith(".part.mp4", StringComparison.Ordinal))
                {
                    if (file.LastWriteTimeUtc < DateTime.UtcNow.AddDays(-1))
                        TryDelete(file.FullName);
                    continue;
                }
                bytes += file.Length;
                if (++count > MaxEntries || bytes > MaxBytes)
                    TryDelete(file.FullName);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // A locked preview can be evicted on the next open.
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
