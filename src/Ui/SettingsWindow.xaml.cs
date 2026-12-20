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
        CaptureStatusText.Text = status;
        RecordingDot.Visibility = recording ? Visibility.Visible : Visibility.Collapsed;
    }

    private void OnCopyCapture(object sender, RoutedEventArgs e)
    {
        // Explicit allowlist. OBS logs can contain credentials and personal paths.
        var report = string.Join(Environment.NewLine,
            $"Rip Clip & Ship {StackInfo.Version}", $"Windows build {Environment.OSVersion.Version.Build}",
            ObsPortable.Status.Message,
            $"Saved preference: {(Settings.UseObs ? "Game Capture" : "Window Capture")}",
            $"Current status: {CaptureStatusText.Text}");
        try
        {
            System.Windows.Clipboard.SetText(report);
            System.Windows.MessageBox.Show(this, "Copied to the clipboard.\n\n" + report, "Capture diagnostics");
        }
        catch (System.Runtime.InteropServices.ExternalException)
        {
            System.Windows.MessageBox.Show(this, "Clipboard busy. Please try again.", "Capture diagnostics");
        }
    }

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
            System.Windows.MessageBox.Show(this, ex.Message, "Desktop shortcut");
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
        CaptureMethod.InstallingChanged += busy => SaveButton.IsEnabled = !busy;
        Closed += (_, _) => CaptureMethod.CancelInstall();
        EncoderText.Text = encoderLine;
        SaveFolderBox.Text = settings.SaveFolder;
        BufferBox.Text = settings.BufferSeconds.ToString(CultureInfo.InvariantCulture);
        _resolution = settings.Resolution;
        _quality = settings.Quality;
        _codec = av1Available && settings.Codec == "AV1" ? "AV1" : "H.264";
        _frameRate = settings.FrameRate;
        if (!av1Available)
            CodecAv1.Visibility = Visibility.Collapsed;
        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000))
            CaptureBorderHelp.Visibility = Visibility.Collapsed;

        MarkChoices();
        MonitorBox.Text = settings.MonitorIndex.ToString(CultureInfo.InvariantCulture);
        DiscordBox.Text = settings.DiscordMegabytes.ToString(CultureInfo.InvariantCulture);
        _committedHotkey = settings.Hotkey;
        HotkeyBox.Text = settings.Hotkey;
        ProcessBox.Text = string.Join(Environment.NewLine, settings.WatchedProcesses);
        GameVolumeBox.Text = settings.GameVolume.ToString(CultureInfo.InvariantCulture);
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
        MicVolumeBox.Text = settings.MicrophoneVolume.ToString(CultureInfo.InvariantCulture);
        MicMuteBox.IsChecked = settings.MicrophoneMuted;
        DiscordTrackBox.IsChecked = settings.RecordDiscord;
        DiscordVolumeBox.Text = settings.DiscordVolume.ToString(CultureInfo.InvariantCulture);
        DiscordMuteBox.IsChecked = settings.DiscordMuted;
        ApplyMicMute();
        ApplyDiscordMute();
        DeathBox.IsChecked = settings.AutoClipOnDeath;
        PostRollBox.Text = settings.DeathPostRollSeconds.ToString(CultureInfo.InvariantCulture);
        LogBox.Text = string.Join(Environment.NewLine, settings.ClientLogs);
        if (checkUpdates == null)
            UpdateButton.Visibility = Visibility.Collapsed;
        UpdateEstimate();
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
            System.Windows.MessageBox.Show(this, "Open Windows Settings > Privacy & security > Screenshot borders.",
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
        button.Background = on ? new SolidColorBrush(Color.FromRgb(0xD7, 0xA1, 0x5F)) : new SolidColorBrush(Color.FromRgb(0x23, 0x23, 0x23));
        button.Foreground = on ? Brushes.Black : Brushes.White;
    }

    private void OnEstimate(object sender, System.Windows.Controls.TextChangedEventArgs e) => UpdateEstimate();

    private PixelSize CurrentScreen()
    {
        var index = 0;
        if (MonitorBox != null)
            int.TryParse(MonitorBox.Text, NumberStyles.Integer, CultureInfo.InvariantCulture, out index);
        return FrameSize.Screen(index);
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
            CodecAv1.Visibility == Visibility.Visible);
    }

    private void OnBrowseFolder(object sender, RoutedEventArgs e)
    {
        var dialog = new Microsoft.Win32.OpenFolderDialog
        {
            Title = "Save clips to",
            InitialDirectory = Directory.Exists(SaveFolderBox.Text) ? SaveFolderBox.Text : "",
        };
        if (dialog.ShowDialog() == true)
            SaveFolderBox.Text = dialog.FolderName;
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
        HotkeyBox.Focus();
        e.Handled = true;
    }

    private void OnHotkeyFocus(object sender, KeyboardFocusChangedEventArgs e) => _listeningHotkey = true;

    private void OnHotkeyBlur(object sender, KeyboardFocusChangedEventArgs e)
    {
        if (e.NewFocus == HotkeyButton)
            return;
        HotkeyBox.Text = _committedHotkey;
        _listeningHotkey = false;
    }

    private void OnSetHotkey(object sender, RoutedEventArgs e)
    {
        var text = HotkeyBox.Text.Trim();
        if (!GlobalHotkey.TryParse(text, out _, out _))
        {
            EncoderText.Text = "Use a modifier and a key, like Ctrl+Alt+F9, then click Set.";
            HotkeyBox.Focus();
            return;
        }

        _committedHotkey = text;
        HotkeyBox.Text = text;
        _listeningHotkey = false;
    }

    private void OnPreviewKey(object sender, KeyEventArgs e)
    {
        if (!_listeningHotkey || !HotkeyBox.IsKeyboardFocused)
            return;
        e.Handled = true;
        if (e.Key == Key.Escape)
        {
            HotkeyBox.Text = _committedHotkey;
            _listeningHotkey = false;
            return;
        }

        if (GlobalHotkey.TryCapture(e, out var gesture))
            HotkeyBox.Text = gesture;
    }

    private void OnSave(object sender, RoutedEventArgs e)
    {
        if (CaptureMethod.IsInstalling)
            return;
        var next = new AppSettings
        {
            UseObs = CaptureMethod.UseObs,
            SaveFolder = SaveFolderBox.Text.Trim(),
            BufferSeconds = Parse(BufferBox.Text, 300),
            Resolution = _resolution,
            Quality = _quality,
            Codec = _codec,
            RecordMbps = Settings.RecordMbps,
            FrameRate = _frameRate,
            GameVolume = Parse(GameVolumeBox.Text, 100),
            MonitorIndex = Parse(MonitorBox.Text, 0),
            DiscordMegabytes = Parse(DiscordBox.Text, 20),
            Hotkey = _committedHotkey,
            WatchedProcesses = Lines(ProcessBox.Text),
            Microphone = MicBox.IsChecked == true,
            MicrophoneDevice = MicDeviceBox.SelectedItem as string == "Default" ? "" : MicDeviceBox.SelectedItem as string ?? "",
            MicrophoneVolume = Parse(MicVolumeBox.Text, 100),
            MicrophoneMuted = MicMuteBox.IsChecked == true,
            RecordDiscord = DiscordTrackBox.IsChecked == true,
            DiscordVolume = Parse(DiscordVolumeBox.Text, 100),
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
            EncoderText.Text = "Add a Client.txt game log under Advanced or turn off death clips.";
            return;
        }
        if (!GlobalHotkey.TryParse(next.Hotkey, out _, out _))
        {
            EncoderText.Text = "Hotkey needs a modifier and a key, like Ctrl+Alt+F9.";
            return;
        }

        Settings = next;
        DialogResult = true;
    }

    private void OnMicMute(object sender, RoutedEventArgs e) => ApplyMicMute();

    private void OnDiscordMute(object sender, RoutedEventArgs e) => ApplyDiscordMute();

    private void ApplyMicMute()
    {
        var on = MicMuteBox.IsChecked != true;
        MicBox.IsEnabled = on;
        MicDeviceBox.IsEnabled = on;
        MicVolumeBox.IsEnabled = on;
    }

    private void ApplyDiscordMute()
    {
        var on = DiscordMuteBox.IsChecked != true;
        DiscordTrackBox.IsEnabled = on;
        DiscordVolumeBox.IsEnabled = on;
    }

    private static int Parse(string text, int fallback) =>
        int.TryParse(text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var value) ? value : fallback;

    private static List<string> Lines(string text) =>
        text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
}
