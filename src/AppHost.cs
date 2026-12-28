using System.Windows;
using System.Windows.Threading;
using RipClipShip.Hotkey;
using RipClipShip.Ui;
using Forms = System.Windows.Forms;
using MessageBox = System.Windows.MessageBox;

namespace RipClipShip;

public sealed class AppHost : IDisposable
{
    private Mutex? _mutex;
    private Forms.NotifyIcon? _tray;
    private AppSettings _settings = new();
    private bool _warnedCodec;
    private AppSettings RecordingSettings => _settings.ForEncoder(_av1);

    private void SaveStatus()
    {
        try { SettingsStore.SaveBackground(_settings); }
        catch (Exception ex) { Log("Could not save update status. " + ex.Message); }
    }
    private CaptureSession? _capture;
    private ObsCapture? _obs;
    private bool _obsMode;
    private GameWatch? _games;
    private ClientLogWatch? _logs;
    private GlobalHotkey? _hotkey;
    private EditorWindow? _editor;
    private readonly ClipSaveState _save = new();
    private CancellationTokenSource? _postRoll;
    private string? _savingPath;
    private DispatcherTimer? _tipTimer;
    private DispatcherTimer? _updateTimer;
    private int _checking;
    private readonly TrayUpdateFeedback _trayFeedback = new();
    private bool _updateOpen;
    private UpdateReminder? _shownUpdate;
    private bool _releaseChecked;
    private string? _balloonRelease;

    private void NotifyAvailableUpdate()
    {
        if (!_releaseChecked || _shownUpdate is not { Notified: false } reminder ||
            _tray == null || _closing || _updateOpen || _open != null || _save.Active ||
            _games?.IsInFront() == true) return;
        _balloonRelease = reminder.Version;
        _tray.ShowBalloonTip(10000, StackInfo.Product, $"Version {reminder.Version} is available. Click to review the update.", Forms.ToolTipIcon.Info);
        _shownUpdate = _settings.Reminder = reminder with { Notified = true };
        SaveStatus();
    }
    private bool _focused;
    private bool _exitAfterSave;
    private Forms.ToolStripItem? _updateItem;
    private System.Drawing.Icon? _normalIcon, _badgeIcon;
    private string? _ffmpeg;
    private EncoderKind _encoder = EncoderKind.None;
    private bool _av1;
    private string? _microphone;
    private string? _obsNotice;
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

        SettingsState state;
        try { _settings = SettingsStore.Load(out state); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            MessageBox.Show("Could not open your settings. Check folder access and restart the app.\n\n" + ex.Message,
                StackInfo.Product, MessageBoxButton.OK, MessageBoxImage.Warning);
            return false;
        }
        if (state == SettingsState.Invalid &&
            MessageBox.Show("The settings and backup could not be read. Run setup again? Your recordings will be kept. Choose No to exit without replacing the settings.",
                StackInfo.Product, MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes)
            return false;
        var configured = state is SettingsState.Loaded or SettingsState.Restored;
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
            try { SettingsStore.Save(_settings); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                MessageBox.Show("Could not save your settings.\n\n" + ex.Message, StackInfo.Product);
                return false;
            }
        }
        else if (InstalledGames.Adopt(_settings)) SaveStatus();

        _ = CaptureBorder.Permission;
        _capture = new CaptureSession();
        _obs = new ObsCapture();
        _hotkey = new GlobalHotkey();
        _hotkey.Pressed += () => _ = SaveClip(null);
        ClipCue.Warmup();
        BuildTray();
        if (state == SettingsState.Restored) Balloon("Settings restored from your backup.");
        try { DesktopShortcut.Startup.RepairMovedStartup(); }
        catch (Exception ex) { Log("Could not refresh the startup shortcut: " + ex.Message); }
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
        _tipTimer.Tick += (_, _) => CheckStorage();
        DiscordCopies.StartCleanup();
        _tipTimer.Start();
        _updateTimer = new DispatcherTimer { Interval = UpdateCheck.Interval };
        _updateTimer.Tick += (_, _) =>
        {
            _updateTimer.Interval = UpdateCheck.Interval;
            _ = CheckForUpdate(UpdateSourceUi.Background);
        };
        _updateTimer.Start();
        UpdateTip();
        if (!_settings.StartMinimized) OfferDesktopShortcut();
        _ = CheckForUpdate(UpdateSourceUi.Launch);
        _ready = true;
        if (configured && !_settings.StartMinimized)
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
        _postRoll?.Cancel();
        _logs?.Dispose();
        _games?.Dispose();
        _hotkey?.Dispose();
        DropReplay();
        _capture?.Dispose();
        _obs?.Dispose();
        if (_tray != null)
        {
            _tray.Visible = false;
            _tray.Dispose();
            _normalIcon?.Dispose();
            _badgeIcon?.Dispose();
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
        menu.Items.Add("Clips", null, (_, _) => OpenClips());
        menu.Items.Add("Setup", null, (_, _) => OpenSetup());
        menu.Items.Add("Settings", null, (_, _) => OpenSettings());
        _updateItem = menu.Items.Add(TrayUpdateFeedback.Command, null, (_, _) => _ = CheckForUpdate(UpdateSourceUi.Tray));
        menu.Items.Add("About", null, (_, _) => new AboutWindow(EncoderLine()).Show());
        menu.Items.Add("Open save folder", null, (_, _) => OpenFolder(_settings.SaveFolder));
        menu.Items.Add("Open log", null, (_, _) => OpenFolder(SettingsStore.DirectoryPath));
        menu.Items.Add("Exit", null, (_, _) =>
        {
            if (!_save.Active)
                System.Windows.Application.Current.Shutdown();
            else
            {
                _exitAfterSave = true;
                Balloon("Finishing the clip before exiting.");
            }
        });

        _tray = new Forms.NotifyIcon
        {
            Icon = _normalIcon = TrayIcon(false),
            Text = StackInfo.Product,
            Visible = true,
            ContextMenuStrip = menu,
        };
        _tray.BalloonTipClicked += (_, _) =>
        {
            if (_balloonRelease != null && _balloonRelease == _shownUpdate?.Version && !_closing)
                _ = CheckForUpdate(UpdateSourceUi.Tray);
            _balloonRelease = null;
        };
        _tray.MouseClick += (_, e) =>
        {
            if (e.Button == Forms.MouseButtons.Left)
                OpenSettings();
        };
    }

