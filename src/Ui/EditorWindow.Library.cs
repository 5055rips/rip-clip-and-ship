using System.Windows;
using System.Windows.Input;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using System.Windows.Interop;
using HorizontalAlignment = System.Windows.HorizontalAlignment;
using VerticalAlignment = System.Windows.VerticalAlignment;

namespace RipClipShip.Ui;

public partial class EditorWindow
{
    private bool _selecting, _queued;
    private string? _game;
    private readonly HashSet<Border> _picked = [];
    private List<Border> _visible = [];
    private Border[] _pending = [];
    private static Card Item(Border frame) => (Card)frame.Tag;
    private static string SizeOf(long bytes) => ClipStorage.DisplaySize(bytes);
    private static string CountOf(int count) => count == 1 ? "1 clip" : $"{count} clips";
    private static readonly Brush Gold = new SolidColorBrush(Color.FromRgb(237, 180, 108));
    private static readonly Brush Muted = new SolidColorBrush(Color.FromRgb(178, 181, 188));
    private static readonly Brush Edge = new SolidColorBrush(Color.FromRgb(55, 56, 60));
    private static readonly Brush Tile = new SolidColorBrush(Color.FromRgb(34, 35, 38));

    private static Border Badge(TextBlock text, HorizontalAlignment side, VerticalAlignment edge, Brush? fill = null) =>
        new() { Child = text, HorizontalAlignment = side, VerticalAlignment = edge, Background = fill ??
            new SolidColorBrush(Color.FromArgb(228, 14, 14, 15)), CornerRadius = new CornerRadius(4),
            Padding = new Thickness(6, 2, 6, 2), Margin = new Thickness(9) };

    private static StackPanel ThumbCard(Card clip)
    {
        var stack = new StackPanel();
        var image = new Grid { Background = Brushes.Black };
        image.Children.Add(clip.Picture);
        image.Children.Add(Badge(clip.Duration, HorizontalAlignment.Right, VerticalAlignment.Bottom));
        if (clip.Info.Label.Death)
            image.Children.Add(Badge(new TextBlock { Text = "Death Autoclip", FontSize = 12 },
                HorizontalAlignment.Left, VerticalAlignment.Bottom, new SolidColorBrush(Color.FromRgb(96, 38, 32))));
        image.Children.Add(clip.Check);
        stack.Children.Add(image);
        var details = new DockPanel { Margin = new Thickness(12, 9, 12, 10) };
        var right = new StackPanel { HorizontalAlignment = HorizontalAlignment.Right };
        right.Children.Add(new TextBlock { Text = clip.Info.Modified.ToLocalTime().ToString("t"), FontSize = 13, TextAlignment = TextAlignment.Right });
        right.Children.Add(new TextBlock { Text = SizeOf(clip.Info.Bytes), FontSize = 12, Foreground = Muted, TextAlignment = TextAlignment.Right });
        DockPanel.SetDock(right, Dock.Right);
        details.Children.Add(right);
        clip.Title.Text = clip.Info.Label.Game;
        details.Children.Add(clip.Title);
        stack.Children.Add(details);
        return stack;
    }

    private void QueueLibrary()
    {
        if (_queued) return;
        _queued = true;
        Dispatcher.InvokeAsync(() => { _queued = false; if (!_closed) Rebuild(); }, DispatcherPriority.Loaded);
    }

    private void SortChanged(object sender, SelectionChangedEventArgs e)
    {
        if (ClipStrip != null) { ClipScroller.ScrollToTop(); Rebuild(); }
    }

