using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;

namespace RipClipShip.Ui;

internal enum EditorDestination { General, Clips, Sharing }

public partial class SettingsWindow
{
    internal void FromEditor(EditorDestination destination)
    {
        BackToEdit.Content = Owner is EditorWindow editor && editor.Picker.Visibility == Visibility.Visible
            ? "\u2190 Back to clips" : "\u2190 Back to edit";
        BackToEdit.Visibility = Visibility.Visible;
        if (destination == EditorDestination.Clips) ClipsPage.IsSelected = true;
        if (destination != EditorDestination.Sharing) return;

        StoragePage.IsSelected = true;
        Loaded += (_, _) => Dispatcher.InvokeAsync(() =>
        {
            if (_closed || !StoragePage.IsSelected) return;
            DiscordBox.BringIntoView();
            DiscordBox.Focus();
            DiscordBox.SelectAll();
        }, DispatcherPriority.ContextIdle);
    }

    private void ReturnToEdit(object sender, RoutedEventArgs e) => Close();
}

public partial class EditorWindow
{
    internal Action<EditorDestination>? Navigate { get; set; }
    internal bool EditingClip => Editor.IsVisible && _selection != null;
    private int _defaultLimit;
    private sealed record Draft(FileStamp Stamp, double Start, double End, double Position, int[] Tracks, int? Limit);
    private readonly Dictionary<string, Draft> _drafts = new(StringComparer.OrdinalIgnoreCase);

    private void GoToSettings(object sender, RoutedEventArgs e)
    {
        if (Editor.Visibility == Visibility.Visible) SetPaused();
        Navigate?.Invoke(sender == ManageButton || sender == PickerManageButton ? EditorDestination.Clips :
            sender == LimitLink ? EditorDestination.Sharing : EditorDestination.General);
    }

    private void RememberEdit()
    {
        if (_metadata != null && _master.Length > 0 && _duration > 0)
            _drafts[_master] = new(_openedStamp, _in, _out, _needle, SelectedAudio(), _limitOverride);
    }

    private void RestoreEdit()
    {
        _limitOverride = null;
        if (_drafts.Remove(_master, out var edit) && edit.Stamp == _openedStamp)
        {
            _in = edit.Start;
            _out = edit.End;
            _needle = edit.Position;
            foreach (var box in _audio)
                box.IsChecked = edit.Tracks.Contains((int)box.Tag);
            _limitOverride = edit.Limit;
        }
        ApplyLimit(_limitOverride ?? _defaultLimit);
    }

    internal static int? ValidOverride(int mb) => mb is >= 1 and <= 1024 ? mb : null;

    private void ApplyLimit(int mb)
    {
        _applyingLimit = true;
        try
        {
            SizeBox.Text = mb is 20 or 50 or 100 ? "" : mb.ToString(System.Globalization.CultureInfo.InvariantCulture);
            SelectLimit(mb);
        }
        finally { _applyingLimit = false; }
    }

    internal void RemoveMissingClip(string path)
    {
        if (string.Equals(_master, path, StringComparison.OrdinalIgnoreCase)) ShowPicker();
        _drafts.Remove(path);
        foreach (var frame in _clips.Where(f => string.Equals(Item(f).Path, path, StringComparison.OrdinalIgnoreCase)).ToArray())
        {
            Item(frame).Unload();
            _clips.Remove(frame);
            _picked.Remove(frame);
        }
        Rebuild();
        EmptyText.Visibility = _clips.Count == 0 && _processing == null ? Visibility.Visible : Visibility.Collapsed;
    }

    internal void EditFromLibrary(LibraryClip clip)
    {
        var frame = _clips.FirstOrDefault(f => string.Equals(Item(f).Path, clip.Path, StringComparison.OrdinalIgnoreCase));
        if (frame != null && Item(frame).Info.Key != clip.Key)
        {
            RemoveMissingClip(clip.Path);
            frame = null;
        }
        if (frame == null)
        {
            AddLibraryClip(clip, newest: true);
            frame = _clips[0];
        }
        if (_selecting) ToggleSelection(this, new RoutedEventArgs());
        if (!EditingClip || !string.Equals(_master, clip.Path, StringComparison.OrdinalIgnoreCase))
            OpenClip(frame);
    }
}
