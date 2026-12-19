using System.Windows;
using System.Windows.Threading;
using RipClipShip.Hotkey;
using RipClipShip.Ui;
using Forms = System.Windows.Forms;

namespace RipClipShip;

public sealed class AppHost : IDisposable
{
    private Mutex? _mutex;
    private Forms.NotifyIcon? _tray;
    private AppSettings _settings = new();
    private CaptureSession? _capture;
    private GameWatch? _games;
    private ClientLogWatch? _logs;
    private GlobalHotkey? _hotkey;
    private EditorWindow? _editor;
    private EditorWindow? _pending;
    private DispatcherTimer? _tipTimer;
    private DispatcherTimer? _updateTimer;
    private int _checking;
    private bool _updateOpen;
    private bool _paused;
    private bool _focused;
    private int _deathBusy;
    private int _deathHold;
    private int _saving;
    private bool _exitAfterSave;
    private static System.Drawing.Bitmap? _iconBitmap;
    private static System.Drawing.Icon? _icon;
    private string? _ffmpeg;
    private EncoderKind _encoder = EncoderKind.None;
    private bool _av1;
    private string? _microphone;
    private bool _toldStartError;
    private DateTime _startFailedAt;
    private EventWaitHandle? _show;
    private Thread? _showListener;
    private Window? _open;
    private volatile bool _closing;
    private volatile bool _ready;
    private DateTime _closedAt;

    public bool Start()
    {
        try
        {
            _mutex = new Mutex(true, @"Local\RipClipShip", out var created);
            if (!created)
            {
                SignalRunningInstance();
                return false;
            }
        }
        catch (AbandonedMutexException)
        {
            // The previous process crashed and left the mutex. This process owns it now.
        }

        _show = new EventWaitHandle(false, EventResetMode.AutoReset, @"Local\RipClipShip.Show");
        _showListener = new Thread(ListenForShow) { IsBackground = true, Name = "RipClipShip.Show" };
        _showListener.Start();

        var configured = SettingsStore.Exists();
        _settings = SettingsStore.Load();
        _ffmpeg = FfmpegLocator.Find();
        if (_ffmpeg == null)
        {
            new FfmpegFetchWindow().ShowDialog();
            _ffmpeg = FfmpegLocator.Find();
        }

        if (_ffmpeg != null)
        {
            try
            {
                _encoder = FfmpegRun.DetectEncoder(_ffmpeg);
                _av1 = FfmpegRun.SupportsAv1(_ffmpeg, _encoder);
            }
            catch (Exception ex)
            {
                Log(ex.Message);
                _encoder = EncoderKind.None;
                _av1 = false;
            }
        }

        if (!configured)
        {
            InstalledGames.Seed(_settings);
            var first = new SetupWindow(_settings, EncoderLine(), MicDevices(), suggestInstalled: true, av1Available: _av1);
            if (first.ShowDialog() != true)
                return false;
            _settings = first.Settings;
            SettingsStore.Save(_settings);
        }
        else if (InstalledGames.Adopt(_settings))
        {
            SettingsStore.Save(_settings);
        }

        _capture = new CaptureSession();
        _hotkey = new GlobalHotkey();
        _hotkey.Pressed += () => _ = SaveClip(null);
        ClipCue.Warmup();
        BuildTray();
        if (!_hotkey.Register(_settings.Hotkey))
            Balloon("Hotkey is already in use.");

        _games = new GameWatch(_settings.WatchedProcesses, TimeSpan.FromSeconds(5));
        _games.FocusChanged += focused =>
            System.Windows.Application.Current.Dispatcher.BeginInvoke(() => OnFocus(focused));
        _games.Left += () =>
            System.Windows.Application.Current.Dispatcher.BeginInvoke(RevealEditor);
        _games.Start();

        _logs = new ClientLogWatch(_settings.ClientLogs);
        _logs.Line += OnLogLine;
        _logs.Start();

        _tipTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _tipTimer.Tick += (_, _) => UpdateTip();
        _tipTimer.Start();
        _updateTimer = new DispatcherTimer { Interval = UpdateCheck.Interval };
        _updateTimer.Tick += (_, _) => _ = CheckForUpdate(manual: false);
        _updateTimer.Start();
        UpdateTip();
        _ = CheckForUpdate(manual: false);
        _ready = true;
        if (configured)
            OpenSettings();
        return true;
    }

