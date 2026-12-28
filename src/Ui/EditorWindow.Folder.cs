using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;

namespace RipClipShip.Ui;

internal sealed record LibraryView(int Sort, int Kind, string? Game, double Left, double Top,
    double Width, double Height, bool Maximized)
{
    internal static string FileName => Path.Combine(SettingsStore.DirectoryPath, "clips-view.json");

    internal bool Fits(Rect area) => Width >= 720 && Height >= 520 &&
        area.Contains(new Rect(Left, Top, Width, Height));

    internal static LibraryView? Read(string path)
    {
        try { return File.Exists(path) ? JsonSerializer.Deserialize<LibraryView>(File.ReadAllText(path)) : null; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { return null; }
    }

    internal void Write(string path)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path + ".tmp", JsonSerializer.Serialize(this));
            File.Move(path + ".tmp", path, true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Debug.WriteLine(ex); }
    }
}

public partial class EditorWindow
{
    private LibraryView? _savedView;
    private FileSystemWatcher? _watch;
    private DispatcherTimer? _changes;
    private bool _refreshing, _folderDirty;
    private int _generation;
    internal Func<string?>? SavingPath { get; set; }

    internal void StartLibrary(string? preferences = null)
    {
        preferences ??= LibraryView.FileName;
        _savedView = LibraryView.Read(preferences);
        var area = SystemParameters.WorkArea;
        if (!Host.IsLoaded && _savedView is { } v)
        {
            if (v.Fits(area) && v.Width >= Host.MinWidth && v.Height >= Host.MinHeight)
            {
                Host.WindowStartupLocation = WindowStartupLocation.Manual;
                Host.Left = v.Left; Host.Top = v.Top; Host.Width = v.Width; Host.Height = v.Height;
            }
            if (v.Maximized) Host.WindowState = WindowState.Maximized;
        }
        _changes = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(750) };
        _changes.Tick += RefreshFolder;
        Host.Activated += (_, _) =>
        {
            if (!_folderDirty || _closed) return;
            _changes.Start();
        };
        WatchFolder();
        Host.Closed += (_, _) =>
        {
            _watch?.Dispose();
            _changes.Stop();
        };
        Host.Closing += (_, e) =>
        {
            if (e.Cancel || !Host.IsLoaded) return;
            var bounds = Host.WindowState == WindowState.Normal ? new Rect(Host.Left, Host.Top, Host.ActualWidth, Host.ActualHeight) : Host.RestoreBounds;
            if (!bounds.IsEmpty && bounds.Width > 0 && bounds.Height > 0)
                new LibraryView(SortClips.SelectedIndex, ClipKind.SelectedIndex, _game, bounds.Left,
                    bounds.Top, bounds.Width, bounds.Height, Host.WindowState == WindowState.Maximized).Write(preferences);
        };
    }

    internal void RestoreFilters()
    {
        if (_savedView is not { } v || v.Game == null && v.Sort == 0 && v.Kind == 0) return;
        _savedView = null;
        _bindingGames = true;
        _game = v.Game;
        SortClips.SelectedIndex = Math.Clamp(v.Sort, 0, SortClips.Items.Count - 1);
        ClipKind.SelectedIndex = Math.Clamp(v.Kind, 0, ClipKind.Items.Count - 1);
        _bindingGames = false;
        QueueLibrary();
    }

    private void WatchFolder()
    {
        _watch?.Dispose();
        _watch = null;
        _generation++;
        if (string.IsNullOrWhiteSpace(_saveFolder)) return;
        try
        {
            var watcher = new FileSystemWatcher(_saveFolder, "*.mp4") { NotifyFilter = NotifyFilters.FileName };
            _watch = watcher;
            void Schedule(object? sender, EventArgs e) => Dispatcher.InvokeAsync(() =>
            {
                if (_closed || watcher != _watch) return;
                _changes!.Stop();
                _changes.Start();
            }, DispatcherPriority.Background);
            watcher.Created += Schedule;
            watcher.Renamed += Schedule;
            watcher.Deleted += Schedule;
            watcher.Error += Schedule;
            watcher.EnableRaisingEvents = true;
        }
        catch (Exception ex) when (ex is IOException or ArgumentException or UnauthorizedAccessException)
        {
            Debug.WriteLine(ex);
        }
    }

    private async void RefreshFolder(object? sender, EventArgs e)
    {
        _changes!.Stop();
        if (_closed) return;
        _folderDirty = !IsActive;
        if (_folderDirty) return;
        if (_refreshing || _pending.Length != 0 || !Picker.IsEnabled || SavingPath?.Invoke() != null)
        {
            _changes.Start();
            return;
        }
        _refreshing = true;
        var folder = _saveFolder;
        var generation = _generation;
        var known = new Dictionary<string, LibraryClip>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in _clips) known[Item(item).Path] = Item(item).Info;
        try
        {
            var snapshot = await Task.Run(() =>
            {
                var result = new Dictionary<string, LibraryClip>(StringComparer.OrdinalIgnoreCase);
                bool copying = false;
                foreach (var path in Directory.EnumerateFiles(folder, "*.mp4"))
                {
                    if (Path.GetFileName(path).StartsWith(".rip-", StringComparison.OrdinalIgnoreCase)) continue;
                    var info = new FileInfo(path);
                    if (known.TryGetValue(path, out var old) && old.Bytes == info.Length && old.Modified == info.LastWriteTimeUtc)
                    {
                        result[path] = old;
                        continue;
                    }
                    try
                    {
                        using var handle = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read);
                        if (handle.Length > 0) result[path] = LibraryClip.Read(path);
                    }
                    catch (IOException) { copying = true; if (old != null) result[path] = old; }
                    catch (UnauthorizedAccessException) { if (old != null) result[path] = old; }
                }
                return (result, copying);
            });
            if (_closed || generation != _generation) return;
            if (_pending.Length != 0 || !Picker.IsEnabled || SavingPath?.Invoke() != null)
            {
                _changes.Start();
                return;
            }
            var dirty = false;
            foreach (var frame in _clips.ToArray())
            {
                var card = Item(frame);
                if (!known.TryGetValue(card.Path, out var old) || old.Key != card.Info.Key) continue;
                if (snapshot.result.TryGetValue(card.Path, out var next) && next.Key == old.Key) continue;
                if (string.Equals(card.Path, _master, StringComparison.OrdinalIgnoreCase)) ShowPicker();
                _drafts.Remove(card.Path);
                card.Unload();
                _clips.Remove(frame);
                _picked.Remove(frame);
                dirty = true;
            }
            var existing = LibraryPaths();
            foreach (var clip in snapshot.result.Values)
                if (existing.Add(clip.Path)) AddLibraryClip(clip);
            if (dirty) QueueLibrary();
            if (snapshot.copying && ++_copyRetries <= 6) _changes.Start();
            else _copyRetries = 0;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        { Debug.WriteLine(ex); }
        finally { _refreshing = false; }
    }
    private int _copyRetries;

    private void RevealFile(LibraryClip clip)
    {
        try
        {
            if (!File.Exists(clip.Path)) throw new IOException("This clip is no longer in the folder.");
            Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{clip.Path}\"") { UseShellExecute = false });
        }
        catch (Exception ex) { AppDialog.ShowMessage(Host, ex.Message, "Could not open file location"); }
    }

    private void RenameClip(Border frame)
    {
        var card = Item(frame);
        var clip = card.Info;
        var dialog = new AppDialog(Host, "Rename clip", "Enter a file name. The .mp4 extension is kept automatically.");
        var input = new TextBox { Text = Path.GetFileNameWithoutExtension(clip.Path), Margin = new Thickness(0,12,0,0) };
        ((StackPanel)dialog.Heading.Parent).Children.Add(input);
        dialog.Loaded += (_, _) => { input.Focus(); input.SelectAll(); };
        dialog.Dismiss.Content = "Cancel";
        dialog.CopyAction.Visibility = Visibility.Visible;
        dialog.CopyAction.Content = "Rename";
        dialog.CopyAction.IsDefault = true;
        dialog.CopyAction.Click += (_, _) =>
        {
            try
            {
                if (string.Equals(DiscordPreparation.ExportingPath, clip.Path, StringComparison.OrdinalIgnoreCase))
                    throw new IOException("Wait for the current export to finish.");
                if (card.Info.Key != clip.Key || !_clips.Contains(frame)) throw new IOException("This clip has changed. Reopen it and try again.");
                StopHover();
                card.Unload();
                var renamed = clip.Rename(input.Text);
                if (_drafts.Remove(clip.Path, out var draft)) _drafts[renamed.Path] = draft;
                card.Info = renamed;
                frame.ToolTip = Path.GetFileNameWithoutExtension(renamed.Path);
                SetTitle(card);
                dialog.DialogResult = true;
                Rebuild();
            }
            catch (Exception ex)
            {
                dialog.Message.Text = ex.Message;
                RefreshCard(frame);
            }
        };
        dialog.ShowDialog();
    }
}
