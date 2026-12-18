using System.Text;

namespace RipClipShip.Capture;

public sealed class CaptureSession : IDisposable
{
    private readonly object _gate = new();
    private Process? _process;
    private CancellationTokenSource? _readCancel;
    private LoopbackFeed? _gameFeed;
    private LoopbackFeed? _discordFeed;
    private LoopbackFeed? _micFeed;
    private readonly StringBuilder _stderr = new();

    public TsRing Ring { get; private set; } = new(300, Bitrate.BufferBytes(12_000_000, 300));
    public string? LastError { get; private set; }

    public bool IsRunning
    {
        get
        {
            lock (_gate)
                return _process is { HasExited: false };
        }
    }

    public bool Start(string ffmpeg, AppSettings settings, EncoderKind encoder, string? microphone)
    {
        lock (_gate)
        {
            if (_process is { HasExited: false })
                return true;
            if (encoder == EncoderKind.None)
            {
                LastError = "No hardware encoder found.";
                return false;
            }

            var source = GrabSource(settings);
            if (!FrameSize.TryFit(source.Width, source.Height, settings.MaxHeight, out var width, out var height))
            {
                LastError = "Could not size the capture.";
                return false;
            }

            Ring = new TsRing(settings.BufferSeconds, Bitrate.BufferBytes(settings.RecordBitsPerSecond, settings.BufferSeconds));
            string? gamePipe = null;
            string? discordPipe = null;
            if (settings.RecordDiscord)
            {
                var discord = LoopbackFeed.FindDiscord();
                if (discord != 0)
                {
                    try
                    {
                        _gameFeed = LoopbackFeed.Start(discord, exclude: true, settings.GameVolume);
                        _discordFeed = LoopbackFeed.Start(discord, exclude: false, settings.DiscordVolume);
                        gamePipe = _gameFeed.ClientPath;
                        discordPipe = _discordFeed.ClientPath;
                    }
                    catch (Exception ex)
                    {
                        _gameFeed?.Dispose();
                        _discordFeed?.Dispose();
                        _gameFeed = null;
                        _discordFeed = null;
                        LastError = ex.Message;
                    }
                }
            }

            if (gamePipe == null)
            {
                _gameFeed = LoopbackFeed.StartSpeakers(settings.GameVolume);
                gamePipe = _gameFeed.ClientPath;
            }

            string? micPipe = null;
            if (!string.IsNullOrWhiteSpace(microphone))
            {
                _micFeed = LoopbackFeed.StartMicrophone(microphone, settings.MicrophoneVolume);
                micPipe = _micFeed.ClientPath;
            }

            var gpuScale = CaptureArguments.GpuScaleWorks(ffmpeg, encoder, source.Monitor, width, height);
            var args = CaptureArguments.Record(settings, encoder, width, height, micPipe, gamePipe, discordPipe, gpuScale, source.Monitor, source.Crop);
            try
            {
                _stderr.Clear();
                _process = FfmpegRun.Start(ffmpeg, args, redirectStdout: true);
                try
                {
                    _process.PriorityClass = ProcessPriorityClass.BelowNormal;
                }
                catch
                {
                    // The process can exit before the priority sticks.
                }
            }
            catch (Exception ex)
            {
                LastError = ex.Message;
                _process = null;
                _gameFeed?.Dispose();
                _discordFeed?.Dispose();
                _micFeed?.Dispose();
                _gameFeed = null;
                _discordFeed = null;
                _micFeed = null;
                return false;
            }

            _readCancel = new CancellationTokenSource();
            var process = _process;
            var token = _readCancel.Token;
            LastError = null;
            Task.Run(() => PumpStdout(process, token));
            Task.Run(() => PumpStderr(process, token));
            return true;
        }
    }

    public void Stop()
    {
        lock (_gate)
        {
            _readCancel?.Cancel();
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

            _process = null;
            _gameFeed?.Dispose();
            _discordFeed?.Dispose();
            _micFeed?.Dispose();
            _gameFeed = null;
            _discordFeed = null;
            _micFeed = null;
        }
    }

    public void Dispose() => Stop();

    private readonly record struct GrabSourceSize(int Monitor, int Width, int Height, GrabRect? Crop);

    private static GrabSourceSize GrabSource(AppSettings settings)
    {
        var screens = System.Windows.Forms.Screen.AllScreens;
        var monitor = settings.MonitorIndex >= 0 && settings.MonitorIndex < screens.Length ? settings.MonitorIndex : 0;
        var screen = FrameSize.Screen(screens.Length == 0 ? settings.MonitorIndex : monitor);
        if (screens.Length == 0 || !GameWindow.TryClient(settings.WatchedProcesses, out var x, out var y, out var w, out var h))
            return new GrabSourceSize(monitor, screen.Width, screen.Height, null);

        var spans = new MonitorSpan[screens.Length];
        for (var i = 0; i < screens.Length; i++)
        {
            var bounds = screens[i].Bounds;
            spans[i] = new MonitorSpan(bounds.X, bounds.Y, bounds.Width, bounds.Height);
        }

        monitor = WindowGrab.MonitorFor(x, y, w, h, spans, monitor);
        var mon = spans[monitor];
        if (!WindowGrab.TryCrop(x, y, w, h, mon.X, mon.Y, mon.Width, mon.Height, out var crop))
            return new GrabSourceSize(monitor, mon.Width, mon.Height, null);
        return new GrabSourceSize(monitor, crop.Width, crop.Height, crop);
    }

    private void PumpStdout(Process process, CancellationToken token)
    {
        try
        {
            var stream = process.StandardOutput.BaseStream;
            var buffer = new byte[64 * 1024];
            while (!token.IsCancellationRequested)
            {
                var read = stream.Read(buffer, 0, buffer.Length);
                if (read <= 0)
                    break;
                Ring.Append(buffer.AsSpan(0, read));
            }
        }
        catch
        {
            // The process was stopped.
        }
    }

    private void PumpStderr(Process process, CancellationToken token)
    {
        try
        {
            var reader = process.StandardError;
            var text = reader.ReadToEnd();
            lock (_gate)
            {
                if (text.Length > 0)
                    _stderr.Append(text);
                if (_stderr.Length > 0)
                    LastError = FfmpegRun.Tail(_stderr.ToString());
            }
        }
        catch
        {
            // The process was stopped.
        }

        _ = token;
    }
}
