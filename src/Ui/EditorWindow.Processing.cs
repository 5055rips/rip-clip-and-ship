using System.Windows;
using System.Windows.Controls;

namespace RipClipShip.Ui;

public partial class EditorWindow
{
    private TextBlock? _processingLabel;

    internal void ShowProcessing(int secondsRemaining)
    {
        var text = secondsRemaining > 0
            ? $"Recording death clip… {secondsRemaining}s remaining"
            : "Saving clip…";
        if (_processingLabel != null)
        {
            _processingLabel.Text = text;
            return;
        }

        // Like a thumbnail, but never part of _clips, selection, or file loading.
        _processingLabel = new TextBlock
        {
            Text = text,
            Margin = new Thickness(12),
            VerticalAlignment = System.Windows.VerticalAlignment.Center,
            TextAlignment = TextAlignment.Center,
            TextWrapping = TextWrapping.Wrap,
        };
        var plate = new Grid { Height = 135 };
        plate.Children.Add(_processingLabel);
        _processing = new Border
        {
            Width = 240,
            Margin = new Thickness(0, 0, 12, 12),
            BorderThickness = new Thickness(2),
            IsHitTestVisible = false,
            Child = plate,
        };
        _processing.SetResourceReference(Border.BorderBrushProperty, "Accent");
        _processing.SetResourceReference(Border.BackgroundProperty, "Panel");
        ClipStrip.Children.Insert(0, _processing);
        EmptyText.Visibility = Visibility.Collapsed;
        LayoutClips();
        ClipScroller.ScrollToTop();
    }

    internal void ClearProcessing()
    {
        if (_processing == null)
            return;

        ClipStrip.Children.Remove(_processing);
        _processingLabel = null;
        _processing = null;
        EmptyText.Visibility = _clips.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    internal void AddSavedClip(string path, double seconds)
    {
        ClearProcessing();
        if (_watch == null && _changes != null) WatchFolder();
        if (_clips.Any(f => string.Equals(Item(f).Path, path, StringComparison.OrdinalIgnoreCase)))
            RemoveMissingClip(path);
        AddClip(path, seconds, newest: true);
    }

    internal HashSet<string> LibraryPaths() =>
        _clips.Select(frame => ((Card)frame.Tag).Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
}