    public void Dispose()
    {
        _closing = true;
        try
        {
            _show?.Set();
        }
        catch (ObjectDisposedException)
        {
        }

        _showListener?.Join(500);
        _tipTimer?.Stop();
        _updateTimer?.Stop();
        _logs?.Dispose();
        _games?.Dispose();
        _hotkey?.Dispose();
        _capture?.Dispose();
        if (_tray != null)
        {
            _tray.Visible = false;
            _tray.Dispose();
        }

        _mutex?.Dispose();
        _show?.Dispose();
    }

    private static void SignalRunningInstance()
    {
        try
        {
            using var gate = EventWaitHandle.OpenExisting(@"Local\RipClipShip.Show");
            gate.Set();
        }
        catch (WaitHandleCannotBeOpenedException)
        {
        }
    }

    private void ListenForShow()
    {
        var gate = _show;
        if (gate == null)
            return;
        try
        {
            while (gate.WaitOne())
            {
                if (_closing)
                    break;
                if (!_ready)
                    continue;
                System.Windows.Application.Current?.Dispatcher.BeginInvoke(OpenSettings);
            }
        }
        catch (ObjectDisposedException)
        {
        }
    }

    private void BuildTray()
    {
        var menu = new Forms.ContextMenuStrip();
        var pause = new Forms.ToolStripMenuItem("Pause") { CheckOnClick = true };
        pause.CheckedChanged += (_, _) =>
        {
            _paused = pause.Checked;
            if (_paused)
            {
                _capture?.Stop();
                _startFailedAt = DateTime.MinValue;
            }
            else if (_focused)
                TryStart();
            UpdateTip();
        };
        menu.Items.Add(pause);
        menu.Items.Add("Clips", null, (_, _) => OpenClips());
        menu.Items.Add("Setup", null, (_, _) => OpenSetup());
        menu.Items.Add("Settings", null, (_, _) => OpenSettings());
        menu.Items.Add("Check for updates", null, (_, _) => _ = CheckForUpdate(manual: true));
        menu.Items.Add("About", null, (_, _) => new AboutWindow(EncoderLine()).Show());
        menu.Items.Add("Open save folder", null, (_, _) => OpenFolder(_settings.SaveFolder));
        menu.Items.Add("Open log", null, (_, _) => OpenFolder(SettingsStore.DirectoryPath));
        menu.Items.Add("Exit", null, (_, _) =>
        {
            if (Volatile.Read(ref _saving) == 0)
                System.Windows.Application.Current.Shutdown();
            else
            {
                _exitAfterSave = true;
                Balloon("Finishing the clip before exiting.");
            }
        });

        _tray = new Forms.NotifyIcon
        {
            Icon = TrayIcon(),
            Text = StackInfo.Product,
            Visible = true,
            ContextMenuStrip = menu,
        };
        _tray.MouseClick += (_, e) =>
        {
            if (e.Button == Forms.MouseButtons.Left)
                OpenSettings();
        };
    }

    private void OpenSetup()
    {
        var window = new SetupWindow(_settings, EncoderLine(), MicDevices(), suggestInstalled: false, av1Available: _av1);
        if (ShowModal(window))
            Apply(window.Settings);
    }

    private void OpenSettings()
    {
        if (_open != null)
        {
            ActivateOpen();
            return;
        }

        if ((DateTime.UtcNow - _closedAt).TotalMilliseconds < 400)
            return;

        var window = new SettingsWindow(_settings, EncoderLine(), MicDevices(), () => _ = CheckForUpdate(manual: true), av1Available: _av1);
        if (ShowModal(window))
            Apply(window.Settings);
    }

    private bool ShowModal(Window window)
    {
        if (_open != null)
        {
            ActivateOpen();
            return false;
        }

        _open = window;
        try
        {
            return window.ShowDialog() == true;
        }
        finally
        {
            _open = null;
            _closedAt = DateTime.UtcNow;
        }
    }

