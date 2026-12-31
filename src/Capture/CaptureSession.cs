using RipClipShip.Native;

namespace RipClipShip.Capture;

public sealed class CaptureSession : IDisposable
{
    private readonly object _gate = new();
    private Process? _process;
    private CancellationTokenSource? _readCancel;
    private LoopbackFeed? _gameFeed;
    private LoopbackFeed? _discordFeed;
    private LoopbackFeed? _micFeed;
    private WindowCapture? _window;
    private FrameFeed? _frames;
    private bool _directDisabled;
    private GrabSourceSize _grab;

    public IClipBuffer Ring { get; private set; } = new TsRing(300, Bitrate.BufferBytes(12_000_000, 300));
    public string? LastError { get; private set; }
    public IReadOnlyList<string> AudioTitles { get; private set; } = ["Game"];

    internal FrameHealth? Health => _frames?.Health;

    internal string MemoryDetails()
    {
        lock (_gate)
        {
            var replay = Ring switch
            {
                TsRing ts => ts.Memory,
                Mp4Ring mp4 => mp4.Memory,
                _ => default
            };
            return MemoryReport.Recorder(_process, replay, AudioTitles.Count);
        }
    }

    internal CaptureStats? LiveHealth()
    {
        var frames = _frames;
        var end = frames?.ElapsedSeconds ?? 0;
        return end > 0 ? frames?.Health?.Read(end, 10, end - Ring.LatestSeconds) : null;
    }

    public double RecordedSeconds
    {
        get
        {
            lock (_gate)
                return _frames?.ElapsedSeconds ?? 0;
        }
    }

    // The hotkey can land while the encoder is still finishing the last pictures.
    // Wait until those pictures are in the buffer, and stop if encoding stalls.
    public ClipSnapshot SnapshotAt(IClipBuffer ring, double seconds)
    {
        var waiting = Stopwatch.StartNew();
        var latest = ring.LatestSeconds;
        var progressed = TimeSpan.Zero;
        while (latest < seconds && waiting.Elapsed < TimeSpan.FromSeconds(15))
        {
            if (!IsRunning || !ReferenceEquals(Ring, ring))
                break;
            Thread.Sleep(15);
            var now = ring.LatestSeconds;
            if (now > latest)
            {
                latest = now;
                progressed = waiting.Elapsed;
            }
            else if (waiting.Elapsed - progressed >= TimeSpan.FromSeconds(4))
                break;
        }
        return ring.Snapshot(seconds);
    }

    public uint GameProcessId
    {
        get
        {
            lock (_gate)
                return _grab.ProcessId;
        }
    }

    public bool IsRunning
    {
        get
        {
            lock (_gate)
                return _process is { HasExited: false } && _frames?.DirectError == null;
        }
    }

    public bool Start(string ffmpeg, AppSettings settings, EncoderKind encoder, string? microphone, uint gameProcessId = 0)
    {
        lock (_gate)
        {
            if (IsRunning)
                return true;
            if (_process != null)
                Stop();
            if (encoder == EncoderKind.None)
            {
                LastError = "No hardware encoder found.";
                return false;
            }

            if (!TryGrab(settings, gameProcessId, out var source))
            {
                LastError = "The game window is not open.";
                return false;
            }

            try
            {
                _window = WindowCapture.Start(source.Window, settings.MaxHeight, settings.FrameRate, settings.Codec);
                _frames = CreateFeed(ffmpeg, settings, encoder, _window);
                LastError = null;
                StartEncoder(ffmpeg, settings, encoder, microphone, source, _window, _frames);
            }
            catch (Exception ex)
            {
                Stop();
                LastError = ex.Message;
                return false;
            }

            _readCancel = new CancellationTokenSource();
            var process = _process!;
            var token = _readCancel.Token;
            var ring = Ring;
            _grab = source;
            // A read from the previous process may finish after a restart.
            var feed = _frames!;
            Task.Run(() => PumpStdout(process, ring, feed, settings.FrameRate, token));
            Task.Run(() => PumpStderr(process, token));
            return true;
        }
    }

