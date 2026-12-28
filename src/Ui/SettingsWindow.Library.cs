using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Orientation = System.Windows.Controls.Orientation;
using HorizontalAlignment = System.Windows.HorizontalAlignment;
using VerticalAlignment = System.Windows.VerticalAlignment;
using Image = System.Windows.Controls.Image;

namespace RipClipShip.Ui;

public partial class SettingsWindow
{
    private readonly List<string> _games = [];
    private readonly HashSet<string> _selected = [];
    private LibraryClip[] _library = [], _filtered = [];
    private ILookup<DateTime, LibraryClip>? _days;
    private int _shown;
    private string _ffmpeg = "";
    private Func<uint>? _pid;
    internal Action<string>? RemovedClip { get; set; }
    private Action<LibraryClip>? _edit;
    private CancellationTokenSource _cards = new();
    private readonly SemaphoreSlim _scrub = new(1);
    private bool _ready, _binding, _closed;
    private int _scan;
    private DriveSpace? _drive;
    private static string DriveSize(long bytes) => bytes >= 1L << 40
        ? $"{bytes / (double)(1L << 40):0.##} TB" : Size(bytes);

    private string _folder = "";
    private static string Size(long bytes) => ClipStorage.DisplaySize(bytes);

    internal void ConfigureLibrary(string ffmpeg, Func<uint> pid, Action<LibraryClip> edit)
    {
        _ffmpeg = ffmpeg;
        _pid = pid;
        _edit = edit;
        UpdateEstimate();
    }

