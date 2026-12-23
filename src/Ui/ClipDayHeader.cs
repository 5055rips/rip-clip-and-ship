using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Automation;

namespace RipClipShip.Ui;

// The count and checkbox cover the whole filtered day, including unloaded thumbnails.
internal sealed class ClipDayHeader : StackPanel
{
    private readonly CheckBox _box = new();
    private readonly Func<bool?> _state;

    private ClipDayHeader(DateTime date, int count, long bytes, Func<bool?> state, Action toggle)
    {
        _state = state;
        Orientation = System.Windows.Controls.Orientation.Horizontal;
        Margin = new Thickness(0, 6, 0, 12);
        var title = date == DateTime.Today ? "Today" :
            date == DateTime.Today.AddDays(-1) ? "Yesterday" : date.ToString("MMM d, yyyy");
        var details = $"{count} {(count == 1 ? "clip" : "clips")}  ·  {ClipStorage.DisplaySize(bytes)}";
        var text = new TextBlock { Text = title, FontSize = 16, FontWeight = FontWeights.SemiBold, Margin = new Thickness(5,0,0,0) };
        text.Inlines.Add(new Run("    " + details) { FontSize = 13, FontWeight = FontWeights.Normal, Foreground = Brushes.Silver });
        _box.Content = text;
        _box.Margin = new Thickness(0);
        _box.VerticalContentAlignment = System.Windows.VerticalAlignment.Center;
        _box.Cursor = System.Windows.Input.Cursors.Hand;
        AutomationProperties.SetName(_box, $"{date:D}, {details}");
        _box.Click += (_, _) => toggle();
        Children.Add(_box);
        Refresh();
    }

    internal void Refresh() => _box.IsChecked = _state();

    internal static ClipDayHeader Create<T>(DateTime day, T[] members, long bytes, HashSet<T> selected, Action changed)
    {
        bool? State()
        {
            var count = members.Count(selected.Contains);
            return count == 0 ? false : count == members.Length ? true : null;
        }
        return new ClipDayHeader(day, members.Length, bytes, State, () =>
        {
            if (State() == true) selected.ExceptWith(members);
            else selected.UnionWith(members);
            changed();
        });
    }
}
