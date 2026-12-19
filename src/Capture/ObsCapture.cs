using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text.Json;

namespace RipClipShip.Capture;

internal sealed class ObsCapture : IDisposable
{
    private readonly object _gate = new();
    private Process? _process;
    private ObsSocket? _socket;
    private CancellationTokenSource? _start;
    private ObsTarget _target;
    private DateTime _startedUtc;
    private bool _starting;

    public string? LastError { get; private set; }
    public string? Notice { get; private set; }
    public IReadOnlyList<string> AudioTitles { get; private set; } = ["Game"];

    public bool IsRunning
    {
        get
        {
            lock (_gate)
                return _process is { HasExited: false } && _socket != null && _startedUtc != default;
        }
    }

    public uint GameProcessId
    {
        get
        {
            lock (_gate)
                return _target.ProcessId;
        }
    }

    public double RecordedSeconds
    {
        get
        {
            lock (_gate)
                return _startedUtc == default ? 0 : Math.Max(0, (DateTime.UtcNow - _startedUtc).TotalSeconds);
        }
    }

    public bool Start(AppSettings settings, EncoderKind encoder, string? microphone, uint gameProcessId = 0)
    {
        lock (_gate)
        {
            if (IsRunningUnlocked())
                return true;
            if (_starting)
                return false;
            if (!ObsPortable.IsInstalled)
            {
                LastError = "Install portable OBS before using Game Capture.";
                return false;
            }
            if (encoder == EncoderKind.None)
            {
                LastError = "No hardware encoder found.";
                return false;
            }
            if (!ObsWindow.TryTarget(settings, gameProcessId, out var target))
            {
                LastError = "The game window is not open.";
                return false;
            }

            _starting = true;
            LastError = null;
            _start = new CancellationTokenSource();
            var cancel = _start.Token;
            var mic = microphone;
            Task.Run(() => StartCore(settings, encoder, mic, target, cancel));
            return false;
        }
    }

    public bool SourceChanged(AppSettings settings)
    {
        lock (_gate)
        {
            if (!IsRunningUnlocked())
                return false;
            if (!ObsWindow.TryTarget(settings, _target.ProcessId, out var now))
                return false;
            return !now.Exe.Equals(_target.Exe, StringComparison.OrdinalIgnoreCase) || now.ProcessId != _target.ProcessId;
        }
    }

    public async Task<string> SaveReplayAsync(CancellationToken cancel)
    {
        ObsSocket socket;
        lock (_gate)
        {
            if (_socket == null || !IsRunningUnlocked())
                throw new InvalidOperationException("Game Capture is not recording.");
            socket = _socket;
        }

        string previous = "";
        try
        {
            var last = await socket.RequestAsync("GetLastReplayBufferReplay", cancel).ConfigureAwait(false);
            previous = last.ValueKind == JsonValueKind.Object && last.TryGetProperty("savedReplayPath", out var path)
                ? path.GetString() ?? ""
                : "";
        }
        catch (InvalidOperationException)
        {
            previous = "";
        }

        await socket.RequestAsync("SaveReplayBuffer", cancel).ConfigureAwait(false);
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(15);
        while (DateTime.UtcNow < deadline)
        {
            cancel.ThrowIfCancellationRequested();
            var last = await socket.RequestAsync("GetLastReplayBufferReplay", cancel).ConfigureAwait(false);
            var saved = last.ValueKind == JsonValueKind.Object && last.TryGetProperty("savedReplayPath", out var path)
                ? path.GetString() ?? ""
                : "";
            if (!string.IsNullOrWhiteSpace(saved) && !saved.Equals(previous, StringComparison.OrdinalIgnoreCase) && File.Exists(saved))
            {
                await WaitStableAsync(saved, cancel).ConfigureAwait(false);
                return saved;
            }
            await Task.Delay(150, cancel).ConfigureAwait(false);
        }

        throw new IOException("OBS did not finish saving the replay.");
    }