    private void ActivateOpen()
    {
        if (_open == null)
            return;
        if (_open.WindowState == WindowState.Minimized)
            _open.WindowState = WindowState.Normal;
        _open.Activate();
    }

    private void Apply(AppSettings next)
    {
        if (_hotkey != null && !_hotkey.Register(next.Hotkey))
        {
            if (_hotkey.IsRegistered)
            {
                next.Hotkey = _settings.Hotkey;
                Balloon("Hotkey already in use. Kept " + next.Hotkey + ".");
            }
            else
                Balloon("Hotkey already in use. Choose another shortcut in Settings.");
        }
        var restart = !_settings.SameRecordingAs(next);
        var pid = _capture?.GameProcessId ?? 0;
        _settings = next;
        SettingsStore.Save(_settings);
        _games?.UpdateProcesses(_settings.WatchedProcesses);
        _logs?.Update(_settings.ClientLogs);
        if (restart)
        {
            _microphone = null;
            _capture?.Stop();
            _startFailedAt = DateTime.MinValue;
            _toldStartError = false;
            if (!_paused && GameWindow.IsWatched(pid, next.WatchedProcesses))
                TryStart(pid);
        }
        UpdateTip();
    }

    private async Task CheckForUpdate(bool manual)
    {
        if (_updateOpen)
            return;
        if (!manual && !UpdateCheck.Due(_settings.LastUpdateCheckUtc, DateTime.UtcNow))
            return;
        if (Interlocked.CompareExchange(ref _checking, 1, 0) != 0)
            return;
        try
        {
            ReleaseInfo? info;
            try
            {
                info = await UpdateClient.Latest(CancellationToken.None);
            }
            catch (Exception ex)
            {
                Log(ex.Message);
                if (manual)
                    Balloon(ex.Message);
                return;
            }

            _settings.LastUpdateCheckUtc = DateTime.UtcNow.ToString("o");
            SettingsStore.Save(_settings);
            if (info == null)
            {
                if (manual)
                    Balloon("No release on GitHub yet.");
                return;
            }

            if (!UpdateCheck.ShouldPrompt(StackInfo.Version, info.Version, _settings.IgnoredUpdate, manual))
            {
                if (manual)
                    Balloon("This is the latest version.");
                return;
            }

            if (!UpdateCheck.IsReleaseAsset(info.AssetUrl))
            {
                if (manual)
                    Balloon(info.Version + " is published, and the Windows zip is not attached yet.");
                return;
            }

            var install = false;
            void Prompt()
            {
                _updateOpen = true;
                var window = new UpdateWindow(info);
                install = window.ShowDialog() == true && window.InstallRequested;
                _updateOpen = false;
            }

            var app = System.Windows.Application.Current;
            if (app.Dispatcher.CheckAccess())
                Prompt();
            else
                app.Dispatcher.Invoke(Prompt);
            if (!install)
            {
                _settings.IgnoredUpdate = info.Version;
                SettingsStore.Save(_settings);
                return;
            }

            app.Shutdown();
        }
        finally
        {
            Interlocked.Exchange(ref _checking, 0);
        }
    }

    private void OpenClips()
    {
        var window = _editor ?? _pending;
        if (window != null)
        {
            ShowEditor(window);
            window.ShowPicker();
            return;
        }

        window = CreateEditor();
        try
        {
            foreach (var file in SavedClips(_settings.SaveFolder))
                window.AddClip(file, 1);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            Balloon("Cannot open the clips folder. " + ex.Message);
        }

        window.ShowLibrary();
        ShowEditor(window);
    }

    private static IEnumerable<string> SavedClips(string folder)
    {
        if (string.IsNullOrWhiteSpace(folder) || !Directory.Exists(folder))
            yield break;
        foreach (var file in Directory.EnumerateFiles(folder, "*.mp4")
                     .Where(path => !Path.GetFileName(path).StartsWith(".rip-", StringComparison.OrdinalIgnoreCase) &&
                                    !Path.GetFileNameWithoutExtension(path).EndsWith("-discord", StringComparison.OrdinalIgnoreCase))
                     .OrderByDescending(File.GetLastWriteTimeUtc))
            yield return file;
    }

