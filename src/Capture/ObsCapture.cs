using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text.Json;
using RipClipShip.Native;

namespace RipClipShip.Capture;

internal sealed class ObsCapture : IDisposable
{
    private readonly object _gate = new();
    private Process? _process;
    private ObsSocket? _socket;
    private CancellationTokenSource? _start;
    private CancellationTokenSource? _hide;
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
                Process? process;
                lock (_gate)
                    process = _process;
                if (process != null)
                    HideObsWindows(process);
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
            StartHiding(process);
            HideObsWindows(process);
            socket = Connect(port, password, process, cancel);
            HideObsWindows(process);
            WaitReady(socket, cancel);
            HideObsWindows(process);
            var notice = WaitForPicture(socket, hookReady, staleHook, cancel);
            socket.RequestAsync("StartReplayBuffer", cancel).GetAwaiter().GetResult();
            HideObsWindows(process);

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
            if (process != null)
                StopHiding();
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
            WindowStyle = ProcessWindowStyle.Hidden,
        };
        foreach (var arg in new[]
        {
            "--portable", "--multi", "--disable-updater", "--disable-missing-files-check",
            "--disable-shutdown-check",
            "--profile", ObsConfig.Profile, "--collection", ObsConfig.Profile,
            "--scene", ObsConfig.Scene,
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
        StopHiding();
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
        // A game that already loaded the older shared hook cannot switch to the
        // portable hook until it restarts. Record the window immediately.
        if (staleHook || !hookReady)
        {
            UseWindowCapture(socket, cancel);
            if (!WaitForSource(socket, "Window Capture", cancel))
                throw new InvalidOperationException("Game Capture could not see the game window.");
            return "Path of Exile is still using an older OBS capture file. Recording the game window. Restart the game to use Game Capture.";
        }

        if (WaitForSource(socket, "Game Capture", cancel))
            return null;

        UseWindowCapture(socket, cancel);
        if (!WaitForSource(socket, "Window Capture", cancel))
            throw new InvalidOperationException("Game Capture could not see the game.");
        return "Game Capture could not see the game. Recording the game window.";
    }

    private static bool WaitForSource(ObsSocket socket, string sourceName, CancellationToken cancel)
    {
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(6);
        while (DateTime.UtcNow < deadline)
        {
            cancel.ThrowIfCancellationRequested();
            if (SourceHasPicture(socket, sourceName, cancel))
                return true;
            Thread.Sleep(200);
        }

        return false;
    }

    private static bool SourceHasPicture(ObsSocket socket, string sourceName, CancellationToken cancel)
    {
        var list = socket.RequestAsync("GetSceneItemList", cancel, new { sceneName = ObsConfig.Scene }).GetAwaiter().GetResult();
        if (list.ValueKind != JsonValueKind.Object || !list.TryGetProperty("sceneItems", out var items))
            return false;
        foreach (var item in items.EnumerateArray())
        {
            var name = item.TryGetProperty("sourceName", out var source) ? source.GetString() : null;
            if (name != sourceName || !item.TryGetProperty("sceneItemTransform", out var transform))
                continue;
            var width = transform.TryGetProperty("sourceWidth", out var w) ? w.GetDouble() : 0;
            var height = transform.TryGetProperty("sourceHeight", out var h) ? h.GetDouble() : 0;
            return width >= 64 && height >= 64;
        }

        return false;
    }

    private void StartHiding(Process process)
    {
        StopHiding();
        var cancel = new CancellationTokenSource();
        _hide = cancel;
        var pid = (uint)process.Id;
        var thread = new Thread(() => HideLoop(process, pid, cancel.Token))
        {
            IsBackground = true,
            Name = "Hide OBS",
        };
        thread.Start();
    }

    private void StopHiding()
    {
        var cancel = _hide;
        _hide = null;
        if (cancel == null)
            return;
        cancel.Cancel();
        cancel.Dispose();
    }

    private void HideLoop(Process process, uint pid, CancellationToken cancel)
    {
        // Prepare top-level windows before Qt shows them. A SHOW event alone
        // arrives too late to prevent a flash or activation over the game.
        User32.WinEventProc callback = (_, evt, hwnd, idObject, _, _, _) =>
        {
            if (hwnd == IntPtr.Zero || idObject != User32.ObjIdWindow)
                return;
            User32.GetWindowThreadProcessId(hwnd, out var owner);
            if (owner != pid || User32.GetAncestor(hwnd, 2) != hwnd)
                return;
            if (evt == User32.EventObjectCreate)
            {
                const int extendedStyle = -20;
                const int noActivate = 0x08000000;
                var style = User32.GetWindowLongW(hwnd, extendedStyle);
                if (style != 0)
                    User32.SetWindowLongW(hwnd, extendedStyle, style | noActivate);
                int cloak = 1;
                User32.DwmSetWindowAttribute(hwnd, 13 /* DWMWA_CLOAK */, ref cloak, sizeof(int));
            }
            else if (evt == User32.EventObjectShow)
                User32.ShowWindow(hwnd, User32.HideWindow);
        };
        // Sessions can overlap during a settings restart. Keep both the hook
        // and its delegate local to the thread that owns them.
        var hook = User32.SetWinEventHook(User32.EventObjectCreate, User32.EventObjectShow, IntPtr.Zero,
            callback, pid, 0, User32.WinEventOutOfContext);
        try
        {
            while (!cancel.IsCancellationRequested)
            {
                while (User32.PeekMessage(out var message, IntPtr.Zero, 0, 0, User32.PmRemove))
                {
                    User32.TranslateMessage(ref message);
                    User32.DispatchMessage(ref message);
                }

                try
                {
                    if (process.HasExited)
                        break;
                }
                catch (InvalidOperationException)
                {
                    break;
                }

                HideObsWindows(process);
                Thread.Sleep(20);
            }
        }
        finally
        {
            if (hook != IntPtr.Zero)
                User32.UnhookWinEvent(hook);
            GC.KeepAlive(callback);
        }
    }

    private static void HideObsWindows(Process process)
    {
        try
        {
            if (process.HasExited)
                return;
            var pid = (uint)process.Id;
            User32.EnumWindows((hwnd, _) =>
            {
                User32.GetWindowThreadProcessId(hwnd, out var windowPid);
                if (windowPid == pid)
                    User32.ShowWindow(hwnd, User32.HideWindow);
                return true;
            }, IntPtr.Zero);
        }
        catch (InvalidOperationException)
        {
            // The process exited while its windows were being hidden.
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