    private FrameFeed CreateFeed(string ffmpeg, AppSettings settings, EncoderKind encoder, WindowCapture window)
    {
        var plan = default(GpuPlan);
        DirectEncoder? direct = null;
        if (!_directDisabled && encoder == EncoderKind.Nvenc && settings.Codec is ("H.264" or "AV1") &&
            Environment.GetEnvironmentVariable("RIPCLIPSHIP_DIRECT_GPU") != "off")
        {
            try
            {
                int bits = checked(Bitrate.MbpsForHeight(settings, window.Height, window.Width) * 1_000_000);
                direct = window.TryDirect(ffmpeg, bits, settings.Codec == "AV1", out plan);
            }
            catch (Exception ex)
            {
                _directDisabled = true;
                window.Transfers.Mode = "single (direct startup failed)";
                Debug.WriteLine(ex);
            }
        }
        try
        {
            var health = new FrameHealth(settings.FrameRate, settings.BufferSeconds, window.Width,
                window.Height, encoder, settings.Codec == "AV1") { Transfers = window.Transfers, Pipeline = new() { Direct = direct != null, Readback = window.Readback } };
            return new FrameFeed(window, settings.FrameRate, direct, plan.QueueFrames) { Health = health };
        }
        catch
        {
            direct?.Dispose();
            throw;
        }
    }

    private void StartEncoder(string ffmpeg, AppSettings settings, EncoderKind encoder, string? microphone,
        GrabSourceSize source, WindowCapture window, FrameFeed frames)
    {
        string? discordPipe = null;
        if (settings.RecordDiscord && !settings.DiscordMuted)
        {
            var discord = LoopbackFeed.FindDiscord();
            if (discord != 0)
            {
                try
                {
                    _discordFeed = LoopbackFeed.Start(discord, exclude: false, settings.DiscordVolume);
                    discordPipe = _discordFeed.ClientPath;
                }
                catch (Exception ex)
                {
                    _discordFeed?.Dispose();
                    _discordFeed = null;
                    LastError = ex.Message;
                }
            }
        }

        _gameFeed = LoopbackFeed.Start(source.ProcessId, exclude: false, settings.GameVolume);
        var gamePipe = _gameFeed.ClientPath;

        string? micPipe = null;
        if (!string.IsNullOrWhiteSpace(microphone) && !settings.MicrophoneMuted)
        {
            _micFeed = LoopbackFeed.StartMicrophone(microphone, settings.MicrophoneVolume);
            micPipe = _micFeed.ClientPath;
        }

        var titles = new List<string> { "Game" };
        if (!string.IsNullOrEmpty(micPipe))
            titles.Add("Microphone");
        if (!string.IsNullOrEmpty(discordPipe))
            titles.Add("Discord");
        AudioTitles = titles;
        var av1 = settings.Codec == "AV1";
        var videoBits = (long)Bitrate.MbpsForHeight(settings, window.Height, window.Width) * 1_000_000;
        // Include every active input, transport headers and a keyframe burst.
        // Duration is the normal eviction criterion; bytes are a safety limit.
        var payload = Bitrate.BufferBytes(videoBits, settings.BufferSeconds + 1, titles.Count * Bitrate.RecordAudioBits);
        var bytes = payload + payload / (av1 ? 16 : 8);
        Ring = av1 ? new Mp4Ring(settings.BufferSeconds, bytes) : new TsRing(settings.BufferSeconds, bytes);
        var args = CaptureArguments.Record(settings, encoder, window.Width, window.Height, frames.ClientPath, micPipe, gamePipe, discordPipe,
            d3dUpload: Environment.GetEnvironmentVariable("RIPCLIPSHIP_D3D_UPLOAD") == "1", direct: frames.Direct);
        _process = FfmpegRun.Start(ffmpeg, args, redirectStdout: true);
    }

    internal bool WindowClosed => _window?.NeedsRestart == true;