    private EditorWindow CreateEditor()
    {
        var ffmpeg = _ffmpeg ?? "";
        var window = new EditorWindow(
            ffmpeg,
            ffmpeg.Length == 0 ? null : FfmpegLocator.ProbeBeside(ffmpeg),
            _encoder,
            _settings.DiscordMegabytes,
            _settings.SaveFolder);
        window.Closed += (_, _) =>
        {
            if (_editor == window)
                _editor = null;
            if (_pending == window)
                _pending = null;
        };
        return window;
    }

    private void RevealEditor()
    {
        if (_pending == null)
            return;
        ShowEditor(_pending);
    }

    private void ShowEditor(EditorWindow window)
    {
        _pending = null;
        _editor = window;
        var reveal = !window.IsVisible;
        window.Topmost = true;
        window.Show();
        window.Activate();
        window.Topmost = false;
        if (reveal)
            window.ShowPicker();
    }

    private void OnFocus(bool focused)
    {
        _focused = focused;
        if (_paused)
            return;
        if (focused)
            TryStart();
        else
        {
            _startFailedAt = DateTime.MinValue;
            _toldStartError = false;
        }
        UpdateTip();
    }

    private void TryStart(uint gameProcessId = 0)
    {
        if (_capture == null)
            return;
        if (_ffmpeg == null)
        {
            if (!_toldStartError)
            {
                _toldStartError = true;
                Balloon("The recorder didn't download. Open the app again when you're online.");
            }
            return;
        }

        if (_encoder == EncoderKind.None)
        {
            if (!_toldStartError)
            {
                _toldStartError = true;
                Balloon("No hardware encoder found. Recording stays off.");
            }
            return;
        }

        string? mic = null;
        if (_settings.Microphone)
        {
            if (!string.IsNullOrWhiteSpace(_settings.MicrophoneDevice))
                mic = _settings.MicrophoneDevice;
            else
            {
                _microphone ??= LoopbackFeed.MicrophoneNames().FirstOrDefault();
                mic = _microphone;
            }
        }

        if (_settings.Codec == "AV1" && !_av1)
        {
            _settings.Codec = "H.264";
            SettingsStore.Save(_settings);
            Balloon("This GPU can't encode AV1. Recording stays on H.264.");
        }

        var pid = gameProcessId != 0 ? gameProcessId : _games?.ForegroundId() ?? 0;
        if (_capture.Start(_ffmpeg, _settings, _encoder, mic, pid))
        {
            _startFailedAt = DateTime.MinValue;
            _toldStartError = false;
            return;
        }

        // The game window is often still opening. Keep trying, and mention it only
        // when a later try has not started capture.
        var now = DateTime.UtcNow;
        if (_startFailedAt == DateTime.MinValue)
            _startFailedAt = now;
        if (_toldStartError || now - _startFailedAt < TimeSpan.FromSeconds(30))
            return;
        _toldStartError = true;
        var error = _capture.LastError ?? "Capture did not start.";
        Balloon(error);
        Log(error);
    }

    private void OnLogLine(string line)
    {
        if (!_settings.AutoClipOnDeath)
            return;
        if (!DeathLine.Matches(line, out var name))
            return;
        if (Interlocked.CompareExchange(ref _deathBusy, 1, 0) != 0)
            return;
        _ = ClipAfterDeath(name);
    }

    private async Task ClipAfterDeath(string name)
    {
        var dispatcher = System.Windows.Application.Current.Dispatcher;
        _ = dispatcher.BeginInvoke(CueIfRecording);
        void OnLeft() => dispatcher.BeginInvoke(ShowDeathProcessing);
        Interlocked.Exchange(ref _deathHold, 1);
        try
        {
            var seconds = Math.Clamp(_settings.DeathPostRollSeconds, 0, 15);
            if (seconds > 0 && _games != null)
            {
                _games.Left += OnLeft;
                try
                {
                    if (!_games.IsInFront())
                        await dispatcher.InvokeAsync(ShowDeathProcessing);
                    await Task.Delay(TimeSpan.FromSeconds(seconds));
                }
                finally
                {
                    _games.Left -= OnLeft;
                }
            }

            await dispatcher.InvokeAsync(() => SaveClip(name)).Task.Unwrap();
        }
        catch (Exception ex)
        {
            Log(ex.Message);
            _ = dispatcher.BeginInvoke(ClearDeathProcessing);
        }
        finally
        {
            Interlocked.Exchange(ref _deathHold, 0);
            Interlocked.Exchange(ref _deathBusy, 0);
            if (!_closing)
                _ = dispatcher.BeginInvoke(UpdateTip);
        }
    }

