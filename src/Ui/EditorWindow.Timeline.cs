using System.Globalization;
using System.Windows;
using System.Windows.Input;

namespace RipClipShip.Ui;

public partial class EditorWindow
{
    private double TrackWidth => Math.Max(1, Timeline.ActualWidth - 28);
    private double TimelineX(double time) => 14 + TrackWidth * Math.Clamp(time / _duration, 0, 1);
    private double FrameSeconds => _metadata?.FrameRate is > 0 and <= 1000
        ? 1 / _metadata.FrameRate : 1d / PreviewDecoder.Fps;
    private double MinSpan => Math.Min(_duration, 0.05);

    private void OnEditorSize(object sender, SizeChangedEventArgs e)
    {
        bool compact = e.NewSize.Height < 540;
        KeyHints.Visibility = compact ? Visibility.Collapsed : Visibility.Visible;
        Timeline.Height = compact ? 30 : 38;
        Timeline.Margin = new Thickness(0, 0, 0, compact ? 4 : 8);
        TimeRow.Margin = new Thickness(0, 0, 0, compact ? 4 : 10);
        OptionsRow.Margin = new Thickness(0, 0, 0, compact ? 5 : 14);
        Summary.Padding = new Thickness(15, compact ? 5 : 12, 15, compact ? 5 : 12);
        Summary.Margin = new Thickness(0, 0, 0, compact ? 6 : 12);
        Transport.Height = compact ? 28 : 36;
        Transport.Margin = new Thickness(0, compact ? 2 : 6, 0, compact ? 2 : 6);
    }

    private void OnPosterClick(object sender, MouseButtonEventArgs e)
    {
        if (TimeRow.IsKeyboardFocusWithin) Keyboard.ClearFocus();
        TogglePlay();
    }
    private void OnStep(object sender, RoutedEventArgs e) =>
        SeekPaused(_needle + (sender == PreviousFrame ? -FrameSeconds : FrameSeconds));

    private void SeekPaused(double time)
    {
        if (_metadata == null || _drag != 0 || !Timeline.IsEnabled) return;
        SetPaused();
        _needle = Math.Clamp(time, 0, _duration);
        DrawPlayhead();
        // Repeated keys only need the most recent still.
        _scrub.Start();
    }

    private void SetBoundary(bool start, double time)
    {
        if (_metadata == null || !Timeline.IsEnabled || _drag != 0) return;
        var previous = (_in, _out);
        if (start) _in = Math.Clamp(time, 0, Math.Max(0, _out - MinSpan));
        else _out = Math.Clamp(time, Math.Min(_duration, _in + MinSpan), _duration);
        if (previous != (_in, _out))
        {
            DiscardPreparation();
            StatusText.Text = "";
        }
        UpdateLabels();
        DrawTimeline();
        SeekPaused(start ? _in : _out);
    }

    private void OnResetTrim(object sender, RoutedEventArgs e)
    {
        if (_in != 0 || _out != _duration) DiscardPreparation();
        _in = 0;
        _out = _duration;
        StatusText.Text = "";
        UpdateLabels();
        DrawTimeline();
        SeekPaused(0);
    }

    internal static bool TryTimestamp(string text, out double seconds)
    {
        seconds = 0;
        var parts = text.Trim().Split(':');
        int minutes = 0;
        if (parts.Length > 2 || (parts.Length == 2 &&
            !int.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out minutes))) return false;
        if (!double.TryParse(parts[^1], NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var tail)
            || !double.IsFinite(tail) || tail < 0 || (parts.Length == 2 && tail >= 60)) return false;
        seconds = minutes * 60d + tail;
        return true;
    }

    private void OnTimeKey(object sender, KeyEventArgs e)
    {
        var box = (TextBox)sender;
        bool start = box == InText;
        double value = start ? _in : _out;
        if (e.Key is Key.Up or Key.Down)
        {
            SetBoundary(start, value + (e.Key == Key.Up ? 1 : -1) *
                (Keyboard.Modifiers == ModifierKeys.Shift ? 1 : FrameSeconds));
            box.SelectAll();
        }
        else if (e.Key is Key.Escape or Key.Enter)
        {
            if (e.Key == Key.Escape) box.Text = Format(value);
            PlayButton.Focus();
        }
        else return;
        e.Handled = true;
    }

    private void OnTimeBlur(object sender, KeyboardFocusChangedEventArgs e)
    {
        if (_metadata == null || !Timeline.IsEnabled) return;
        var box = (TextBox)sender;
        bool start = box == InText;
        var original = Format(start ? _in : _out);
        if (box.Text == original) return;
        if (TryTimestamp(box.Text, out var time) && time <= _duration &&
            (start ? time <= _out - MinSpan : time >= _in + MinSpan))
            SetBoundary(start, time);
        else
        {
            box.Text = original;
            StatusText.Text = "Invalid trim time. Enter seconds or m:ss.fff within the clip.";
        }
    }

    private void OnCancelCopy(object sender, RoutedEventArgs e)
    {
        CancelCopy.IsEnabled = false;
        StatusText.Text = "Cancelling export…";
        DiscardPreparation();
    }
}