    public void Stop()
    {
        lock (_gate)
            StopUnlocked();
    }

    public void Dispose() => Stop();

    private void StartCore(AppSettings settings, EncoderKind encoder, string? microphone, ObsTarget target, CancellationToken cancel)
    {
        Process? process = null;
        ObsSocket? socket = null;
        try
        {
            var micId = settings.Microphone && !settings.MicrophoneMuted ? LoopbackFeed.MicrophoneId(microphone) : null;
            var discord = settings.RecordDiscord && !settings.DiscordMuted ? ObsWindow.DiscordWindow() : null;
            ObsConfig.Write(ObsPortable.Root, settings, encoder, target, micId, discord);
            var hookReady = ObsHook.Ensure(ObsPortable.Root);
            var staleHook = ObsHook.LoadedFrom(Path.Combine(ObsHook.SharedDirectory, "graphics-hook64.dll"), target.ProcessId)
                && !hookReady;
            var port = FreePort();
            var password = Convert.ToHexString(RandomNumberGenerator.GetBytes(16));
            process = Launch(port, password);
            socket = Connect(port, password, process, cancel);
            var status = WaitReady(socket, cancel);
            if (status.ValueKind != JsonValueKind.Object || !status.TryGetProperty("outputActive", out var active) || !active.GetBoolean())
                socket.RequestAsync("StartReplayBuffer", cancel).GetAwaiter().GetResult();
            var notice = WaitForPicture(socket, hookReady, staleHook, cancel);

            var titles = new List<string> { "Game" };
            if (micId != null)
                titles.Add("Microphone");
            if (discord != null)
                titles.Add("Discord");

            lock (_gate)
            {
                if (cancel.IsCancellationRequested)
                    throw new OperationCanceledException(cancel);
                _process = process;
                _socket = socket;
                _target = target;
                _startedUtc = DateTime.UtcNow;
                AudioTitles = titles;
                LastError = null;
                Notice = notice;
                _starting = false;
                process = null;
                socket = null;
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            lock (_gate)
            {
                LastError = ex.Message;
                _starting = false;
            }
        }
        catch (OperationCanceledException)
        {
            lock (_gate)
                _starting = false;
        }
        finally
        {
            socket?.Dispose();
            Kill(process);
        }
    }

    private static Process Launch(int port, string password)
    {
        var exe = ObsPortable.Executable;
        var start = new ProcessStartInfo(exe)
        {
            UseShellExecute = false,
            WorkingDirectory = Path.GetDirectoryName(exe)!,
            CreateNoWindow = true,
        };
        foreach (var arg in new[]
        {
            "--portable", "--multi", "--disable-updater", "--disable-missing-files-check",
            "--minimize-to-tray", "--disable-shutdown-check",
            "--profile", ObsConfig.Profile, "--collection", ObsConfig.Profile,
            "--scene", ObsConfig.Scene, "--startreplaybuffer",
            "--websocket_port", port.ToString(), "--websocket_password", password, "--websocket_ipv4_only",
        })
            start.ArgumentList.Add(arg);
        return Process.Start(start) ?? throw new InvalidOperationException("OBS did not start.");
    }

    private static JsonElement WaitReady(ObsSocket socket, CancellationToken cancel)
    {
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(20);
        Exception? last = null;
        while (DateTime.UtcNow < deadline)
        {
            cancel.ThrowIfCancellationRequested();
            try
            {
                return socket.RequestAsync("GetReplayBufferStatus", cancel).GetAwaiter().GetResult();
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                last = ex;
                Thread.Sleep(250);
            }
        }

        throw new InvalidOperationException(last?.Message ?? "OBS did not finish starting Game Capture.");
    }

    private static ObsSocket Connect(int port, string password, Process process, CancellationToken cancel)
    {
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(20);
        Exception? last = null;
        while (DateTime.UtcNow < deadline)
        {
            cancel.ThrowIfCancellationRequested();
            if (process.HasExited)
                throw new InvalidOperationException("OBS closed before Game Capture started.");
            var socket = new ObsSocket();
            try
            {
                socket.ConnectAsync(port, password, cancel).GetAwaiter().GetResult();
                return socket;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                last = ex;
                socket.Dispose();
                Thread.Sleep(250);
            }
        }

        throw new InvalidOperationException(last?.Message ?? "OBS did not open its local control channel.");
    }

    private static async Task WaitStableAsync(string path, CancellationToken cancel)
    {
        long last = -1;
        var stable = 0;
        while (stable < 3)
        {
            cancel.ThrowIfCancellationRequested();
            var size = new FileInfo(path).Length;
            if (size > 0 && size == last)
                stable++;
            else
                stable = 0;
            last = size;
            await Task.Delay(150, cancel).ConfigureAwait(false);
        }
    }

    private static int FreePort()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }

    private bool IsRunningUnlocked() => _process is { HasExited: false } && _socket != null && _startedUtc != default;

    private void StopUnlocked()
    {
        _start?.Cancel();
        _start?.Dispose();
        _start = null;
        _starting = false;
        _socket?.Dispose();
        _socket = null;
        Kill(_process);
        _process = null;
        _target = default;
        _startedUtc = default;
        AudioTitles = ["Game"];
        Notice = null;
        ObsHook.RestoreIfIdle();
    }

    private static string? WaitForPicture(ObsSocket socket, bool hookReady, bool staleHook, CancellationToken cancel)
    {
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(6);
        while (DateTime.UtcNow < deadline)
        {
            cancel.ThrowIfCancellationRequested();
            if (GameCaptureReady())
                return null;
            Thread.Sleep(200);
        }

        UseWindowCapture(socket, cancel);
        if (staleHook || !hookReady)
            return "Game Capture could not see the game because Path of Exile is still using an older OBS capture file. Recording the game window. Restart the game to use Game Capture.";
        return "Game Capture could not see the game. Recording the game window.";
    }

    private static bool GameCaptureReady()
    {
        var logs = Path.Combine(ObsConfig.ConfigRoot(ObsPortable.Root), "logs");
        if (!Directory.Exists(logs))
            return false;
        var latest = new DirectoryInfo(logs).GetFiles("*.txt").OrderByDescending(file => file.LastWriteTimeUtc).FirstOrDefault();
        if (latest == null)
            return false;
        try
        {
            var text = File.ReadAllText(latest.FullName);
            return text.Contains("shared texture capture successful", StringComparison.Ordinal)
                || text.Contains("memory capture successful", StringComparison.Ordinal);
        }
        catch (IOException)
        {
            return false;
        }
    }

    private static void UseWindowCapture(ObsSocket socket, CancellationToken cancel)
    {
        var list = socket.RequestAsync("GetSceneItemList", cancel, new { sceneName = ObsConfig.Scene }).GetAwaiter().GetResult();
        if (list.ValueKind != JsonValueKind.Object || !list.TryGetProperty("sceneItems", out var items))
            return;
        foreach (var item in items.EnumerateArray())
        {
            var name = item.TryGetProperty("sourceName", out var source) ? source.GetString() : null;
            if (name is not ("Game Capture" or "Window Capture") || !item.TryGetProperty("sceneItemId", out var id))
                continue;
            socket.RequestAsync("SetSceneItemEnabled", cancel, new
            {
                sceneName = ObsConfig.Scene,
                sceneItemId = id.GetInt32(),
                sceneItemEnabled = name == "Window Capture",
            }).GetAwaiter().GetResult();
        }
    }

    private static void Kill(Process? process)
    {
        if (process == null)
            return;
        try
        {
            if (!process.HasExited)
                process.Kill(entireProcessTree: true);
        }
        catch
        {
            // Already gone.
        }
        process.Dispose();
    }
}