    private void CueIfRecording()
    {
        if (_ffmpeg == null || _capture == null)
            return;
        if (!_capture.IsRunning && _capture.Ring.DurationSeconds < 0.25)
            return;
        ClipCue.Play();
    }

    private void ShowDeathProcessing()
    {
        var window = _editor ?? _pending ?? CreateEditor();
        window.ShowProcessing();
        ShowEditor(window);
    }

    private void ClearDeathProcessing() => (_editor ?? _pending)?.ClearProcessing();

    private async Task SaveClip(string? character)
    {
        if (Interlocked.Exchange(ref _saving, 1) == 1)
        {
            ClearDeathProcessing();
            Balloon("Still saving the last clip.");
            return;
        }
        try
        {
            if (_capture == null || _ffmpeg == null)
            {
                ClearDeathProcessing();
                Balloon("The recorder didn't download. Open the app again when you're online.");
                return;
            }

            // Pin the recording identity before yielding. Restarting capture must
            // never substitute a different game's ring or track list in a save.
            var capture = _capture;
            var ring = capture.Ring;
            var button = capture.RecordedSeconds;
            var ffmpeg = _ffmpeg;
            var titles = capture.AudioTitles;
            var stamp = DateTime.Now.ToString("yyyy-MM-dd HH-mm-ss-fff");
            var master = Path.Combine(_settings.SaveFolder, stamp + ".mp4");
            var heard = false;
            if (character == null && ring.DurationSeconds >= 0.25)
            {
                ClipCue.Play();
                heard = true;
            }

            var snapshot = await Task.Run(() => capture.SnapshotAt(ring, button));
            var duration = snapshot.DurationSeconds;
            if (snapshot.Length == 0 || duration <= 0)
            {
                ClearDeathProcessing();
                Log("save skipped bytes=" + snapshot.Length + " running=" + capture.IsRunning + " seconds=" + duration.ToString("0.00"));
                var why = _capture.IsRunning
                    ? "Still buffering. Press the hotkey again in a second."
                    : _games?.IsGameRunning() == true
                        ? "Nothing recorded yet. Click the game so it is in front, then press the hotkey."
                        : "Nothing recorded yet. The game has to be running and in front.";
                Balloon(character == null ? why : character + " died. " + why);
                return;
            }

            if (character == null && !heard)
                ClipCue.Play();
            await Task.Run(() => ClipExport.Remux(ffmpeg, snapshot, master, ring is Mp4Ring, titles));
            if (_exitAfterSave || _closing)
                return;

            var seconds = Math.Max(1, duration);
            var window = _editor ?? _pending ?? CreateEditor();
            window.ClearProcessing();
            window.AddClip(master, seconds);
            var count = window.ClipCount;
            var saved = count == 1 ? "Clip saved." : count + " clips saved.";
            var late = button - snapshot.LatestSeconds;
            if (late > 0.1)
            {
                saved += $" Encoder fell behind by {late:0.0}s.";
                Log(saved);
            }
            if (_games?.IsInFront() == true && _editor == null)
            {
                _pending = window;
                Balloon(character == null
                    ? saved + " The editor opens when you leave the game."
                    : character + " died. " + saved + " The editor opens when you leave the game.");
            }
            else
            {
                ShowEditor(window);
                if (character != null)
                    Balloon(character + " died. " + saved);
                else if (count > 1 || late > 0.1)
                    Balloon(saved);
            }
        }
        catch (Exception ex)
        {
            ClearDeathProcessing();
            Balloon("Could not save the clip. " + ex.Message);
            Log(ex.Message);
        }
        finally
        {
            Interlocked.Exchange(ref _saving, 0);
            if (_exitAfterSave)
                System.Windows.Application.Current.Shutdown();
        }
    }

