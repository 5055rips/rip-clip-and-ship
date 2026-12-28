using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using RipClipShip.Hotkey;

namespace RipClipShip.Ui;

public partial class SetupWindow : ToolWindow
{
    private readonly AppSettings _source;
    private readonly Func<uint>? _capturePid;
    private readonly List<GameRow> _games = [];
    private readonly List<StackPanel> _pages;
    private int _step;
    private bool _listeningHotkey;
    private string _committedHotkey = "";
    private string _resolution;
    private string _quality;
    private string _codec;
    private int _frameRate;

    public AppSettings Settings { get; private set; }

    public SetupWindow(AppSettings settings, string encoderLine, IReadOnlyList<string>? microphones, bool suggestInstalled, bool av1Available = false, Func<uint>? capturePid = null)
    {
        _source = settings;
        _capturePid = capturePid;
        Settings = settings;
        _resolution = settings.Resolution;
        _quality = settings.Quality;
        _codec = settings.Codec;
        _frameRate = settings.FrameRate;
        InitializeComponent();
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
        CaptureMethod.InstallingChanged += busy => NextButton.IsEnabled = !busy;
        Closed += (_, _) => CaptureMethod.CancelInstall();
        if (!av1Available)
        {
            CodecAv1.IsEnabled = false;
            if (_codec != "AV1") CodecAv1.Visibility = Visibility.Collapsed;
            else CodecAv1.ToolTip = "AV1 is saved. Recording uses H.264 while AV1 is unavailable.";
        }
        _pages = [PageHotkey, PageGames, PagePicture, PageSound, PageClips];
        EncoderText.Text = encoderLine;
        _committedHotkey = settings.Hotkey;
        HotkeyBox.Text = settings.Hotkey;
        BuildGames(suggestInstalled);
        BufferBox.Text = settings.BufferSeconds.ToString(CultureInfo.InvariantCulture);
        GameVolumeBox.Text = settings.GameVolume.ToString(CultureInfo.InvariantCulture);
        MicBox.IsChecked = settings.Microphone;
        MicDeviceBox.Items.Add("Default");
        foreach (var name in microphones ?? [])
            MicDeviceBox.Items.Add(name);
        var device = string.IsNullOrWhiteSpace(settings.MicrophoneDevice) ? "Default" : settings.MicrophoneDevice;
        if (!MicDeviceBox.Items.Contains(device))
            MicDeviceBox.Items.Add(device);
        MicDeviceBox.SelectedItem = device;
        MicVolumeBox.Text = settings.MicrophoneVolume.ToString(CultureInfo.InvariantCulture);
        MicMuteBox.IsChecked = settings.MicrophoneMuted;
        DiscordTrackBox.IsChecked = settings.RecordDiscord;
        DiscordVolumeBox.Text = settings.DiscordVolume.ToString(CultureInfo.InvariantCulture);
        DiscordMuteBox.IsChecked = settings.DiscordMuted;
        ApplyMicMute();
        ApplyDiscordMute();
        SaveFolderBox.Text = settings.SaveFolder;
        DiscordBox.Text = settings.DiscordMegabytes.ToString(CultureInfo.InvariantCulture);
        DeathBox.IsChecked = settings.AutoClipOnDeath;
        PostRollBox.Text = settings.DeathPostRollSeconds.ToString(CultureInfo.InvariantCulture);
        MarkChoices();
        ShowStep();
    }

    private void BuildGames(bool suggestInstalled)
    {
        var known = new HashSet<string>(InstalledGames.ExeNames, StringComparer.OrdinalIgnoreCase);
        var foundGames = InstalledGames.FindAll().ToList();
        foreach (var log in _source.ClientLogs)
        {
            var folder = InstallFolderFromLog(log);
            if (string.IsNullOrWhiteSpace(folder))
                continue;
            if (foundGames.Any(game => game.InstallFolder.Equals(folder, StringComparison.OrdinalIgnoreCase)))
                continue;
            var title = folder.Contains("Path of Exile 2", StringComparison.OrdinalIgnoreCase) ? "Path of Exile 2" : "Path of Exile";
            foundGames.Add(InstalledGames.Describe(title, folder));
        }

        foreach (var game in foundGames)
        {
            var check = suggestInstalled
                ? game.Installed && game.Processes.Count > 0
                : game.Processes.Any(name => _source.WatchedProcesses.Contains(name, StringComparer.OrdinalIgnoreCase));
            var row = new GameRow(game, check);
            _games.Add(row);
            GameList.Children.Add(row.Panel);
        }

        var extra = _source.WatchedProcesses.Where(name => !known.Contains(name));
        if (!suggestInstalled)
            ExtraProcessBox.Text = string.Join(Environment.NewLine, extra);
    }