    public bool SourceChanged(AppSettings settings)
    {
        lock (_gate)
        {
            if (_process is not { HasExited: false })
                return false;
            // Minimized windows can report temporary dimensions. Re-evaluate
            // the real client size on restore without discarding the replay.
            if (User32.IsIconic(_grab.Window))
                return false;
            if (_window?.NeedsRestart == true)
                return true;
            if (!TryGrab(settings, _grab.ProcessId, out var now))
                return false;
            return !SameGrab(_grab, now);
        }
    }

    public void Stop()
    {
        lock (_gate)
        {
            if (_frames is { Direct: true } && (_frames.DirectError != null || _process is { HasExited: true }))
            {
                _directDisabled = true;
                if (_frames.DirectError is { } reason) LastError = reason;
            }
            _readCancel?.Cancel();
            _readCancel?.Dispose();
            _readCancel = null;
            if (_process is { HasExited: false } process)
            {
                try
                {
                    process.Kill(entireProcessTree: true);
                }
                catch
                {
                    // Already gone.
                }
            }

            _process?.Dispose();
            _process = null;
            _grab = default;
            ReleaseFeeds();
            Ring = new TsRing(1, 0);
        }
    }

    private void ReleaseFeeds()
    {
        _gameFeed?.Dispose();
        _discordFeed?.Dispose();
        _micFeed?.Dispose();
        _frames?.Dispose();
        // A direct worker can still be accessing the immediate context during shutdown.
        if (_frames is { Direct: true } feed && _window is { } window)
            _ = feed.Completion.ContinueWith(_ => window.Dispose(), TaskScheduler.Default);
        else
            _window?.Dispose();
        _gameFeed = null;
        _discordFeed = null;
        _micFeed = null;
        _frames = null;
        _window = null;
    }

    public void Dispose() => Stop();

    private readonly record struct GrabSourceSize(IntPtr Window, uint ProcessId, int Width, int Height);

    private static bool SameGrab(GrabSourceSize a, GrabSourceSize b) =>
        a.Window == b.Window && Math.Abs(a.Width - b.Width) <= 8 && Math.Abs(a.Height - b.Height) <= 8;

    private static bool TryGrab(AppSettings settings, uint gameProcessId, out GrabSourceSize source)
    {
        source = default;
        if (!GameWindow.TryClient(settings.WatchedProcesses, gameProcessId, out var client))
            return false;
        source = new GrabSourceSize(client.Window, client.ProcessId, client.Width, client.Height);
        return true;
    }

    private void PumpStdout(Process process, IClipBuffer ring, FrameFeed feed, int fps, CancellationToken token)
    {
        try
        {
            double latest = 0;
            var stream = process.StandardOutput.BaseStream;
            var buffer = new byte[64 * 1024];
            while (!token.IsCancellationRequested)
            {
                var read = stream.Read(buffer, 0, buffer.Length);
                if (read <= 0)
                    break;
                ring.Append(buffer.AsSpan(0, read));
                var end = ring.LatestSeconds;
                if (end > latest)
                {
                    latest = end;
                    feed.Health?.Pipeline.Output.Add(Math.Max(0, feed.ElapsedSeconds - end) * 1000, 1000d / fps);
                }
            }
        }
        catch (Exception ex)
        {
            lock (_gate)
            {
                if (!token.IsCancellationRequested && ReferenceEquals(process, _process))
                {
                    LastError = ex.Message;
                    Stop();
                }
            }
        }
    }

    private void PumpStderr(Process process, CancellationToken token)
    {
        try
        {
            var reader = process.StandardError;
            string? last = null;
            while (reader.ReadLine() is { } line)
                if (!string.IsNullOrWhiteSpace(line))
                    last = line;
            lock (_gate)
            {
                if (!token.IsCancellationRequested && ReferenceEquals(process, _process) && last != null)
                    LastError = FfmpegRun.Tail(last);
            }
        }
        catch
        {
            // The process was stopped.
        }
    }
}
