using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using RipClipShip.Hotkey;

namespace RipClipShip.Ui;

public partial class SettingsWindow : ToolWindow
{
    internal void SetCaptureStatus(string status, bool recording)
    {
        if (RecordingPage.IsVisible && IsLoaded && (recording || _wasRecording)) UpdateEstimate();
        _wasRecording = recording;
        if (CaptureStatusText.Text == status && recording == (RecordingDot.Visibility == Visibility.Visible)) return;
        CaptureStatusText.Text = status;
        RecordingDot.Visibility = recording ? Visibility.Visible : Visibility.Collapsed;
    }

    private bool _wasRecording;
    private bool _startup;
    private bool _removeShortcut;

    private void RefreshShortcut()
    {
        try
        {
            var shortcut = DesktopShortcut.Current;
            _removeShortcut = shortcut.Exists;
            ShortcutButton.Content = _removeShortcut ? "Remove desktop shortcut" : "Create desktop shortcut";
            ShortcutButton.IsEnabled = true;
        }
        catch (Exception ex)
        {
            ShortcutButton.IsEnabled = false;
            ShortcutButton.ToolTip = ex.Message;
        }
    }

    private void OnShortcut(object sender, RoutedEventArgs e)
    {
        try
        {
            var shortcut = DesktopShortcut.Current;
            if (_removeShortcut) shortcut.Remove();
            else shortcut.Create();
            shortcut.Remember();
        }
        catch (Exception ex)
        {
            AppDialog.ShowMessage(this, ex.Message, "Desktop shortcut");
        }
        RefreshShortcut();
    }

    private bool _listeningHotkey;
    private string _committedHotkey = "";
    private string _resolution = "1080p";
    private string _quality = "Medium";
    private string _codec = "H.264";
    private int _frameRate = 60;

    public AppSettings Settings { get; private set; }

    private readonly Action? _checkUpdates;