    private void UpdateTip()
    {
        if (_tray == null)
            return;
        if (_pending != null && _games?.IsInFront() != true)
            RevealEditor();
        if (!_paused && _capture != null && !_exitAfterSave)
        {
            var foreground = _games?.ForegroundId() ?? 0;
            var pid = _capture.GameProcessId;
            var holding = Volatile.Read(ref _deathHold) != 0;
            // Focus loss is not an exit notification. Poll the captured PID
            // even after alt-tab, and switch when another watched game wins focus.
            if (pid != 0 && (!_capture.IsRunning ||
                (!holding && (!GameWindow.IsWatched(pid, _settings.WatchedProcesses) ||
                              (foreground != 0 && foreground != pid)))))
                _capture.Stop();
            if (_capture.IsRunning)
            {
                if (!holding && Volatile.Read(ref _saving) == 0 && _capture.SourceChanged(_settings))
                {
                    _capture.Stop();
                    TryStart(pid);
                }
            }
            else if (foreground != 0 && !holding)
                TryStart(foreground);
        }

        if (_focused && _capture?.IsRunning == true)
            _toldStartError = false;

        var state = _paused
            ? "Paused"
            : _ffmpeg == null
                ? "FFmpeg missing"
                : _encoder == EncoderKind.None
                    ? "No hardware encoder"
                    : _capture?.IsRunning == true
                        ? "Recording"
                        : _games?.IsGameRunning() == true
                            ? "Game is open"
                            : "Waiting for a game";
        var text = StackInfo.Product + " — " + state;
        _tray.Text = text.Length <= 63 ? text : text[..63];
    }

    private IReadOnlyList<string> MicDevices()
    {
        if (_ffmpeg == null)
            return [];
        try
        {
            return LoopbackFeed.MicrophoneNames();
        }
        catch
        {
            return [];
        }
    }

    private string EncoderLine()
    {
        if (_ffmpeg == null)
            return "The recorder didn't download. Open the app again when you're online.";
        var codec = _av1 ? " H.264 or AV1." : " H.264.";
        return "FFmpeg " + FfmpegPin.Version + ". Encoder: " + FfmpegRun.Describe(_encoder) + codec;
    }

    private void Balloon(string text)
    {
        var show = new Action(() => _tray?.ShowBalloonTip(3000, StackInfo.Product, text, Forms.ToolTipIcon.None));
        var app = System.Windows.Application.Current;
        if (app?.Dispatcher.CheckAccess() == true)
            show();
        else
            app?.Dispatcher.BeginInvoke(show);
    }

    private static void OpenFolder(string path)
    {
        Directory.CreateDirectory(path);
        Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
    }

    private static void Log(string line)
    {
        try
        {
            Directory.CreateDirectory(SettingsStore.DirectoryPath);
            var path = Path.Combine(SettingsStore.DirectoryPath, "capture.log");
            File.AppendAllText(path, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss ") + line + Environment.NewLine);
        }
        catch
        {
            // Logging is best effort.
        }
    }

    private static System.Drawing.Icon TrayIcon()
    {
        if (_icon != null)
            return _icon;
        var info = System.Windows.Application.GetResourceStream(new Uri("pack://application:,,,/Assets/icon.png", UriKind.Absolute));
        using var source = new System.Drawing.Bitmap(info!.Stream);
        var size = Math.Max(GetSystemMetrics(49), 32);
        _iconBitmap = new System.Drawing.Bitmap(size, size);
        using (var graphics = System.Drawing.Graphics.FromImage(_iconBitmap))
        {
            graphics.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
            graphics.PixelOffsetMode = System.Drawing.Drawing2D.PixelOffsetMode.HighQuality;
            graphics.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.HighQuality;
            graphics.Clear(System.Drawing.Color.Transparent);
            graphics.DrawImage(source, new System.Drawing.Rectangle(0, 0, size, size));
        }

        _icon = System.Drawing.Icon.FromHandle(_iconBitmap.GetHicon());
        return _icon;
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern int GetSystemMetrics(int nIndex);
}