    private static string? InstallFolderFromLog(string log)
    {
        var logs = Path.GetDirectoryName(log);
        if (logs == null || !logs.EndsWith("logs", StringComparison.OrdinalIgnoreCase))
            return null;
        return Path.GetDirectoryName(logs);
    }

    private void ShowStep()
    {
        var titles = new[] { "Capture and shortcut", "Games", "Picture", "Sound", "Clips" };
        var hints = new[]
        {
            "The shortcut saves a clip and opens the editor.",
            "Recording keeps going while the game is open, even if you minimize it or use another window. The picture stays that game window. The program name is enough, on any drive.",
            "Native keeps the game window’s resolution. Lower settings preserve its shape, including ultrawide.",
            "The microphone and Discord stay off unless you turn them on.",
            "Clips stay in this folder. Nothing is uploaded.",
        };
        StepTitle.Text = titles[_step];
        StepHint.Text = hints[_step];
        for (var i = 0; i < _pages.Count; i++)
            _pages[i].Visibility = i == _step ? Visibility.Visible : Visibility.Collapsed;
        BackButton.Visibility = _step == 0 ? Visibility.Collapsed : Visibility.Visible;
        NextButton.Content = _step == _pages.Count - 1 ? "Finish" : "Next";
        if (_step == 2)
            UpdateEstimate();
    }

    private void OnBack(object sender, RoutedEventArgs e)
    {
        if (_step == 0)
            return;
        _step--;
        ShowStep();
    }

    private void OnNext(object sender, RoutedEventArgs e)
    {
        if (CaptureMethod.IsInstalling || !TryLeave())
            return;
        if (_step < _pages.Count - 1)
        {
            _step++;
            ShowStep();
            return;
        }

        Settings = Collect();
        DialogResult = true;
    }

    private bool TryLeave()
    {
        if (_step == 0 && !GlobalHotkey.TryParse(_committedHotkey, out _, out _))
        {
            StepHint.Text = "Click the box, press a shortcut, then click Set.";
            HotkeyBox.Focus();
            return false;
        }

        if (_step != 1)
            return true;
        var processes = SelectedProcesses();
        if (processes.Count == 0)
        {
            StepHint.Text = "Pick a game, or type the program name of another game. Recording needs at least one.";
            return false;
        }

        if (DeathBox.IsChecked == true && SelectedLogs().Count == 0)
        {
            StepHint.Text = "Death clips need a Client.txt. Browse to the game folder, or turn the death clip off.";
            return false;
        }

        return true;
    }