    private void OfferDesktopShortcut()
    {
        try
        {
            var shortcut = DesktopShortcut.Current;
            if (!shortcut.ShouldOffer(_games?.IsInFront() == true)) return;
            var create = new ShortcutWindow().ShowDialog() == true;
            shortcut.Remember();
            if (create) shortcut.Create();
        }
        catch (Exception ex)
        {
            Log(ex.Message);
            Balloon("Couldn't finish desktop shortcut setup. Try again in Settings.");
        }
    }

    private void OpenSetup()
    {
        var window = new SetupWindow(_settings, EncoderLine(), MicDevices(), suggestInstalled: false, av1Available: _av1, capturePid: CaptureProcessId);
        if (ShowModal(window))
            Apply(window.Settings);
    }

    private DateTime _nextCleanup;
    private bool _cleaning;

    private async void CheckStorage()
    {
        var now = DateTime.UtcNow;
        var rules = _settings.Cleanup;
        if (_cleaning || !rules.Due(now) || now < _nextCleanup || _closing ||
            _open != null || _editor != null || _save.Active || CaptureRunning()) return;
        _nextCleanup = now.AddMinutes(15);
        _cleaning = true;
        var folder = _settings.SaveFolder;
        try
        {
            var clips = await Task.Run(() => ClipStorage.Scan(folder));
            foreach (var clip in rules.Plan(clips, now))
            {
                if (_closing || _open != null || _editor != null || _save.Active || CaptureRunning() ||
                    rules != _settings.Cleanup || folder != _settings.SaveFolder) break;
                await ClipStorage.RecycleAsync([clip], automatic: true);
            }
        }
        catch (Exception ex) { Debug.WriteLine(ex); }
        finally { _cleaning = false; }
    }

    private void OpenSettings() => OpenSettingsPage(null);

    private void OpenSettingsPage(EditorDestination? destination)
    {
        if (_open is SettingsWindow existing)
        {
            existing.FromEditor(destination ?? EditorDestination.General);
            ActivateOpen();
            return;
        }
        if (_open != null) { ActivateOpen(); return; }
        if (destination == null && (DateTime.UtcNow - _closedAt).TotalMilliseconds < 400) return;
        var window = CreateShell();
        window.FromEditor(destination ?? EditorDestination.General);
        window.Show();
    }

    private SettingsWindow CreateShell()
    {
        var window = new SettingsWindow(_settings, EncoderLine(), MicDevices(), () => _ = CheckForUpdate(UpdateSourceUi.Settings), av1Available: _av1);
        _open = window;
        window.Closed += (_, _) =>
        {
            if (_open == window) _open = null;
            _closedAt = DateTime.UtcNow;
        };
        window.Pages.SelectionChanged += (_, e) =>
        {
            if (e.Source == window.Pages && window.LibraryPage.IsSelected && _editor == null) EnsureEditor(window);
        };
        window.ConfigureLibrary(_ffmpeg ?? "", CaptureProcessId, clip => OpenClips(selected: clip));
        window.RemovedClip = path => _editor?.RemoveMissingClip(path);
        window.LiveReport = () =>
        {
            var running = CaptureRunning();
            var status = !running ? "Idle" : _obsMode ? "OBS Game Capture | live counters unavailable"
                : _capture?.LiveHealth()?.ToString() ?? "Window Capture starting";
            var helper = !running ? null : _obsMode ? _obs?.MemoryDetails() : _capture?.MemoryDetails();
            return status + "\n\nMemory\n" + MemoryReport.App() + (helper == null ? "" : "\n" + helper);
        };
        window.SetUpdate(_shownUpdate);
        window.SnoozeUpdate += SnoozeUpdate;
        RefreshCaptureStatus(window);
        window.ApplySettings = next => Apply(next, fromSettings: true);
        return window;
    }