    private void Rebuild()
    {
        var games = _clips.GroupBy(f => Item(f).Info.Label.Game).OrderBy(g => g.Key).ToList();
        if (games.All(g => g.Key != _game)) _game = null;
        GameTabs.Children.Clear();
        void Tab(string? game, int count)
        {
            var button = new Button { Content = $"{game ?? "All clips"}   {count}", Margin = new Thickness(0,0,8,0),
                Foreground = game == _game ? Gold : Muted, BorderBrush = game == _game ? Gold : Brushes.Transparent,
                BorderThickness = new Thickness(0,0,0,2), Background = Brushes.Transparent };
            button.Click += (_, _) =>
            {
                if (_game == game) return;
                if (_picked.Count > 0)
                {
                    var dialog = new AppDialog(this, "Clear selection?",
                        $"Switching games clears your selection of {CountOf(_picked.Count)}. No files will be deleted.");
                    dialog.CopyAction.Content = "Clear & switch";
                    dialog.CopyAction.Visibility = Visibility.Visible;
                    dialog.CopyAction.Click += (_, _) => dialog.DialogResult = true;
                    dialog.Dismiss.Content = "Cancel";
                    if (dialog.ShowDialog() != true) return;
                }
                _game = game;
                _picked.Clear();
                ClipScroller.ScrollToTop();
                Rebuild();
            };
            GameTabs.Children.Add(button);
        }
        GameTabs.Visibility = games.Count > 1 ? Visibility.Visible : Visibility.Collapsed;
        if (games.Count > 1)
        {
            Tab(null, _clips.Count);
            foreach (var game in games) Tab(game.Key, game.Count());
        }
        var list = _clips.Where(f => _game == null || Item(f).Info.Label.Game == _game);
        _visible = (SortClips.SelectedIndex switch
        {
            1 => list.OrderBy(f => Item(f).Info.Modified),
            2 => list.OrderByDescending(f => Item(f).Info.Bytes),
            _ => list.OrderByDescending(f => Item(f).Info.Modified)
        }).ToList();
        _picked.IntersectWith(_visible);
        foreach (var frame in _clips)
            if (_game != null && Item(frame).Info.Label.Game != _game) Item(frame).Unload();
        ClipStrip.Children.Clear();
        if (_processing != null) ClipStrip.Children.Add(_processing);
        foreach (var group in _visible.GroupBy(f => SortClips.SelectedIndex == 2 ? DateTime.MinValue : Item(f).Info.Modified.ToLocalTime().Date))
        {
            var day = group.Key;
            if (day == DateTime.MinValue)
                ClipStrip.Children.Add(new TextBlock { Text = "By file size", FontSize = 16,
                    FontWeight = FontWeights.SemiBold, Padding = new Thickness(0, 12, 0, 10) });
            else
                ClipStrip.Children.Add(ClipDayHeader.Create(day, group.ToArray(),
                    group.Sum(f => Item(f).Info.Bytes), _picked, () =>
                    {
                        _selecting = true;
                        UpdateSelection();
                    }));
            foreach (var frame in group) ClipStrip.Children.Add(frame);
        }
        LibrarySize.Text = $"{CountOf(_visible.Count)}  ·  {SizeOf(_visible.Sum(f => Item(f).Info.Bytes))}";
        EmptyText.Visibility = _visible.Count == 0 && _processing == null ? Visibility.Visible : Visibility.Collapsed;
        UpdateSelection();
        LayoutClips();
        Dispatcher.InvokeAsync(RefreshCards, DispatcherPriority.Loaded);
    }

    private void ToggleSelection(object sender, RoutedEventArgs e)
    {
        _selecting = !_selecting;
        _picked.Clear();
        UpdateSelection();
    }

    private void SelectVisible(object sender, RoutedEventArgs e)
    {
        _picked.UnionWith(_visible);
        UpdateSelection();
    }

    private void ClearSelected(object sender, RoutedEventArgs e)
    {
        _picked.Clear();
        UpdateSelection();
    }

    private void UpdateSelection()
    {
        foreach (var header in ClipStrip.Children.OfType<ClipDayHeader>()) header.Refresh();
        SelectMode.Content = _selecting ? "Cancel" : "Select clips";
        SelectMode.IsEnabled = _selecting || _visible.Count > 0;
        SelectionBar.Visibility = SelectAllClips.Visibility = _selecting ? Visibility.Visible : Visibility.Collapsed;
        SelectAllClips.Content = $"Select all ({_visible.Count})";
        SelectedSize.Text = $"{_picked.Count} selected   ·   {SizeOf(_picked.Sum(f => Item(f).Info.Bytes))}";
        DeleteSelected.Content = $"Delete selected ({_picked.Count})";
        DeleteSelected.IsEnabled = _picked.Count > 0;
        foreach (var frame in _visible)
        {
            var chosen = _picked.Contains(frame);
            var check = Item(frame).Check;
            check.Visibility = _selecting ? Visibility.Visible : Visibility.Collapsed;
            check.Background = chosen ? Gold : Brushes.Black;
            check.Text = chosen ? "✓" : "□";
            check.Foreground = chosen ? Brushes.Black : Brushes.White;
            frame.BorderBrush = chosen ? Gold : Edge;
            frame.Background = chosen ? new SolidColorBrush(Color.FromRgb(49,42,33)) : Tile;
        }
    }