    private void AddGame(object sender, RoutedEventArgs e)
    {
        var picker = new Microsoft.Win32.OpenFileDialog
        {
            Title = "Add games", Filter = "Game executables (*.exe)|*.exe", Multiselect = true
        };
        if (picker.ShowDialog(this) != true) return;
        foreach (var name in picker.SafeFileNames)
            if (name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) &&
                !_games.Contains(name, StringComparer.OrdinalIgnoreCase)) _games.Add(name);
        RenderGames();
    }

    private void RenderGames()
    {
        RefreshSaveState();
        GameRows.Children.Clear();
        foreach (var name in _games)
        {
            var row = new DockPanel { Margin = new Thickness(0, 8, 0, 0) };
            var remove = new Button { Content = "Remove", ToolTip = "Stop recording " + name };
            remove.Click += (_, _) => { _games.Remove(name); RenderGames(); };
            DockPanel.SetDock(remove, Dock.Right);
            row.Children.Add(remove);
            row.Children.Add(new TextBlock { Text = name, TextTrimming = TextTrimming.CharacterEllipsis, ToolTip = name, Margin = new Thickness(0,0,12,0), VerticalAlignment = VerticalAlignment.Center });
            GameRows.Children.Add(row);
        }
    }

    private void InitializeStorage(AppSettings settings)
    {
        var rules = settings.Cleanup;
        Limit.Text = rules.Gigabytes.ToString();
        Days.Text = rules.Days.ToString();
        SizeRule.IsChecked = rules.LimitSize;
        AgeRule.IsChecked = rules.LimitAge;
        SaveFolderBox.LostKeyboardFocus += (_, _) => { if (StoragePage.IsSelected && _folder != SaveFolderBox.Text.Trim()) LoadLibrary(); };
        Closed += (_, _) => { _closed = true; _cards.Cancel(); _cards.Dispose(); };
        Width = Math.Min(Width, SystemParameters.WorkArea.Width);
        Height = Math.Min(Height, SystemParameters.WorkArea.Height);
        _ready = true;
    }

    private CleanupRules Draft()
    {
        var gb = Parse(Limit.Text, 0);
        var days = Parse(Days.Text, 0);
        if (SizeRule.IsChecked != true && (gb < 1 || gb > 100000)) gb = Settings.Cleanup.Gigabytes;
        if (AgeRule.IsChecked != true && (days < 1 || days > 36500)) days = Settings.Cleanup.Days;
        return new(SizeRule.IsChecked == true, gb, AgeRule.IsChecked == true, days);
    }

    private bool TryGetRules(out CleanupRules rules)
    {
        rules = Draft();
        if (!rules.Valid)
        {
            StoragePage.IsSelected = true;
            Validation.Text = "Enter 1–100000 GB and 1–36500 days.";
            return false;
        }
        var folder = SaveFolderBox.Text.Trim();
        if (folder.Length == 0 || !Path.IsPathFullyQualified(folder))
        {
            StoragePage.IsSelected = true;
            SaveFolderBox.Focus();
            Validation.Text = "Choose a full save folder path in Storage & Sharing.";
            return false;
        }
        if (!rules.Enabled) return true;
        var previous = Settings.Cleanup;
        if (rules == (previous with { StartUtc = null }) && previous.StartUtc != null && folder == Settings.SaveFolder)
        {
            rules = previous;
            return true;
        }
        rules = rules with { StartUtc = DateTime.UtcNow.AddDays(1) };
        return true;
    }

    private void Navigate(object sender, RoutedEventArgs e)
    {

        Pages.SelectedItem = FindName((string)((Button)sender).Tag);
    }

    private void PageChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_ready || e.Source != Pages) return;
        SaveButton.Visibility = LibraryPage.IsSelected ? Visibility.Collapsed : Visibility.Visible;
        if (LibraryPage.IsSelected) SavedNotice.Visibility = Visibility.Collapsed;
        else (LibraryPage.Content as EditorWindow)?.LeavePage();
        if (!ClipsPage.IsSelected) ClipsPage.Visibility = Visibility.Collapsed;
        _scan++;
        Validation.Text = "";
        _cards.Cancel();
        Tiles.Children.Clear();
        if (ClipsPage.IsSelected && _folder == SaveFolderBox.Text.Trim()) Filter();
        else if (ClipsPage.IsSelected || StoragePage.IsSelected) LoadLibrary();
        else if (RecordingPage.IsSelected) UpdateEstimate();
    }

    private void SetLimit(object sender, RoutedEventArgs e) => Limit.Text = (string)((Button)sender).Tag;
    private void RulesChanged(object sender, RoutedEventArgs e) { if (_ready) UpdateStorage(); }
    private void Reload(object sender, RoutedEventArgs e) => LoadLibrary();

    private async void LoadLibrary()
    {
        int id = ++_scan;
        var folder = SaveFolderBox.Text.Trim();
        _selected.Clear();
        _library = _filtered = [];
        _days = null;
        _shown = 0;
        SelectionSummary();
        More.Visibility = Visibility.Collapsed;
        Tiles.Children.Clear();
        _cards.Cancel();
        LibrarySummary.Text = "";
        LibraryMessage.Text = Usage.Text = "Reading clips…";
        _drive = null;
        Legend.Visibility = DriveSummary.Visibility = LimitMeter.Visibility = Visibility.Collapsed;
        RecordingsSize.Text = ProtectedSize.Text = LimitSummary.Text = Warning.Text = "";
        Review.IsEnabled = false;
        try
        {
            var (clips, drive) = await Task.Run(() => (ClipStorage.Scan(folder), DriveSpace.Read(folder)));
            if (id != _scan || _closed) return;
            _drive = drive;
            _library = clips;
            _folder = folder;
            _binding = true;
            var game = Games.SelectedItem as string;
            Games.ItemsSource = new[] { "All games" }.Concat(clips.Select(c => c.Label.Game).Distinct().Order()).ToArray();
            Games.SelectedIndex = game != null && Games.Items.Contains(game) ? Games.Items.IndexOf(game) : 0;
            _binding = false;
            UpdateStorage();
            Review.IsEnabled = true;
            if (ClipsPage.IsSelected) Filter();
        }
        catch (Exception ex)
        {
            if (id != _scan) return;
            _library = _filtered = [];
        _days = null;
        _shown = 0;
            Usage.Text = LibraryMessage.Text = ex.Message;
        }
    }

    private void SetMeter(long total, long locked, long capacity, long used, bool drive)
    {
        // Keep the used/free boundary proportional. Give subpixel clip segments
        // a visible marker inside the used part, without rounding the byte labels.
        static void Segment(ColumnDefinition column, long bytes, bool marker = false)
        {
            column.MinWidth = marker && bytes > 0 ? 5 : 0;
            column.Width = new GridLength(bytes, GridUnitType.Star);
        }
        long other = Math.Max(0, used - total);
        long free = Math.Max(0, capacity - used);
        Segment(UsedColumn, used, total > 0);
        Segment(FreeColumn, free);
        Segment(RecordingColumn, total - locked, true);
        Segment(ProtectedColumn, locked, true);
        Segment(OtherColumn, other);
        OtherLegend.Visibility = drive ? Visibility.Visible : Visibility.Collapsed;
        OtherSize.Text = $"Other files   {DriveSize(other)}";
        FreeSize.Text = drive ? $"Free   {DriveSize(free)}" : $"Remaining   {Size(free)}";
        FreeLegend.Visibility = LimitMeter.Visibility = Visibility.Visible;
    }

    private void UpdateStorage()
    {
        var rules = Draft();
        foreach (var preset in Presets.Children.OfType<Button>())
            Mark(preset, (string)preset.Tag == Limit.Text);
        var (total, locked, managed) = ClipStorage.Usage(_library);
        var plan = rules.Plan(_library, DateTime.UtcNow);
        RecordingsSize.Text = $"Unprotected   {Size(total - locked)}";
        ProtectedSize.Text = $"Protected   {Size(locked)}";
        bool showLimit = rules.LimitSize && rules.Gigabytes > 0;
        Legend.Visibility = Visibility.Visible;
        FreeLegend.Visibility = OtherLegend.Visibility = Visibility.Collapsed;
        DriveSummary.Visibility = rules.LimitSize ? Visibility.Collapsed : Visibility.Visible;
        LimitMeter.Visibility = Visibility.Collapsed;
        Usage.Text = $"{Size(total)} in clips";
        if (showLimit)
        {
            Usage.Text = $"{Size(total)} of {rules.Gigabytes} GB used ({100d * total / rules.Capacity:0.#}%)";
            SetMeter(total, locked, rules.Capacity, total, false);
        }
        else if (!rules.LimitSize && _drive is { } drive)
        {
            var percent = ClipStorage.LimitPercent(drive.Used, drive.Capacity);
            if (total > 0)
                Usage.Text += $" ({(100d * total / drive.Capacity < 0.01 ? "<0.01" : (100d * total / drive.Capacity).ToString("0.###"))}% of drive)";
            DriveSummary.Text = $"Drive usage    {DriveSize(drive.Used)} of {DriveSize(drive.Capacity)} used ({percent:0.#}%)";
            SetMeter(total, locked, drive.Capacity, drive.Used, true);
        }
        else DriveSummary.Text = "Drive space unavailable";
        LimitSummary.Text = !rules.LimitSize ? "No storage limit" : !showLimit ? "Enter a valid limit" :
            managed < total ? $"{Size(managed)} eligible for the {rules.Gigabytes} GB cleanup rule" : "";
        LimitSummary.Visibility = LimitSummary.Text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        LimitHint.Visibility = rules.LimitSize ? Visibility.Visible : Visibility.Collapsed;
        RuleHint.Visibility = rules.Enabled ? Visibility.Visible : Visibility.Collapsed;
        LimitHint.Text = "When verified recordings exceed the limit, the oldest unprotected clips move to the Recycle Bin first.";
        RuleHint.Text = (rules.Enabled ? "New cleanup rules take effect after 24 hours. " : "") +
            (rules.LimitAge && rules.LimitSize ? $"Clips older than {rules.Days} days can be removed even below {rules.Gigabytes} GB." : "");
        var overLimit = rules.LimitSize && managed - plan.Sum(c => c.Bytes) > rules.Capacity;
        Warning.Text = overLimit ? "The limit cannot be met while keeping protected clips and the latest recording." : "";
        Warning.Visibility = overLimit ? Visibility.Visible : Visibility.Collapsed;
        Review.Visibility = rules.Enabled ? Visibility.Visible : Visibility.Collapsed;
        Review.Content = $"Review cleanup ({plan.Length})";
    }

    private void ReviewCleanup(object sender, RoutedEventArgs e)
    {
        Games.SelectedIndex = 0;
        Kinds.SelectedIndex = 5;
        ClipsPage.Visibility = Visibility.Visible;
        ClipsPage.IsSelected = true;
    }

    private void FilterChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_ready && !_binding && ClipsPage.IsSelected) Filter();
    }

    private void Filter()
    {
        _cards.Cancel();
        _cards.Dispose();
        _cards = new();
        _selected.Clear();
        Tiles.Children.Clear();
        var list = Kinds.SelectedIndex switch
        {
            1 => _library.Where(c => c.Label.Death),
            2 => _library.Where(c => !c.Label.Death && c.Managed),
            3 => _library.Where(c => c.Label.Protected),
            4 => _library.Where(c => !c.Label.Protected),
            5 => Draft().Plan(_library, DateTime.UtcNow),
            6 => _library.Where(c => c.IsDiscordExport),
            _ => _library.AsEnumerable()
        };
        if (Games.SelectedIndex > 0) list = list.Where(c => c.Label.Game == (string)Games.SelectedItem);
        _filtered = (SortOrder.SelectedIndex switch
        {
            1 => list.OrderBy(c => c.Modified),
            2 => list.OrderByDescending(c => c.Bytes),
            _ => list.OrderByDescending(c => c.Modified)
        }).ToArray();
        _shown = 0;
        _days = SortOrder.SelectedIndex == 2 ? null : _filtered.ToLookup(c => c.Modified.ToLocalTime().Date);
        LibrarySummary.Text = $"{_filtered.Length} {(_filtered.Length == 1 ? "clip" : "clips")}    •    {Size(_filtered.Sum(c => c.Bytes))}    •    {_filtered.Count(c => c.Label.Protected)} protected";
        LibraryMessage.Text = Kinds.SelectedIndex == 5 && _filtered.Length == 0 ? "No clips are eligible for cleanup." :
            Kinds.SelectedIndex == 5 ? "Preview of clips eligible under your selected rules. No files have been moved." :
            _filtered.Length == 0 ? "No matching clips." : "";
        SelectionSummary();
        AppendCards();
    }

    private void SelectionSummary()
    {
        AnalyzePicked.Visibility = _selected.Count == 1 ? Visibility.Visible : Visibility.Collapsed;
        SelectAll.IsEnabled = _filtered.Length != 0;
        ProtectPicked.IsEnabled = DeletePicked.IsEnabled = _selected.Count != 0 &&
            _filtered.Any(c => !c.Label.Protected && _selected.Contains(c.Key));
        foreach (var header in Tiles.Children.OfType<ClipDayHeader>()) header.Refresh();
        var bytes = _filtered.Where(c => _selected.Contains(c.Key)).Sum(c => c.Bytes);
        Picked.Text = _selected.Count == 0 ? "" : $"{_selected.Count} selected  ·  {Size(bytes)}";
        SelectAll.Content = _selected.Count == 0 ? "Select all" : "Clear selection";
    }

    private void SelectVisible(object sender, RoutedEventArgs e)
    {
        if (_selected.Count > 0) _selected.Clear();
        else _selected.UnionWith(_filtered.Select(c => c.Key));
        SyncSelection();
    }

    private void SyncSelection()
    {
        foreach (var tile in Tiles.Children.OfType<Border>())
            if (tile.Tag is CheckBox { Tag: string key } box) box.IsChecked = _selected.Contains(key);
        SelectionSummary();
    }

    private void ProtectSelection(object sender, RoutedEventArgs e) =>
        SetProtection(_filtered.Where(c => _selected.Contains(c.Key)), true);

    private void SetProtection(IEnumerable<LibraryClip> clips, bool value)
    {
        try
        {
            foreach (var clip in clips)
            {
                var current = LibraryClip.Read(clip.Path);
                if (current.Key != clip.Key) throw new IOException("Clip changed. Refresh and try again.");
                current.SetLabel(current.Label with { Protected = value });
            }
            LoadLibrary();
        }
        catch (Exception ex) { LibraryMessage.Text = ex.Message; }
    }

    private async void DeleteSelection(object sender, RoutedEventArgs e)
    {
        var batch = _filtered.Where(c => _selected.Contains(c.Key) && !c.Label.Protected).ToArray();
        if (batch.Length == 0) { LibraryMessage.Text = "Select unprotected clips first."; return; }
        if (!AppDialog.AskDelete(this, batch, _selected.Count - batch.Length)) return;
        IsEnabled = false;
        _cards.Cancel();
        try { await ClipStorage.RecycleAsync(batch, automatic: false); }
        catch (Exception ex) { if (!_closed) AppDialog.ShowMessage(this, ex.Message, "Unable to delete clips"); }
        finally
        {
            foreach (var clip in batch.Where(c => !File.Exists(c.Path))) RemovedClip?.Invoke(clip.Path);
            if (!_closed) { IsEnabled = true; LoadLibrary(); }
        }
    }

    private void MoreClips(object sender, RoutedEventArgs e) => AppendCards();

    private double CardWidth()
    {
        var width = Tiles.ActualWidth;
        if (width < 240) return 262;
        var columns = Math.Max(1, (int)(width / 246));
        return Math.Floor(width / columns) - 12;
    }

    private void ResizeLibrary(object sender, SizeChangedEventArgs e)
    {
        if (!e.WidthChanged) return;
        var width = CardWidth();
        foreach (var tile in Tiles.Children.OfType<Border>()) tile.Width = width;
        foreach (var header in Tiles.Children.OfType<ClipDayHeader>()) header.Width = Tiles.ActualWidth;
    }

    private void AppendCards()
    {
        foreach (var clip in _filtered.Skip(_shown).Take(24))
        {
            var day = clip.Modified.ToLocalTime().Date;
            if (_days != null && (_shown == 0 || _filtered[_shown - 1].Modified.ToLocalTime().Date != day))
            {
                var group = _days[day];
                var header = ClipDayHeader.Create(day, group.Select(c => c.Key).ToArray(),
                    group.Sum(c => c.Bytes), _selected, SyncSelection);
                header.Width = Tiles.ActualWidth;
                Tiles.Children.Add(header);
            }
            _shown++;
            var panel = new StackPanel();
            var check = new CheckBox { Tag = clip.Key, IsChecked = _selected.Contains(clip.Key), Content = new TextBlock { Text = clip.Label.Game, TextTrimming = TextTrimming.CharacterEllipsis },
                HorizontalContentAlignment = HorizontalAlignment.Stretch, ToolTip = clip.Label.Game, VerticalAlignment = VerticalAlignment.Center };
            check.Click += (_, _) =>
            {
                if (check.IsChecked == true) _selected.Add(clip.Key);
                else _selected.Remove(clip.Key);
                SelectionSummary();
            };
            var tile = new Border { Child = panel, Width = CardWidth(), Margin = new Thickness(0, 0, 12, 14),
                Background = (Brush)FindResource("Panel"), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(7),
                BorderBrush = (Brush)FindResource("Line"), Tag = check };
            var preview = new Grid { Height = 134, Background = Brushes.Black, Cursor = System.Windows.Input.Cursors.Hand };
            var image = new Image { Stretch = Stretch.UniformToFill };
            preview.Children.Add(image);
            var duration = new TextBlock { Text = "…", Background = Brushes.Black, Padding = new Thickness(4),
                HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Bottom };
            preview.Children.Add(duration);
            if (clip.IsDiscordExport || clip.Label.Death)
                preview.Children.Add(new TextBlock { Text = clip.IsDiscordExport ? "Discord export" : "Death Autoclip", Background = Brushes.Black,
                    Foreground = (Brush)FindResource("Accent"), HorizontalAlignment = HorizontalAlignment.Left,
                    VerticalAlignment = VerticalAlignment.Bottom, Padding = new Thickness(4) });
            preview.MouseLeftButtonUp += (_, _) =>
            {
                if (LibraryClip.Read(clip.Path).Key != clip.Key) { LoadLibrary(); return; }
                _edit?.Invoke(clip);
                if (!_closed) LoadLibrary();
            };
            panel.Children.Add(preview);
            var row = new DockPanel { Margin = new Thickness(9, 6, 6, 0) };
            var protect = new Button { Content = clip.Label.Protected ? "Unprotect" : "Protect",
                Padding = new Thickness(7, 4, 7, 4), FontSize = 12,
                Foreground = clip.Label.Protected ? (Brush)FindResource("Accent") : Brushes.White };
            protect.Click += (_, _) => SetProtection([clip], !clip.Label.Protected);
            DockPanel.SetDock(protect, Dock.Right);
            row.Children.Add(protect);
            row.Children.Add(check);
            panel.Children.Add(row);
            panel.Children.Add(new TextBlock { Text = Path.GetFileName(clip.Path), TextTrimming = TextTrimming.CharacterEllipsis,
                FontSize = 12, Margin = new Thickness(9, 2, 6, 0), ToolTip = clip.Path });
            panel.Children.Add(new TextBlock { Text = $"{clip.Modified.ToLocalTime():MMM d, yyyy  HH:mm}    •    {Size(clip.Bytes)}",
                Foreground = Brushes.Silver, FontSize = 13, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(9, 2, 6, 10), ToolTip = $"{clip.Bytes:N0} bytes" });
            Tiles.Children.Add(tile);
            LoadThumbnail(clip, preview, image, duration, _cards.Token);
        }
        More.Visibility = _shown < _filtered.Length ? Visibility.Visible : Visibility.Collapsed;
    }

    private async void LoadThumbnail(LibraryClip clip, Grid preview, Image image, TextBlock duration, CancellationToken token)
    {
        try
        {
            var data = await clip.Preview(_ffmpeg, FfmpegLocator.ProbeBeside(_ffmpeg), token);
            var poster = await Task.Run(() => EditorWindow.Bitmap(data.Jpeg), token);
            if (token.IsCancellationRequested) return;
            image.Source = poster;
            duration.Text = TimeSpan.FromSeconds(data.Duration).ToString(@"mm\:ss");
            int position = -1;
            preview.MouseLeave += (_, _) => { position = -1; image.Source = poster; };
            preview.MouseMove += async (_, e) =>
            {
                var next = Math.Clamp((int)(e.GetPosition(preview).X / preview.ActualWidth * 12), 0, 11);
                if (next == position || token.IsCancellationRequested) return;
                position = next;
                try
                {
                    await Task.Delay(320, token);
                    if (next != position || !_scrub.Wait(0)) return;
                    try
                    {
                        var frame = await clip.HoverFrame(_ffmpeg, data.Duration, next, token);
                        if (frame == null || token.IsCancellationRequested || position != next) return;
                        var picture = await Task.Run(() => EditorWindow.Bitmap(frame), token);
                        if (!token.IsCancellationRequested && position == next) image.Source = picture;
                    }
                    finally { _scrub.Release(); }
                }
                catch (Exception ex) { Debug.WriteLine(ex); }
            };
        }
        catch (Exception ex)
        {
            if (!token.IsCancellationRequested) { duration.Text = "Preview unavailable"; preview.ToolTip = ex.Message; }
        }
    }
}