    private List<string> SelectedProcesses()
    {
        var names = new List<string>();
        foreach (var row in _games)
        {
            if (row.Include.IsChecked == true)
                names.AddRange(row.Game.Processes);
        }

        names.AddRange(ExtraProcessBox.Text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
        return names.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    private List<string> SelectedLogs()
    {
        return _games
            .Where(row => row.Include.IsChecked == true && !string.IsNullOrWhiteSpace(row.Log.Text))
            .Select(row => row.Log.Text.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    private AppSettings Collect()
    {
        return new AppSettings
        {
            SaveDiscordExports = _source.SaveDiscordExports,
            ReducedPreview = _source.ReducedPreview,
            AutoOpenEditor = _source.AutoOpenEditor,
            StartMinimized = _source.StartMinimized,
            // Existing cleanup consent only applies to the original folder.
            Cleanup = _source.SaveFolder == SaveFolderBox.Text.Trim() ? _source.Cleanup : new CleanupRules(),
            UseObs = CaptureMethod.UseObs,
            SaveFolder = SaveFolderBox.Text.Trim(),
            BufferSeconds = Parse(BufferBox.Text, 300),
            ReplayGraceSeconds = Math.Min(_source.ReplayGraceSeconds, Parse(BufferBox.Text, 300)),
            Resolution = _resolution,
            Quality = _quality,
            Codec = _codec,
            RecordMbps = _source.RecordMbps,
            FrameRate = _frameRate,
            GameVolume = Parse(GameVolumeBox.Text, 100),
            MonitorIndex = _source.MonitorIndex,
            DiscordMegabytes = Parse(DiscordBox.Text, 20),
            Hotkey = _committedHotkey,
            WatchedProcesses = SelectedProcesses(),
            Microphone = MicBox.IsChecked == true,
            MicrophoneDevice = MicDeviceBox.SelectedItem as string == "Default" ? "" : MicDeviceBox.SelectedItem as string ?? "",
            MicrophoneVolume = Parse(MicVolumeBox.Text, 100),
            MicrophoneMuted = MicMuteBox.IsChecked == true,
            RecordDiscord = DiscordTrackBox.IsChecked == true,
            DiscordVolume = Parse(DiscordVolumeBox.Text, 100),
            DiscordMuted = DiscordMuteBox.IsChecked == true,
            AutoClipOnDeath = DeathBox.IsChecked == true,
            DeathPostRollSeconds = Parse(PostRollBox.Text, 10),
            ClientLogs = SelectedLogs(),
            KnownInstalls = _source.KnownInstalls
                .Concat(_games.Select(row => row.Game.InstallFolder))
                .Where(folder => !string.IsNullOrWhiteSpace(folder))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList(),
            Reminder = _source.Reminder,
            IgnoredUpdate = _source.IgnoredUpdate,
            LastUpdateCheckUtc = _source.LastUpdateCheckUtc,
        };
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

    private void OnEstimate(object sender, TextChangedEventArgs e) => UpdateEstimate();

    private void UpdateEstimate()
    {
        if (PictureSummary == null)
            return;
        var pid = _capturePid?.Invoke() ?? 0;
        var screen = PreviewDisplay.Estimate(this,
            pid != 0 && GameWindow.TryClient(_source.WatchedProcesses, pid, out var game) ? game : null);
        var seconds = BufferBox == null ? 300 : Parse(BufferBox.Text, 300);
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
            SaveFolderBox.Text = dialog.FolderName;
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
            StepHint.Text = "Use a modifier and a key, like Ctrl+Alt+F9, then click Set.";
            HotkeyBox.Focus();
            return;
        }

        _committedHotkey = text;
        HotkeyBox.Text = text;
        _listeningHotkey = false;
        StepHint.Text = "The shortcut saves a clip and opens the editor.";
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

    private static int Parse(string text, int fallback) =>
        int.TryParse(text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var value) ? value : fallback;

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

    private sealed class GameRow
    {
        public CheckBox Include { get; }
        public TextBox Log { get; }
        public StackPanel Panel { get; }
        public GameCandidate Game { get; private set; }
        private readonly TextBlock _status;
        private readonly TextBlock _processes;

        public GameRow(GameCandidate game, bool check)
        {
            Game = game;
            Include = new CheckBox { Content = game.Label, IsChecked = check, FontSize = 15, Margin = new Thickness(0, 0, 0, 2) };
            _status = new TextBlock { TextWrapping = TextWrapping.Wrap, Foreground = new SolidColorBrush(Color.FromRgb(0x9A, 0x9A, 0x9A)), Margin = new Thickness(0, 0, 0, 2) };
            _processes = new TextBlock { TextWrapping = TextWrapping.Wrap, Foreground = new SolidColorBrush(Color.FromRgb(0x9A, 0x9A, 0x9A)), Margin = new Thickness(0, 0, 0, 8) };
            Log = new TextBox { Margin = new Thickness(0), Height = 36 };
            var browse = new Button { Content = "Browse", Margin = new Thickness(8, 0, 0, 0), Height = 36, MinWidth = 84, VerticalAlignment = VerticalAlignment.Center };
            browse.Click += (_, _) => Browse();
            var logRow = new Grid { Margin = new Thickness(0, 0, 0, 4) };
            logRow.ColumnDefinitions.Add(new ColumnDefinition());
            logRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            Grid.SetColumn(browse, 1);
            logRow.Children.Add(Log);
            logRow.Children.Add(browse);
            Panel = new StackPanel { Margin = new Thickness(0, 0, 0, 16) };
            Panel.Children.Add(Include);
            Panel.Children.Add(_status);
            Panel.Children.Add(_processes);
            Panel.Children.Add(logRow);
            Show(game);
        }

        private void Browse()
        {
            var dialog = new Microsoft.Win32.OpenFolderDialog { Title = Game.Title };
            if (Directory.Exists(Game.InstallFolder))
                dialog.InitialDirectory = Game.InstallFolder;
            if (dialog.ShowDialog() != true)
                return;
            Show(InstalledGames.Describe(Game.Title, dialog.FolderName));
            Include.IsChecked = true;
        }

        private void Show(GameCandidate game)
        {
            Game = game;
            Include.Content = game.Label;
            Log.Text = game.ClientLog;
            _status.Text = game.Installed ? game.InstallFolder : "Not installed. Browse to the folder if it is somewhere else.";
            _processes.Text = game.Processes.Count == 0
                ? "No game exe in that folder yet."
                : string.Join(", ", game.Processes);
        }
    }
}