    private void Choose(Border frame)
    {
        if (_pending.Length != 0) return;
        if (!_selecting) { OpenClip(frame); return; }
        if (!_picked.Add(frame)) _picked.Remove(frame);
        UpdateSelection();
    }

    private void AssignMenu(Border frame)
    {
        var menu = frame.ContextMenu;
        var assign = new MenuItem { Header = "Assign game" };
        foreach (var name in InstalledGames.Titles.Append(LibraryClip.Unknown))
        {
            var option = new MenuItem { Header = name };
            option.Click += (_, _) =>
            {
                var card = Item(frame);
                try
                {
                    var current = LibraryClip.Read(card.Path);
                    if (current.Key != card.Info.Key) throw new IOException("Reopen the library to refresh this clip.");
                    card.Info = current.SetLabel(current.Label with { Game = name });
                    card.Title.Text = name;
                    Rebuild();
                }
                catch (Exception ex) { AppDialog.ShowMessage(this, ex.Message, "Unable to assign game"); }
            };
            assign.Items.Add(option);
        }
        menu.Items.Add(assign);

    }

    private void AskSelected(object sender, RoutedEventArgs e) => AskDelete(_visible.Where(_picked.Contains).ToArray());

    private void AskDelete(params Border[] frames)
    {
        if (frames.Length == 0 || _pending.Length != 0) return;
        var requested = frames.Length;
        frames = frames.Where(f => !LibraryClip.Read(Item(f).Path).Label.Protected).ToArray();
        if (frames.Length == 0)
        {
            AppDialog.ShowMessage(this, "Unprotect selected clips in Manage clips before deleting them.", "Protected clips");
            return;
        }
        _pending = frames;
        ConfirmTitle.Text = $"Move {CountOf(frames.Length)} to the Recycle Bin?";
        ConfirmName.Text = (frames.Length == 1 ? When(Item(frames[0]).Path) + "   ·   " : "") +
            SizeOf(frames.Sum(f => Item(f).Info.Bytes)) + " selected" +
            (requested > frames.Length ? $"  ·  {requested - frames.Length} protected and excluded" : "");
        ConfirmError.Visibility = Visibility.Collapsed;
        Picker.IsEnabled = false;
        Confirm.Visibility = Visibility.Visible;
        CancelRecycle.Focus();
    }

    private void OnDeleteBackdrop(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource == Confirm && Confirm.IsEnabled) CancelDelete();
    }

    private void OnDeleteCancel(object sender, RoutedEventArgs e) => CancelDelete();

    private void CancelDelete()
    {
        _pending = [];
        Confirm.Visibility = Visibility.Collapsed;
        Picker.IsEnabled = true;
        RefreshCards();
    }

    private async void OnDeleteConfirm(object sender, RoutedEventArgs e)
    {
        if (_pending.Length == 0 || !Confirm.IsEnabled) return;
        Confirm.IsEnabled = false;
        var batch = _pending;
        string? error = null;
        try
        {
            foreach (var frame in batch)
            {
                var card = Item(frame);
                if (string.Equals(DiscordPreparation.ExportingPath, card.Path, StringComparison.OrdinalIgnoreCase))
                    throw new IOException("A selected clip is still encoding. Try again when it finishes.");
                var current = LibraryClip.Read(card.Path);
                if (current.Label.Protected || current.Key != card.Info.Key)
                    throw new IOException("A clip changed. Reopen the library before deleting it.");
            }
            foreach (var frame in batch) Item(frame).Unload();
            var paths = batch.Select(f => Item(f).Path).ToArray();
            var owner = new WindowInteropHelper(this).Handle;
            var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var thread = new Thread(() =>
            {
                try { ClipFiles.Recycle(paths, owner); done.SetResult(); }
                catch (Exception ex) { done.SetException(ex); }
            });
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            await done.Task;
        }
        catch (Exception ex) { error = ex.Message; }
        if (_closed) return;
        foreach (var frame in batch.Where(f => !File.Exists(Item(f).Path)))
        {
            Item(frame).Info.ClearPreview();
            Item(frame).Info.ClearHealth();
            _clips.Remove(frame);
            _picked.Remove(frame);
        }
        Confirm.IsEnabled = true;
        CancelDelete();
        if (_picked.Count == 0) _selecting = false;
        Rebuild();
        if (error != null) AppDialog.ShowMessage(this, error, "Unable to delete clips");
    }
}