    public SettingsWindow(AppSettings settings, string encoderLine, IReadOnlyList<string>? microphones = null, Action? checkUpdates = null, bool av1Available = false)
    {
        _checkUpdates = checkUpdates;
        Settings = settings;
        InitializeComponent();
        RefreshShortcut();
        CaptureMethod.UseObs = settings.UseObs;
        PreviewDisplay.Changed += UpdateEstimate;
        Loaded += (_, _) => UpdateEstimate();
        var previous = default(PixelSize);
        LocationChanged += (_, _) =>
        {
            if (!IsLoaded) return;
            var current = FrameSize.ForWindow(this);
            if (current == previous) return;
            previous = current;
            UpdateEstimate();
        };
        CaptureMethod.AddHandler(System.Windows.Controls.Primitives.ToggleButton.CheckedEvent,
            new RoutedEventHandler((_, _) => UpdateEstimate()));
        foreach (var toggle in new[] { MicBox, MicMuteBox, DiscordTrackBox, DiscordMuteBox })
        {
            toggle.Checked += (_, _) => UpdateEstimate();
            toggle.Unchecked += (_, _) => UpdateEstimate();
        }
        CaptureMethod.InstallingChanged += _ => RefreshSaveState();
        Closed += (_, _) => CaptureMethod.CancelInstall();
        EncoderText.Text = encoderLine;
        SaveFolderBox.Text = settings.SaveFolder;
        BufferBox.Text = settings.BufferSeconds.ToString(CultureInfo.InvariantCulture);
        SetGraceOptions(settings.ReplayGraceSeconds);
        _resolution = settings.Resolution;
        _quality = settings.Quality;
        _codec = settings.Codec;
        _frameRate = settings.FrameRate;
        if (!av1Available)
        {
            CodecAv1.IsEnabled = false;
            if (_codec != "AV1") CodecAv1.Visibility = Visibility.Collapsed;
            else CodecAv1.ToolTip = "AV1 is saved. Recording uses H.264 while AV1 is unavailable.";
        }
        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000))
            CaptureBorderHelp.Visibility = Visibility.Collapsed;

        MarkChoices();
        try { StartupBox.IsChecked = _startup = DesktopShortcut.Startup.StartupEnabled; }
        catch (Exception ex)
        {
            StartupBox.IsEnabled = false;
            StartupBox.ToolTip = ex.Message;
        }
        ReducedPreviewBox.IsChecked = settings.ReducedPreview;
        AutoOpenBox.IsChecked = settings.AutoOpenEditor;
        StartMinimizedBox.IsChecked = settings.StartMinimized;
        KeepExports.IsChecked = settings.SaveDiscordExports;
        InitializeStorage(settings);
        DiscordBox.Text = settings.DiscordMegabytes.ToString(CultureInfo.InvariantCulture);
        _committedHotkey = settings.Hotkey;
        HotkeyBox.Text = settings.Hotkey;
        _games.AddRange(settings.WatchedProcesses);
        RenderGames();
        GameVolumeBox.Value = settings.GameVolume;
        MicBox.IsChecked = settings.Microphone;
        MicDeviceBox.Items.Add("Default");
        foreach (var name in microphones ?? [])
            MicDeviceBox.Items.Add(name);
        MicDeviceBox.SelectedItem = string.IsNullOrWhiteSpace(settings.MicrophoneDevice) ? "Default" : settings.MicrophoneDevice;
        if (MicDeviceBox.SelectedItem == null)
        {
            MicDeviceBox.Items.Add(settings.MicrophoneDevice);
            MicDeviceBox.SelectedItem = settings.MicrophoneDevice;
        }
        MicVolumeBox.Value = settings.MicrophoneVolume;
        MicMuteBox.IsChecked = settings.MicrophoneMuted;
        DiscordTrackBox.IsChecked = settings.RecordDiscord;
        DiscordVolumeBox.Value = settings.DiscordVolume;
        DiscordMuteBox.IsChecked = settings.DiscordMuted;
        ApplyMicMute();
        ApplyDiscordMute();
        DeathBox.IsChecked = settings.AutoClipOnDeath;
        PostRollBox.Text = settings.DeathPostRollSeconds.ToString(CultureInfo.InvariantCulture);
        LogBox.Text = string.Join(Environment.NewLine, settings.ClientLogs);
        if (checkUpdates == null)
            UpdateButton.Visibility = Visibility.Collapsed;
        UpdateEstimate();
        TrackChanges();
    }

    internal event Action? SnoozeUpdate;

    private void OnSnoozeUpdate(object sender, RoutedEventArgs e) => SnoozeUpdate?.Invoke();

    internal void SetUpdateStatus(string message, bool busy = false, bool error = false)
    {
        UpdateButton.IsEnabled = ViewUpdateButton.IsEnabled = LaterButton.IsEnabled = !busy;
        UpdateStatus.Text = message;
        UpdateStatus.Foreground = error ? Brushes.SandyBrown : busy ? Brushes.Silver : Brushes.LightGreen;
        UpdateStatus.Visibility = message.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
    }

    internal void SetUpdate(UpdateReminder? reminder)
    {
        SetUpdateStatus("");
        UpdateButton.Visibility = reminder == null && _checkUpdates != null ? Visibility.Visible : Visibility.Collapsed;
        UpdateBanner.Visibility = reminder == null ? Visibility.Collapsed : Visibility.Visible;
        if (reminder == null) return;
        UpdateVersion.Text = "v" + reminder.Version;
        UpdateSummary.Text = reminder.Summary;
        UpdateSummary.Visibility = string.IsNullOrWhiteSpace(reminder.Summary) ? Visibility.Collapsed : Visibility.Visible;
    }

    private void OnCheckUpdates(object sender, RoutedEventArgs e) => _checkUpdates?.Invoke();

    private void OnCaptureBorderSettings(object sender, RoutedEventArgs e)
    {
        try
        {
            Process.Start(new ProcessStartInfo("ms-settings:privacy-graphicscapturewithoutborder") { UseShellExecute = true });
        }
        catch (System.ComponentModel.Win32Exception)
        {
            AppDialog.ShowMessage(this, "Open Windows Settings > Privacy & security > Screenshot borders.",
                "Screenshot borders");
        }
    }

    private void OnResolution(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string tag })
            _resolution = tag;
        MarkChoices();
        UpdateEstimate();
    }

    private void OnFrameRate(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Content: string label })
            _frameRate = Parse(label, 60);
        MarkChoices();
        UpdateEstimate();
    }

    private void OnQuality(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Content: string label })
            _quality = label;
        MarkChoices();
        UpdateEstimate();
    }

    private void OnCodec(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Content: string label })
            _codec = label;
        MarkChoices();
        UpdateEstimate();
    }

    private void MarkChoices()
    {
        RefreshSaveState();
        Mark(Res720, _resolution == "720p");
        Mark(Res1080, _resolution == "1080p");
        Mark(Res1440, _resolution == "1440p");
        Mark(Res2160, _resolution == "2160p");
        Mark(ResNative, _resolution == "Native");
        Mark(Fps30, _frameRate == 30);
        Mark(Fps60, _frameRate == 60);
        Mark(Fps120, _frameRate == 120);
        Mark(QualLow, _quality == "Low");
        Mark(QualMed, _quality == "Medium");
        Mark(QualHigh, _quality == "High");
        Mark(CodecH264, _codec == "H.264");
        Mark(CodecAv1, _codec == "AV1");
    }

    private static void Mark(Button button, bool on)
    {
        button.Background = on ? new SolidColorBrush(Color.FromRgb(0xD7, 0xA1, 0x5F)) : new SolidColorBrush(Color.FromRgb(0x35, 0x35, 0x35));
        button.Foreground = on ? Brushes.Black : Brushes.White;
    }

    private void OnEstimate(object sender, System.Windows.Controls.TextChangedEventArgs e)
    {
        if (sender == BufferBox && ReplayGrace?.SelectedValue is int seconds &&
            int.TryParse(BufferBox.Text, out var limit) && limit is >= 30 and <= 300)
            SetGraceOptions(seconds);
        UpdateEstimate();
    }

    private void SetGraceOptions(int seconds)
    {
        var limit = Math.Clamp(Parse(BufferBox.Text, 300), 30, 300);
        ReplayGrace.DisplayMemberPath = "Label";
        ReplayGrace.SelectedValuePath = "Seconds";
        ReplayGrace.ItemsSource = ExitReplay.Options(limit).Append(Math.Min(seconds, limit)).Distinct().Order().Select(n => new
        {
            Seconds = n,
            Label = n switch
            {
                0 => "Off", 60 => "1 minute",
                _ when n % 60 == 0 => $"{n / 60} minutes",
                _ => $"{n} seconds"
            }
        }).ToArray();
        ReplayGrace.SelectedValue = Math.Min(seconds, limit);
    }

    private PixelSize CurrentScreen()
    {
        if (_pid != null && GameWindow.TryClient(Settings.WatchedProcesses, _pid(), out var game))
        {
            return PreviewDisplay.Estimate(this, game);
        }
        return PreviewDisplay.Estimate(this);
    }

    private void UpdateEstimate()
    {
        if (PictureSummary == null)
            return;
        var screen = CurrentScreen();
        var seconds = Parse(BufferBox.Text, 300);
        PictureSummary.Text = Bitrate.Picture(
            _quality, _codec, _resolution, _frameRate,
            screen.Width, screen.Height, seconds,
            CodecAv1.Visibility == Visibility.Visible, CaptureMethod.UseObs,
            1 + (MicBox.IsChecked == true && MicMuteBox.IsChecked != true ? 1 : 0)
              + (DiscordTrackBox.IsChecked == true && DiscordMuteBox.IsChecked != true ? 1 : 0));
    }

    private void OnBrowseFolder(object sender, RoutedEventArgs e)
    {
        var dialog = new Microsoft.Win32.OpenFolderDialog
        {
            Title = "Save clips to",
            InitialDirectory = Directory.Exists(SaveFolderBox.Text) ? SaveFolderBox.Text : "",
        };
        if (dialog.ShowDialog() == true)
        {
            SaveFolderBox.Text = dialog.FolderName;
            LoadLibrary();
        }
    }

    private void OnAddLog(object sender, RoutedEventArgs e)
    {
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Title = "Client.txt",
            Filter = "Client.txt|Client.txt|Text files|*.txt",
        };
        if (dialog.ShowDialog() != true)
            return;
        var lines = LogBox.Text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (lines.Contains(dialog.FileName, StringComparer.OrdinalIgnoreCase))
            return;
        LogBox.Text = string.Join(Environment.NewLine, lines.Append(dialog.FileName));
    }

    private void OnHotkeyClick(object sender, MouseButtonEventArgs e)
    {
        _listeningHotkey = true;
        HotkeyBox.Focus();
        e.Handled = true;
    }

    private void OnHotkeyFocus(object sender, KeyboardFocusChangedEventArgs e) => _listeningHotkey = true;

    private void OnHotkeyBlur(object sender, KeyboardFocusChangedEventArgs e)
    {
        HotkeyBox.Text = _committedHotkey;
        Validation.Text = "";
        _listeningHotkey = false;
    }

    private void OnPreviewKey(object sender, KeyEventArgs e)
    {
        if (!_listeningHotkey || !HotkeyBox.IsKeyboardFocused || e.Key == Key.Tab)
            return;
        e.Handled = true;
        if (e.Key == Key.Escape)
        {
            HotkeyBox.Text = _committedHotkey;
            _listeningHotkey = false;
            Validation.Text = "";
            SaveButton.Focus();
            return;
        }

        if (GlobalHotkey.TryCapture(e, out var gesture))
        {
            _committedHotkey = HotkeyBox.Text = gesture;
            RefreshSaveState();
            Validation.Text = "";
            SaveButton.Focus();
        }
        else if (!e.IsRepeat && e.Key is not (Key.LeftCtrl or Key.RightCtrl or Key.LeftShift or Key.RightShift or Key.LeftAlt or Key.RightAlt or Key.LWin or Key.RWin or Key.System))
            Validation.Text = "Try a shortcut with a modifier key, such as Ctrl + F9.";
    }

    private bool CheckNumber(TextBox box, TabItem page, int min, int max, string label)
    {
        if (int.TryParse(box.Text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var n) &&
            n >= min && n <= max) return true;
        page.IsSelected = true;
        box.Focus();
        box.SelectAll();
        box.BringIntoView();
        Validation.Text = $"{label} must be a whole number from {min} to {max}.";
        return false;
    }

    private void OnSave(object sender, RoutedEventArgs e) => SaveChanges();

    private bool SaveChanges()
    {
        if (CaptureMethod.IsInstalling || !Dirty) return false;
        if (!CheckNumber(BufferBox, RecordingPage, 30, 300, "Replay length in seconds") ||
            (DeathBox.IsChecked == true && !CheckNumber(PostRollBox, GamesPage, 0, 15, "Seconds after death")) ||
            !CheckNumber(DiscordBox, StoragePage, 1, 1024, "Discord limit in MB") ||
            (SizeRule.IsChecked == true && !CheckNumber(Limit, StoragePage, 1, 100000, "Storage limit in GB")) ||
            (AgeRule.IsChecked == true && !CheckNumber(Days, StoragePage, 1, 36500, "Clip age in days")) ||
            !TryGetRules(out var rules)) return false;
        var next = new AppSettings
        {
            SaveDiscordExports = KeepExports.IsChecked == true,
            ReducedPreview = ReducedPreviewBox.IsChecked == true,
            AutoOpenEditor = AutoOpenBox.IsChecked == true,
            StartMinimized = StartMinimizedBox.IsChecked == true,
            UseObs = CaptureMethod.UseObs,
            SaveFolder = SaveFolderBox.Text.Trim(),
            BufferSeconds = Parse(BufferBox.Text, 300),
            ReplayGraceSeconds = (int)(ReplayGrace.SelectedValue ?? 30),
            Resolution = _resolution,
            Quality = _quality,
            Codec = _codec,
            RecordMbps = Settings.RecordMbps,
            MonitorIndex = Settings.MonitorIndex,
            FrameRate = _frameRate,
            GameVolume = (int)GameVolumeBox.Value,
            Cleanup = rules,
            DiscordMegabytes = Parse(DiscordBox.Text, 20),
            Hotkey = _committedHotkey,
            WatchedProcesses = [.. _games],
            Microphone = MicBox.IsChecked == true,
            MicrophoneDevice = MicDeviceBox.SelectedItem as string == "Default" ? "" : MicDeviceBox.SelectedItem as string ?? "",
            MicrophoneVolume = (int)MicVolumeBox.Value,
            MicrophoneMuted = MicMuteBox.IsChecked == true,
            RecordDiscord = DiscordTrackBox.IsChecked == true,
            DiscordVolume = (int)DiscordVolumeBox.Value,
            DiscordMuted = DiscordMuteBox.IsChecked == true,
            AutoClipOnDeath = DeathBox.IsChecked == true,
            DeathPostRollSeconds = Parse(PostRollBox.Text, 10),
            ClientLogs = Lines(LogBox.Text),
            KnownInstalls = Settings.KnownInstalls,
            Reminder = Settings.Reminder,
            IgnoredUpdate = Settings.IgnoredUpdate,
            LastUpdateCheckUtc = Settings.LastUpdateCheckUtc,
        };
        SettingsStore.Normalize(next);
        if (next.AutoClipOnDeath && next.ClientLogs.Count == 0)
        {
            GamesPage.IsSelected = true;
            LogBox.Focus();
            LogBox.BringIntoView();
            Validation.Text = "Add a Client.txt game log under Games & Autoclips or turn off death clips.";
            return false;
        }
        if (!GlobalHotkey.TryParse(next.Hotkey, out _, out _))
        {
            Validation.Text = "Hotkey needs a modifier and a key, like Ctrl+Alt+F9.";
            return false;
        }

        var startup = StartupBox.IsChecked == true;
        try
        {
            if (startup != _startup) DesktopShortcut.Startup.SetStartup(startup);
            try { ApplySettings?.Invoke(next); }
            catch
            {
                if (startup != _startup) DesktopShortcut.Startup.SetStartup(_startup);
                throw;
            }
            _startup = startup;
        }
        catch (Exception ex)
        {
            Validation.Text = ex.Message;
            return false;
        }
        Settings = next;
        MarkSaved();
        return true;
    }

    private void OnMicMute(object sender, RoutedEventArgs e) => ApplyMicMute();

    private void OnDiscordMute(object sender, RoutedEventArgs e) => ApplyDiscordMute();

    private void AudioChanged(object sender, RoutedEventArgs e)
    {
        if (!_ready) return;
        ApplyMicMute();
        ApplyDiscordMute();
    }

    private static void SetAudioControls(FrameworkElement controls, bool enabled)
    {
        controls.IsEnabled = enabled;
        controls.Opacity = enabled || SystemParameters.HighContrast ? 1 : 0.45;
    }

    private void ApplyMicMute()
    {
        var enabled = MicBox.IsChecked == true;
        MicMuteBox.IsEnabled = enabled;
        SetAudioControls(MicControls, enabled && MicMuteBox.IsChecked != true);
    }

    private void ApplyDiscordMute()
    {
        var enabled = DiscordTrackBox.IsChecked == true;
        DiscordMuteBox.IsEnabled = enabled;
        SetAudioControls(DiscordControls, enabled && DiscordMuteBox.IsChecked != true);
    }

    private static int Parse(string text, int fallback) =>
        int.TryParse(text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var value) ? value : fallback;

    private static List<string> Lines(string text) =>
        text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
}