    private uint _namedPid;
    private string? _gameName;

    private void RefreshCaptureStatus(SettingsWindow? window)
    {
        var running = CaptureRunning();
        var pid = running ? CaptureProcessId() : 0;
        if (_namedPid != pid || _gameName == null)
        {
            _namedPid = pid;
            _gameName = pid == 0 ? null : LibraryClip.GameFor(pid);
            if (_gameName == LibraryClip.Unknown) _gameName = null;
        }
        var state = !running && _exitReplay?.Available(Environment.TickCount64) == true
            ? new CaptureIndicator("Replay available · Press your clip hotkey", false)
            : CaptureIndicator.Create(running, _gameName);
        window?.SetCaptureStatus(state.Text, state.Active);
        if (_tray != null)
        {
            var text = StackInfo.Product + " — " + state.Text + (_shownUpdate == null ? "" : $" · Update available (v{_shownUpdate.Version})");
            _tray.Text = text.Length <= 127 ? text : text[..126] + "…";
        }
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

    private void Apply(AppSettings next, bool fromSettings = false)
    {
        if (_hotkey != null && !_hotkey.Register(next.Hotkey))
        {
            if (fromSettings) throw new InvalidOperationException(
                next.Hotkey.EndsWith("+F12", StringComparison.OrdinalIgnoreCase)
                    ? "Windows reserves F12 for debugging. Try a different key, such as Ctrl + F9."
                    : "Windows couldn’t register this shortcut. It may be reserved or already in use.");
            if (_hotkey.IsRegistered)
            {
                next.Hotkey = _settings.Hotkey;
                Balloon("Hotkey already in use. Kept " + next.Hotkey + ".");
            }
            else
                Balloon("Hotkey already in use. Choose another shortcut in Settings.");
        }
        var restart = !_settings.SameRecordingAs(next) ||
            (CaptureRunning() && _obsMode != (next.UseObs && ObsPortable.IsInstalled));
        var pid = CaptureProcessId();
        try { SettingsStore.Save(next); }
        catch
        {
            _hotkey?.Register(_settings.Hotkey);
            throw;
        }
        _nextCleanup = default;
        if (restart || next.ReplayGraceSeconds != _settings.ReplayGraceSeconds) DropReplay();
        _settings = next;
        if (!next.AutoOpenEditor) _save.CancelAutoOpen();
        _editor?.SetSharing(next);
        _editor?.SetExportCodec(RecordingSettings.Codec);
        _games?.UpdateProcesses(_settings.WatchedProcesses);
        _logs?.Update(_settings.ClientLogs);
        if (restart)
        {
            _microphone = null;
            _postRoll?.Cancel();
            StopCapture();
            _startFailedAt = DateTime.MinValue;
            _toldStartError = false;
            if (GameWindow.IsWatched(pid, next.WatchedProcesses))
                TryStart(pid);
        }
        UpdateTip();
    }

    private void RefreshReminder()
    {
        var reminder = _settings.Reminder;
        if (reminder?.Visible(StackInfo.Version, _settings.IgnoredUpdate, DateTime.UtcNow) != true)
            reminder = null;
        if (_shownUpdate == reminder || _tray == null) return;
        _shownUpdate = reminder;
        _editor?.ShowUpdate(reminder != null);
        _updateItem!.Text = TrayUpdateFeedback.MenuText(reminder);
        _tray.Icon = reminder == null ? _normalIcon : (_badgeIcon ??= TrayIcon(true));
        if (_open is SettingsWindow settings)
            settings.SetUpdate(reminder);
    }

    private void SnoozeUpdate()
    {
        if (_settings.Reminder == null) return;
        _settings.Reminder = _settings.Reminder.Snooze(DateTime.UtcNow);
        SaveStatus();
        RefreshReminder();
    }

    private enum UpdateSourceUi { Launch, Background, Tray, Settings }

    private void ReportTrayResult(string message, bool error)
    {
        if (_closing || !_trayFeedback.Complete()) return;
        // Return control to the shell so the tray menu closes before the notification.
        System.Windows.Application.Current.Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() =>
        {
            _balloonRelease = null;
            if (!_closing)
                _tray?.ShowBalloonTip(8000, StackInfo.Product, message,
                    error ? Forms.ToolTipIcon.Warning : Forms.ToolTipIcon.Info);
        }));
    }

    private async Task CheckForUpdate(UpdateSourceUi source)
    {
        var manual = source is UpdateSourceUi.Settings or UpdateSourceUi.Tray;
        var origin = source == UpdateSourceUi.Settings ? _open as SettingsWindow : null;
        var viewRequested = manual && _shownUpdate != null;

        void Report(string message, bool error = false)
        {
            if (_closing) return;
            ReportTrayResult(message, error);
            if (origin?.IsVisible == true)
                origin.SetUpdateStatus(message, error: error);
        }

        if (_updateOpen || (!manual && !UpdateCheck.Due(_settings.LastUpdateCheckUtc, DateTime.UtcNow,
                launch: source == UpdateSourceUi.Launch)))
            return;
        // A tray click during a scheduled lookup subscribes to its final result.
        if (source == UpdateSourceUi.Tray)
            _trayFeedback.Request(viewRequested);
        if (Interlocked.CompareExchange(ref _checking, 1, 0) != 0)
        {
            origin?.SetUpdateStatus("An update check is already in progress. Try again shortly.", error: true);
            return;
        }
        origin?.SetUpdateStatus("Checking for updates…", busy: true);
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
                Report("Could not check for updates. Please try again later.", error: true);
                return;
            }

            if (_closing) return;
            _settings.LastUpdateCheckUtc = DateTime.UtcNow.ToString("o");
            // Count from completion so request latency cannot make the next tick too early.
            _updateTimer!.Stop();
            _updateTimer.Interval = UpdateCheck.Interval;
            _updateTimer.Start();
            _settings.Reminder = UpdateReminder.FromRelease(info, StackInfo.Version, _settings.Reminder);
            _releaseChecked = true;
            manual |= _trayFeedback.Pending;
            viewRequested |= _trayFeedback.ReviewRequested;
            if (manual && _settings.Reminder is { } available)
            {
                // An explicit check can reveal a previously snoozed release.
                _settings.IgnoredUpdate = "";
                _settings.Reminder = available with { SnoozedUntilUtc = null, Notified = true };
            }
            SaveStatus();
            RefreshReminder();
            if (!manual) return;

            if (info == null || _settings.Reminder == null)
            {
                var message = info == null ? "No release on GitHub yet." :
                    UpdateCheck.IsNewer(StackInfo.Version, info.Version) ? "The Windows download isn't ready yet." :
                    TrayUpdateFeedback.Current(StackInfo.Version);
                Report(message, error: info == null || UpdateCheck.IsNewer(StackInfo.Version, info.Version));
                return;
            }

            if (viewRequested) _trayFeedback.Complete();
            else ReportTrayResult(TrayUpdateFeedback.Available(info.Version), false);
            if (origin != null && !origin.IsVisible) return;
            origin?.SetUpdateStatus("");
            if (!viewRequested) return;

            _updateOpen = true;
            try
            {
                var window = new UpdateWindow(info);
                if (_open?.IsVisible == true) window.Owner = _open;
        
                if (window.ShowDialog() == true && window.InstallRequested)
                    System.Windows.Application.Current.Shutdown();
                else if (window.SnoozeRequested)
                    SnoozeUpdate();
            }
            finally
            {
                _updateOpen = false;
            }
        }
        finally
        {
            ReportTrayResult("Could not check for updates. Please try again later.", true);
            Interlocked.Exchange(ref _checking, 0);
        }
    }

    private void OpenClips(bool automatic = false, LibraryClip? selected = null)
    {
        if (_open != null && _open is not SettingsWindow) { ActivateOpen(); return; }
        var shell = _open as SettingsWindow ?? CreateShell();
        if (automatic && _games?.IsInFront() == true)
        {
            if (!shell.IsVisible) shell.Close();
            return;
        }
        var window = EnsureEditor(shell);
        shell.LibraryPage.IsSelected = true;
        if (selected == null) window.ShowLibrary();
        else window.EditFromLibrary(selected);
        if (!shell.IsVisible) shell.Show();
        ActivateOpen();
    }

    private EditorWindow EnsureEditor(SettingsWindow shell)
    {
        if (_editor != null) return _editor;
        var window = CreateEditor(shell);
        _editor = window;
        shell.LibraryPage.Content = window;
        for (var i = _save.Deferred.Count - 1; i >= 0; i--)
        {
            var clip = _save.Deferred[i];
            window.AddClip(clip.Path, clip.Seconds);
        }
        _save.EditorOpened();
        window.ShowLibrary();
        if (_save.Active)
            window.ShowProcessing(_savingPath == null ? _save.RemainingSeconds(Environment.TickCount64) : 0);
        _ = LoadSavedClips(window, _settings.SaveFolder);
        return window;
    }

    private async Task LoadSavedClips(EditorWindow window, string folder)
    {
        try
        {
            // Paint the live card first, even on a slow drive or in a large library.
            await Dispatcher.Yield(DispatcherPriority.Background);
            if (_editor != window)
                return;
            var known = window.LibraryPaths();
            var files = await Task.Run(() => SavedClips(folder, includeExports: true).Select(LibraryClip.Read).ToArray());
            if (_editor != window || folder != _settings.SaveFolder)
                return;

            // Don't re-add a deferred clip deleted during enumeration, or a new
            // save that published its file before its UI continuation ran.
            known.UnionWith(window.LibraryPaths());
            if (_savingPath != null)
                known.Add(_savingPath);
            var added = 0;
            foreach (var file in files)
            {
                if (!known.Add(file.Path))
                    continue;
                window.AddLibraryClip(file);
                if (++added == 24 || added % 128 == 0)
                {
                    await Dispatcher.Yield(DispatcherPriority.Background);
                    if (_editor != window || folder != _settings.SaveFolder)
                        return;
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            if (_editor == window)
                Balloon("Cannot open the clips folder. " + ex.Message);
        }
        finally { if (_editor == window) window.RestoreFilters(); }
    }

    internal static IEnumerable<string> SavedClips(string folder, bool includeExports = false)
    {
        if (string.IsNullOrWhiteSpace(folder) || !Directory.Exists(folder))
            yield break;
        foreach (var file in Directory.EnumerateFiles(folder, "*.mp4")
                     .Where(path => !Path.GetFileName(path).StartsWith(".rip-", StringComparison.OrdinalIgnoreCase) &&
                                    (includeExports || !path.EndsWith("-discord.mp4", StringComparison.OrdinalIgnoreCase)))
                     .OrderByDescending(File.GetLastWriteTimeUtc))
            yield return file;
    }

    private EditorWindow CreateEditor(SettingsWindow shell)
    {
        var ffmpeg = _ffmpeg ?? "";
        var window = new EditorWindow(shell,
            ffmpeg,
            ffmpeg.Length == 0 ? null : FfmpegLocator.ProbeBeside(ffmpeg),
            _encoder,
            _settings.DiscordMegabytes,
            _settings.SaveFolder,
            RecordingSettings.Codec);
        window.SavingPath = () => _savingPath;
        window.StartLibrary();
        window.ShowUpdate(_shownUpdate != null);
        window.ReviewUpdate = () => _ = CheckForUpdate(UpdateSourceUi.Tray);
        window.Navigate = destination => OpenSettingsPage(destination);
        window.SetSharing(_settings);
        shell.Closed += (_, _) =>
        {
            if (_editor == window)
                _editor = null;
        };
        return window;
    }

    private void RevealEditor()
    {
        // A queued Left event can arrive after the user returned to the game.
        if (_closing || _exitAfterSave || _editor != null || !_settings.AutoOpenEditor || !_save.NeedsEditor || _games?.IsInFront() == true)
            return;
        OpenClips(automatic: true);
    }

    private void OnFocus(bool focused)
    {
        _focused = focused;
        if (_save.IsDeath)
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
        if (_finishingObs && (_games?.ForegroundId() ?? 0) != 0) DropReplay();
        if (_capture == null || _obs == null || _finishingObs)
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

        if (!_warnedCodec && _settings.Codec == "AV1" && !_av1)
        {
            _warnedCodec = true;
            Balloon("AV1 is unavailable. Using H.264 for this session. Your AV1 preference is saved.");
        }

        var pid = gameProcessId != 0 ? gameProcessId : _games?.ForegroundId() ?? 0;
        if (_exitReplay != null && pid != 0 && GameWindow.TryClient(_settings.WatchedProcesses, pid, out _)) DropReplay();
        var started = UseGameCapture()
            ? StartObs(mic, pid)
            : StartWindow(mic, pid);
        if (started)
        {
            DropReplay();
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
        var error = CaptureError() ?? "Capture did not start.";
        Balloon(error);
        Log(error);
    }

    private bool UseGameCapture() => _settings.UseObs && ObsPortable.IsInstalled;

    private bool StartObs(string? mic, uint pid)
    {
        _obsMode = true;
        if (_capture?.IsRunning == true)
            _capture.Stop();
        return _obs!.Start(RecordingSettings, _encoder, mic, pid);
    }

    private bool StartWindow(string? mic, uint pid)
    {
        _obsMode = false;
        if (_obs?.IsRunning == true)
            _obs.Stop();
        return _capture!.Start(_ffmpeg!, RecordingSettings, _encoder, mic, pid);
    }

    private bool CaptureRunning() => _obsMode ? _obs?.IsRunning == true : _capture?.IsRunning == true;

    private uint CaptureProcessId() => _obsMode ? _obs?.GameProcessId ?? 0 : _capture?.GameProcessId ?? 0;

    private string? CaptureError() => _obsMode ? _obs?.LastError : _capture?.LastError;

    private long _releaseReplayAt;
    private ExitReplay? _exitReplay;
    private bool _finishingObs;

    private void DropReplay()
    {
        _exitReplay?.Dispose();
        _exitReplay = null;
    }

    private void GameClosed()
    {
        var seconds = _settings.ReplayGraceSeconds;
        var game = _namedPid == CaptureProcessId() ? _gameName ?? LibraryClip.Unknown : LibraryClip.Unknown;
        var now = Environment.TickCount64;
        DropReplay();
        if (seconds > 0 && _obsMode && _obs is { IsRunning: true } obs && obs.RecordedSeconds >= 0.25)
        {
            // OBS owns its buffer. Request one replay before stopping the helper.
            _finishingObs = true;
            _obsMode = false;
            _exitReplay = new ExitReplay(now, seconds, game, obs.AudioTitles, file: FinishObsAsync(obs));
            return;
        }
        if (seconds > 0 && !_obsMode && _capture is { } capture && capture.Ring.DurationSeconds >= 0.25)
            _exitReplay = new ExitReplay(now, seconds, game, capture.AudioTitles, capture.Ring);
        StopCapture();
    }

    private async Task<string> FinishObsAsync(ObsCapture obs)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(12));
        try { return await obs.SaveReplayAsync(timeout.Token); }
        catch (Exception ex)
        {
            Log("Could not retain OBS replay. " + ex.Message);
            throw;
        }
        finally
        {
            obs.Stop();
            _finishingObs = false;
        }
    }

    private void StopCapture()
    {
        if (!_obsMode && _capture?.Ring.DurationSeconds > 0)
            _releaseReplayAt = Environment.TickCount64 + 15000;
        _capture?.Stop();
        _obs?.Stop();
        _obsMode = false;
    }

    private void OnLogLine(string line)
    {
        if (!_settings.AutoClipOnDeath || !DeathLine.Matches(line, out var name))
            return;
        // Log callbacks run off-thread. Measure from detection, but serialize
        // both save entry points and every UI transition on the dispatcher.
        var detected = Environment.TickCount64;
        System.Windows.Application.Current?.Dispatcher.BeginInvoke(() => _ = SaveClip(name, detected));
    }

    private async Task RecordPostRoll()
    {
        using var cancel = new CancellationTokenSource();
        _postRoll = cancel;
        try
        {
            while (true)
            {
                cancel.Token.ThrowIfCancellationRequested();
                var now = Environment.TickCount64;
                var remaining = _save.RemainingMilliseconds(now);
                if (remaining == 0 || !CaptureRunning())
                    return;
                _editor?.ShowProcessing(_save.RemainingSeconds(now));
                // Wake at the next whole-second boundary, without accumulating
                // dispatcher delays or extending the capture for a late tick.
                await Task.Delay((remaining - 1) % 1000 + 1, cancel.Token);
            }
        }
        finally
        {
            _postRoll = null;
        }
    }

    private async Task SaveClip(string? character, long? detected = null)
    {
        if (_closing || _exitAfterSave)
            return;
        if (!_save.TryBegin(character != null, detected ?? Environment.TickCount64,
                            _settings.DeathPostRollSeconds, _editor != null, _settings.AutoOpenEditor))
        {
            if (character == null || !_save.IsDeath)
                Balloon("Still saving the last clip.");
            return;
        }
        ExitReplay? retained = null;
        string? savedPath = null;
        double savedSeconds = 0;
        try
        {
            if (_ffmpeg == null)
            {
                Balloon("The recorder didn't download. Open the app again when you're online.");
                return;
            }

            if (character == null && _exitReplay?.BeginSave(Environment.TickCount64) == true)
                retained = _exitReplay;
            if (_obsMode || retained?.FileTask != null)
            {
                (savedPath, savedSeconds) = await SaveObsClip(character, retained);
                return;
            }

            if (_capture == null)
            {
                Balloon("The recorder didn't download. Open the app again when you're online.");
                return;
            }

            var game = retained?.Game ?? LibraryClip.GameFor(CaptureProcessId());
            var capture = _capture;
            var ring = retained?.Ring ?? capture.Ring;
            var buffered = ring.DurationSeconds >= 0.25;
            var recording = buffered || capture.IsRunning;
            if (character != null && recording)
            {
                ClipCue.Play();
                if (_save.RemainingMilliseconds(Environment.TickCount64) > 0)
                {
                    RevealEditor();
                    await RecordPostRoll();
                    if (_closing || !ReferenceEquals(capture.Ring, ring))
                        return;
                }
            }

            // Pin the recording identity before yielding. Restarting capture must
            // never substitute a different game's ring or track list in a save.
            var button = retained == null ? capture.RecordedSeconds : ring.LatestSeconds;
            var health = retained == null ? capture.Health : null;
            var lag = button - ring.LatestSeconds;
            var ffmpeg = _ffmpeg;
            var titles = retained?.Titles ?? capture.AudioTitles;
            var stamp = DateTime.Now.ToString("yyyy-MM-dd HH-mm-ss-fff");
            var master = Path.Combine(_settings.SaveFolder, stamp + ".mp4");
            _savingPath = master;
            if (character == null && buffered)
                ClipCue.Play();

            _editor?.ShowProcessing(0);
            var wait = Stopwatch.StartNew();
            var snapshotTask = Task.Run(() =>
            {
                var result = retained == null ? capture.SnapshotAt(ring, button) : ring.Snapshot();
                wait.Stop();
                return result;
            });
            if (recording)
                RevealEditor();
            var snapshot = await snapshotTask;
            var duration = snapshot.DurationSeconds;
            if (snapshot.Length == 0 || duration <= 0)
            {
                Log("save skipped bytes=" + snapshot.Length + " running=" + capture.IsRunning + " seconds=" + duration.ToString("0.00"));
                var why = _capture.IsRunning
                    ? "Still buffering. Press the hotkey again in a second."
                    : _games?.IsGameRunning() == true
                        ? "Nothing recorded yet. Click the game so it is in front, then press the hotkey."
                        : "Nothing recorded yet. The game has to be running and in front.";
                Balloon(character == null ? why : character + " died. " + why);
                return;
            }

            if (character == null && !buffered)
                ClipCue.Play();
            var stats = health == null ? null : SavedHealth.Window(health, snapshot, button, lag, (int)wait.ElapsedMilliseconds);
            await Task.Run(() => ClipExport.Remux(ffmpeg, snapshot, master, ring is Mp4Ring, titles));
            if (_exitAfterSave || _closing)
                return;

            _nextCleanup = default;
            LibraryClip.Saved(master, game, character != null, ffmpeg, health: stats);
            savedPath = master;
            savedSeconds = Math.Max(1, duration);
            _editor?.AddSavedClip(master, savedSeconds);
            // The library includes historical files, not just this session's saves.
            var saved = "Clip saved.";
            var late = button - snapshot.LatestSeconds;
            if (late > 0.1)
            {
                saved += $" Encoder fell behind by {late:0.0}s.";
                Log(saved);
            }
            if (_save.NeedsEditor && _games?.IsInFront() == true)
            {
                Balloon(character == null
                    ? saved + " The editor opens when you leave the game."
                    : character + " died. " + saved + " The editor opens when you leave the game.");
            }
            else
            {
                if (character != null)
                    Balloon(character + " died. " + saved);
                else if (late > 0.1)
                    Balloon(saved);
            }
        }
        catch (OperationCanceledException)
        {
            // Pausing or restarting capture invalidates this post-roll.
        }
        catch (Exception ex)
        {
            Balloon("Could not save the clip. " + ex.Message);
            Log(ex.Message);
        }
        finally
        {
            retained?.EndSave();
            _savingPath = null;
            _save.Finish(savedPath, savedSeconds);
            _editor?.ClearProcessing();
            if (_exitAfterSave)
                System.Windows.Application.Current.Shutdown();
            else if (!_closing)
            {
                RevealEditor();
                if (character != null)
                    _ = System.Windows.Application.Current.Dispatcher.BeginInvoke(UpdateTip);
            }
        }
    }

    private async Task<(string? Path, double Seconds)> SaveObsClip(string? character, ExitReplay? retained)
    {
        var obs = _obs;
        var ffmpeg = _ffmpeg;
        if (obs == null || ffmpeg == null)
        {
            Balloon("Download portable OBS to use OBS Game Capture.");
            return (null, 0);
        }

        var game = retained?.Game ?? LibraryClip.GameFor(obs.GameProcessId);
        var buffered = retained != null || obs.RecordedSeconds >= 0.25;
        var recording = buffered || obs.IsRunning;
        if (character != null && recording)
        {
            ClipCue.Play();
            if (_save.RemainingMilliseconds(Environment.TickCount64) > 0)
            {
                RevealEditor();
                await RecordPostRoll();
                if (_closing)
                    return (null, 0);
            }
        }

        if (!buffered && !obs.IsRunning)
        {
            var why = _games?.IsGameRunning() == true
                ? "Nothing recorded yet. Click the game so it is in front, then press the hotkey."
                : "Nothing recorded yet. The game has to be running and in front.";
            Balloon(character == null ? why : character + " died. " + why);
            return (null, 0);
        }

        if (!buffered)
        {
            Balloon(character == null
                ? "Still buffering. Press the hotkey again in a second."
                : character + " died. Still buffering. Press the hotkey again in a second.");
            return (null, 0);
        }

        if (character == null)
            ClipCue.Play();

        var titles = retained?.Titles ?? obs.AudioTitles;
        var stamp = DateTime.Now.ToString("yyyy-MM-dd HH-mm-ss-fff");
        var master = Path.Combine(_settings.SaveFolder, stamp + ".mp4");
        _savingPath = master;
        _editor?.ShowProcessing(0);
        if (recording)
            RevealEditor();

        var replay = await (retained?.FileTask ?? obs.SaveReplayAsync(CancellationToken.None));
        await Task.Run(() => ClipExport.RemuxFile(ffmpeg, replay, master, titles));
        try { if (retained == null) File.Delete(replay); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }

        if (_exitAfterSave || _closing)
            return (null, 0);

        var probe = FfmpegLocator.ProbeBeside(ffmpeg);
        var duration = await Task.Run(() => AudioTracks.Inspect(ffmpeg, probe, master).Duration);
        _nextCleanup = default;
        LibraryClip.Saved(master, game, character != null, ffmpeg, duration, SavedHealth.Obs());
        var savedSeconds = Math.Max(1, duration);
        _editor?.AddSavedClip(master, savedSeconds);
        var saved = "Clip saved.";
        if (_save.NeedsEditor && _games?.IsInFront() == true)
        {
            Balloon(character == null
                ? saved + " The editor opens when you leave the game."
                : character + " died. " + saved + " The editor opens when you leave the game.");
        }
        else if (character != null)
            Balloon(character + " died. " + saved);

        return (master, savedSeconds);
    }

    private void UpdateTip()
    {
        if (_tray == null)
            return;
        RefreshReminder();
        NotifyAvailableUpdate();
        RevealEditor();
        if (_exitReplay?.Available(Environment.TickCount64) == false ||
            (_finishingObs && _exitReplay != null && (_games?.RunningId(requireWindow: true) ?? 0) != 0))
            DropReplay();
        if ((_capture != null || _obs != null) && !_exitAfterSave && !_finishingObs)
        {
            var foreground = _games?.ForegroundId() ?? 0;
            var pid = CaptureProcessId();
            var holding = _save.IsDeath || (_obsMode && _save.Active);
            // Focus loss is not an exit notification. Poll the captured PID
            // even after alt-tab, and switch when another watched game wins focus.
            // If the encoder exits during post-roll, save the available frames
            // first. Stop() replaces the ring and would lose the whole death.
            if (!holding && pid != 0)
            {
                if (!GameWindow.IsWatched(pid, _settings.WatchedProcesses) ||
                    (!_obsMode && _capture?.WindowClosed == true &&
                     !GameWindow.TryClient(_settings.WatchedProcesses, pid, out _)))
                    GameClosed();
                else if (!CaptureRunning() || (foreground != 0 && foreground != pid))
                    StopCapture();
            }
            if (CaptureRunning())
            {
                var changed = _obsMode ? _obs?.SourceChanged(_settings) == true : _capture?.SourceChanged(_settings) == true;
                if (!_save.Active && changed)
                {
                    StopCapture();
                    TryStart(pid);
                }
            }
            else if (!holding && !(_obsMode && _obs?.IsStarting == true))
            {
                // Settings can be in front when the recorder launches. Only start
                // against a configured game window, never the foreground desktop.
                var target = foreground != 0 ? foreground : _games?.RunningId(requireWindow: true) ?? 0;
                if (target != 0) TryStart(target);
            }
        }

        // A quiet tray process may never allocate enough to trigger another full GC.
        if (_releaseReplayAt != 0 && Environment.TickCount64 >= _releaseReplayAt)
        {
            if (CaptureRunning() || _obs?.IsStarting == true) _releaseReplayAt = 0;
            else if (_exitReplay == null && !_save.Active && _editor == null && _open == null && !_closing &&
                     (_games?.RunningId(requireWindow: true) ?? 0) == 0)
            {
                _releaseReplayAt = 0;
                if (GC.GetGCMemoryInfo().TotalCommittedBytes >= 256L << 20)
                    GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive, true, true);
            }
        }
        RefreshCaptureStatus(_open as SettingsWindow);
        if (_focused && CaptureRunning())
            _toldStartError = false;
        if (_obsMode && _obs?.Notice is string notice && notice != _obsNotice)
        {
            _obsNotice = notice;
            Balloon(notice);
        }
        else if (!_obsMode)
            _obsNotice = null;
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
        var show = new Action(() =>
        {
            _balloonRelease = null;
            _tray?.ShowBalloonTip(3000, StackInfo.Product, text, Forms.ToolTipIcon.None);
        });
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

    private static System.Drawing.Icon TrayIcon(bool badge)
    {
        var info = System.Windows.Application.GetResourceStream(new Uri("pack://application:,,,/RipClipShip;component/Assets/icon.png", UriKind.Absolute));
        using var source = new System.Drawing.Bitmap(info!.Stream);
        var size = Math.Max(GetSystemMetrics(49), 32);
        using var bitmap = new System.Drawing.Bitmap(size, size);
        using (var graphics = System.Drawing.Graphics.FromImage(bitmap))
        {
            graphics.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
            graphics.PixelOffsetMode = System.Drawing.Drawing2D.PixelOffsetMode.HighQuality;
            graphics.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.HighQuality;
            graphics.Clear(System.Drawing.Color.Transparent);
            graphics.DrawImage(source, new System.Drawing.Rectangle(0, 0, size, size));
            if (badge)
            {
                using var amber = new System.Drawing.SolidBrush(System.Drawing.Color.FromArgb(255, 180, 68));
                graphics.FillEllipse(System.Drawing.Brushes.Black, size * .50f, 0, size * .50f, size * .50f);
                graphics.FillEllipse(amber, size * .56f, size * .06f, size * .38f, size * .38f);
            }
        }

        var handle = bitmap.GetHicon();
        try { return (System.Drawing.Icon)System.Drawing.Icon.FromHandle(handle).Clone(); }
        finally { DestroyIcon(handle); }
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool DestroyIcon(IntPtr handle);

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern int GetSystemMetrics(int nIndex);
}
