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
    private WindowCapture? _window;
    private FrameFeed? _frames;
    private readonly StringBuilder _stderr = new();
    private GrabSourceSize _grab;

    public IClipBuffer Ring { get; private set; } = new TsRing(300, Bitrate.BufferBytes(12_000_000, 300));
    public string? LastError { get; private set; }
    public IReadOnlyList<string> AudioTitles { get; private set; } = ["Game"];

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
                return _process is { HasExited: false };
        }
    }

    public bool Start(string ffmpeg, AppSettings settings, EncoderKind encoder, string? microphone, uint gameProcessId = 0)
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

            if (!TryGrab(settings, gameProcessId, out var source))
            {
                LastError = "The game window is not open.";
                return false;
            }

            WindowCapture window;
            try
            {
                window = WindowCapture.Start(source.Window, settings.MaxHeight, settings.FrameRate);
            }
            catch (Exception ex)
            {
                LastError = ex.Message;
                return false;
            }

            var bytes = Bitrate.BufferBytes((long)Bitrate.MbpsForHeight(settings, window.Height) * 1_000_000, settings.BufferSeconds);
            Ring = settings.Codec == "AV1"
                ? new Mp4Ring(settings.BufferSeconds, bytes)
                : new TsRing(settings.BufferSeconds, bytes);
            _window = window;
            _frames = new FrameFeed(window, settings.FrameRate);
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
            var args = CaptureArguments.Record(settings, encoder, window.Width, window.Height, _frames.ClientPath, micPipe, gamePipe, discordPipe);
            try
            {
                _stderr.Clear();
                _process = FfmpegRun.Start(ffmpeg, args, redirectStdout: true);
                try
                {
                    _process.PriorityClass = ProcessPriorityClass.Normal;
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
                ReleaseFeeds();
                return false;
            }

            _readCancel = new CancellationTokenSource();
            var process = _process;
            var token = _readCancel.Token;
            LastError = null;
            _grab = source;
            Task.Run(() => PumpStdout(process, token));
            Task.Run(() => PumpStderr(process, token));
            return true;
        }
    }

    public bool SourceChanged(AppSettings settings)
    {
        lock (_gate)
        {
            if (_process is not { HasExited: false })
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
            ReleaseFeeds();
        }
    }

    private void ReleaseFeeds()
    {
        _gameFeed?.Dispose();
        _discordFeed?.Dispose();
        _micFeed?.Dispose();
        _frames?.Dispose();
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
