using System.Globalization;

namespace RipClipShip.Ui;

// FFmpeg seeks in the original MP4. Its stdout pipe supplies backpressure, so
// even a five-minute clip needs only the current bitmap and one incoming frame.
internal sealed class PreviewDecoder : IDisposable
{
    private readonly Process _process;
    private readonly object _processGate = new();
    private bool _disposed;
    private readonly Task<string> _errors;
    private readonly CancellationTokenRegistration _cancel;
    private readonly CancellationToken _token;

    internal PreviewDecoder(string ffmpeg, IReadOnlyList<string> args, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        _token = token;
        _process = FfmpegRun.Start(ffmpeg, args, redirectStdout: true);
        _errors = _process.StandardError.ReadToEndAsync();
        // Cancellation can originate on the WPF dispatcher. Process termination
        // belongs to a worker, including native decoder teardown.
        _cancel = token.UnsafeRegister(static state =>
            ThreadPool.UnsafeQueueUserWorkItem(static decoder => decoder.Stop(), (PreviewDecoder)state!, false), this);
    }

    internal int Read(Span<byte> buffer)
    {
        _token.ThrowIfCancellationRequested();
        var read = _process.StandardOutput.BaseStream.ReadAtLeast(buffer, buffer.Length, throwOnEndOfStream: false);
        if (read < buffer.Length)
        {
            _process.WaitForExit();
            _token.ThrowIfCancellationRequested();
            if (_process.ExitCode != 0)
                throw new FfmpegException(FfmpegRun.Tail(_errors.GetAwaiter().GetResult()));
        }
        return read;
    }

    private void Stop()
    {
        lock (_processGate)
        {
            if (_disposed) return;
            try { _process.Kill(); }
            catch (InvalidOperationException) { }
            catch (System.ComponentModel.Win32Exception error) { Debug.WriteLine(error.Message); }
        }
    }

    public void Dispose()
    {
        _cancel.Dispose();
        Stop();
        _process.WaitForExit();
        lock (_processGate)
        {
            _disposed = true;
            _process.Dispose();
        }
    }

    private static string Seconds(double seconds) => seconds.ToString("0.000###", CultureInfo.InvariantCulture);

    internal static (int Width, int Height) Size(ClipMetadata info, bool still = false, bool reduced = false, bool detail = false)
    {
        if (info.Width < 2 || info.Height < 2)
            throw new FfmpegException("Could not read the video dimensions.");
        if (still && detail) still = reduced = false; // Inspect at normal playback resolution.
        var maxWidth = still ? 640d : reduced ? 960d : 1280d;
        var maxHeight = still ? 360d : reduced ? 540d : 720d;
        var scale = Math.Min(1, Math.Min(maxWidth / info.Width, maxHeight / info.Height));
        int Even(int pixels) => Math.Max(2, (int)Math.Round(pixels * scale / 2) * 2);
        return (Even(info.Width), Even(info.Height));
    }

    // Use the original frame timestamps to sample VFR recordings at a fixed
    // preview cadence. Neither this cap nor the display size affects exports.
    internal const int Fps = 30;

    internal static List<string> Video(string file, ClipMetadata info, EncoderKind gpu, double start, bool still, bool reduced = false, bool detail = false)
    {
        var (width, height) = Size(info, still, reduced, detail);
        var args = new List<string> { "-nostdin", "-v", "error", "-ss", Seconds(start) };
        if (!still && gpu == EncoderKind.Nvenc)
            args.AddRange(["-c:v", info.IsAv1 ? "av1_cuvid" : "h264_cuvid", "-resize", $"{width}x{height}"]);
        else if (!still && gpu != EncoderKind.None)
            args.AddRange(["-hwaccel", "d3d11va", "-c:v", info.IsAv1 ? "av1" : "h264"]);
        else
            args.AddRange(["-threads:v", still ? "2" : "4"]);

        args.AddRange(["-i", file, "-map", "0:v:0", "-an", "-filter_threads", "2", "-vf",
            (still ? "" : $"fps={Fps}:start_time=0,") +
            $"scale={width}:{height}:flags=fast_bilinear:in_color_matrix=bt709:out_range=pc,format=bgra"]);
        if (still)
            args.AddRange(["-frames:v", "1"]);
        args.AddRange(["-threads:v", "1", "-fps_mode", "passthrough", "-f", "rawvideo", "pipe:1"]);
        return args;
    }

    internal static List<string> Audio(string file, int tracks, double start, double length)
    {
        // Keep stereo pairs separate for live track switches. Pad short tracks
        // so a silent mic or late Discord start cannot cut off the game audio.
        var channels = Enumerable.Range(0, tracks).Select(i =>
            $"[0:a:{i}]aresample=48000:async=1:first_pts=0,aformat=sample_fmts=s16:channel_layouts=stereo,apad[a{i}]");
        var filter = string.Join(";", channels);
        if (tracks > 1)
            filter += ";" + string.Concat(Enumerable.Range(0, tracks).Select(i => $"[a{i}]")) + $"amerge=inputs={tracks}[out]";
        return ["-nostdin", "-v", "error", "-ss", Seconds(start), "-i", file, "-vn",
            "-filter_complex_threads", "1", "-filter_complex", filter, "-map", tracks == 1 ? "[a0]" : "[out]",
            "-t", Seconds(length), "-c:a", "pcm_s16le", "-f", "s16le", "pipe:1"];
    }
}
