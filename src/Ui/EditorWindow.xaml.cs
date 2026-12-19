using System.Globalization;
using System.Windows;
using System.Windows.Threading;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;

namespace RipClipShip.Ui;

public partial class EditorWindow : ToolWindow
{
    private readonly string _ffmpeg;
    private readonly string? _ffprobe;
    private readonly EncoderKind _encoder;
    private readonly string _saveFolder;
    private readonly List<Border> _clips = [];
    private string _master = "";
    private readonly List<CheckBox> _audio = [];
    private double _duration = 1;
    private double _in;
    private double _out = 1;
    private readonly DispatcherTimer _playhead;
    private readonly DispatcherTimer _scrub;
    private double _needle;
    private bool _followDrag;
    private bool _holding;
    private int _drag;
    private bool _playing;
    private bool _rewinding;
    private bool _durationReady;
    private string? _pendingDelete;
    private Border? _processing;
    private int _previewTicket;
    private int _mediaEpoch;
    private int _boundEpoch = -1;
    private bool _opened;
    private string _playback = "";
    private readonly string _idleStatus;
    private readonly SemaphoreSlim _thumbs = new(2);

    public int ClipCount => _clips.Count;

    public EditorWindow(string ffmpeg, string? ffprobe, EncoderKind encoder, int discordMegabytes, string saveFolder)
    {
        _ffmpeg = ffmpeg;
        _ffprobe = ffprobe;
        _encoder = encoder;
        _saveFolder = saveFolder;
        InitializeComponent();
        _idleStatus = StatusText.Text;
        SizeBox.Text = discordMegabytes.ToString(CultureInfo.InvariantCulture);
        _playhead = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(33) };
        _playhead.Tick += (_, _) => OnPlayhead();
        _scrub = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(40) };
        _scrub.Tick += (_, _) => ApplySeek(pause: true);
        Closed += (_, _) => ReleasePlayer();
        MarkPreset(discordMegabytes);
    }

    public void AddClip(string masterPath, double fallbackSeconds)
    {
        var trash = TrashButton();
        var layer = new Grid();
        var picture = new System.Windows.Controls.Image { Stretch = Stretch.Uniform, Height = 135 };
        layer.Children.Add(ThumbCard(picture, masterPath));
        layer.Children.Add(trash);
        var frame = new Border
        {
            Width = 240,
            Margin = new Thickness(0, 0, 12, 12),
            Padding = new Thickness(0, 0, 0, 8),
            BorderThickness = new Thickness(2),
            BorderBrush = new SolidColorBrush(Color.FromRgb(0x3A, 0x3A, 0x3A)),
            Background = new SolidColorBrush(Color.FromRgb(0x23, 0x23, 0x23)),
            Cursor = System.Windows.Input.Cursors.Hand,
            Tag = masterPath,
            ToolTip = Path.GetFileNameWithoutExtension(masterPath),
            Child = layer,
        };
        trash.Click += (_, e) =>
        {
            e.Handled = true;
            AskDelete(masterPath);
        };
        frame.MouseEnter += (_, _) => trash.Visibility = Visibility.Visible;
        frame.MouseLeave += (_, _) => trash.Visibility = Visibility.Collapsed;
        frame.MouseLeftButtonDown += (_, _) =>
        {
            if (trash.IsMouseOver)
                return;
            OpenClip(frame, Math.Max(1, fallbackSeconds));
        };
        _clips.Add(frame);
        ClipStrip.Children.Add(frame);
        _ = LoadThumb(masterPath, picture);
        EmptyText.Visibility = Visibility.Collapsed;
        LayoutClips();
        ShowPicker();
    }

    private void OnClipStripSize(object sender, SizeChangedEventArgs e) => LayoutClips();

    private void LayoutClips()
    {
        var available = ClipScroller.ViewportWidth;
        if (available < 40)
            available = ClipStrip.ActualWidth;
        if (available < 40)
            return;

        const double gap = 12;
        const double ideal = 280;
        var columns = Math.Max(1, (int)Math.Floor((available + gap) / (ideal + gap)));
        var width = (available - gap * columns) / columns;
        if (width < 200 && columns > 1)
        {
            columns--;
            width = (available - gap * columns) / columns;
        }

        width = Math.Max(160, width);
        foreach (var child in ClipStrip.Children)
        {
            if (child is Border card)
                ResizeCard(card, width);
        }
    }

    private static void ResizeCard(Border card, double width)
    {
        card.Width = width;
        if (card.Child is not Grid grid)
            return;
        var foundPicture = false;
        foreach (var item in grid.Children)
        {
            if (item is StackPanel stack && stack.Children.Count > 0 && stack.Children[0] is System.Windows.Controls.Image element)
            {
                var aspect = 9d / 16;
                if (element.Source is BitmapSource source && source.PixelWidth > 0)
                    aspect = (double)source.PixelHeight / source.PixelWidth;
                element.Height = Math.Max(90, width * aspect);
                foundPicture = true;
            }
        }

        if (!foundPicture)
            grid.Height = width * 9 / 16;
    }

    private static Button TrashButton()
    {
        var icon = new Viewbox
        {
            Width = 14,
            Height = 14,
            Child = new System.Windows.Shapes.Path
            {
                Stroke = Brushes.White,
                StrokeThickness = 1.3,
                StrokeStartLineCap = PenLineCap.Round,
                StrokeEndLineCap = PenLineCap.Round,
                StrokeLineJoin = PenLineJoin.Round,
                Stretch = Stretch.Uniform,
                Data = Geometry.Parse("M 2.2 4.4 H 13.8 M 6 4.4 V 2.8 H 10 V 4.4 M 4 5.6 L 4.9 13.2 H 11.1 L 12 5.6 M 6.5 7.2 V 11.4 M 9.5 7.2 V 11.4"),
            },
        };
        return new Button
        {
            Width = 32,
            Height = 32,
            Padding = new Thickness(0),
            Margin = new Thickness(0, 8, 8, 0),
            HorizontalAlignment = System.Windows.HorizontalAlignment.Right,
            VerticalAlignment = System.Windows.VerticalAlignment.Top,
            Background = new SolidColorBrush(Color.FromArgb(0xE6, 0x14, 0x14, 0x14)),
            Visibility = Visibility.Collapsed,
            ToolTip = "Delete",
            Content = icon,
        };
    }

    private void AskDelete(string masterPath)
    {
        _pendingDelete = masterPath;
        ConfirmName.Text = When(masterPath);
        ConfirmError.Text = "";
        ConfirmError.Visibility = Visibility.Collapsed;
        Confirm.Visibility = Visibility.Visible;
    }

    private void OnDeleteBackdrop(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource == Confirm)
            CancelDelete();
    }

    private void OnDeleteCancel(object sender, RoutedEventArgs e) => CancelDelete();

    private void CancelDelete()
    {
        _pendingDelete = null;
        Confirm.Visibility = Visibility.Collapsed;
    }

    private void OnDeleteConfirm(object sender, RoutedEventArgs e)
    {
        var path = _pendingDelete;
        if (string.IsNullOrEmpty(path))
        {
            CancelDelete();
            return;
        }

        if (string.Equals(_master, path, StringComparison.OrdinalIgnoreCase))
            _master = "";
        StopPlayback();
        ReleaseThumbnail(path);
        GC.Collect();
        GC.WaitForPendingFinalizers();

        try
        {
            ClipFiles.Delete(path);
        }
        catch (Exception ex)
        {
            ConfirmError.Text = ex.Message;
            ConfirmError.Visibility = Visibility.Visible;
            return;
        }

        var frame = _clips.FirstOrDefault(clip => string.Equals(clip.Tag as string, path, StringComparison.OrdinalIgnoreCase));
        if (frame != null)
        {
            _clips.Remove(frame);
            ClipStrip.Children.Remove(frame);
        }

        _pendingDelete = null;
        Confirm.Visibility = Visibility.Collapsed;
        EmptyText.Visibility = _clips.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    public void ShowProcessing()
    {
        if (_processing != null)
        {
            ShowPicker();
            return;
        }

        var label = new TextBlock
        {
            Text = "Processing",
            HorizontalAlignment = System.Windows.HorizontalAlignment.Center,
            VerticalAlignment = System.Windows.VerticalAlignment.Center,
            Foreground = new SolidColorBrush(Color.FromRgb(0x9A, 0x9A, 0x9A)),
        };
        var plate = new Grid { Height = 135 };
        plate.Children.Add(label);
        _processing = new Border
        {
            Width = 240,
            Margin = new Thickness(0, 0, 12, 12),
            BorderThickness = new Thickness(2),
            BorderBrush = new SolidColorBrush(Color.FromRgb(0x3A, 0x3A, 0x3A)),
            Background = new SolidColorBrush(Color.FromRgb(0x23, 0x23, 0x23)),
            Child = plate,
            ToolTip = "Still recording the death clip.",
        };
        ClipStrip.Children.Add(_processing);
        EmptyText.Visibility = Visibility.Collapsed;
        LayoutClips();
        ShowPicker();
    }

    public void ClearProcessing()
    {
        if (_processing == null)
            return;
        ClipStrip.Children.Remove(_processing);
        _processing = null;
        EmptyText.Visibility = _clips.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    public void ShowLibrary()
    {
        EmptyText.Visibility = _clips.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        ShowPicker();
    }

    private void ReleaseThumbnail(string path)
    {
        var frame = _clips.FirstOrDefault(clip => string.Equals(clip.Tag as string, path, StringComparison.OrdinalIgnoreCase));
        if (frame?.Child is not Grid grid)
            return;
        foreach (var item in grid.Children)
        {
            if (item is not StackPanel stack)
                continue;
            foreach (var child in stack.Children)
            {
                if (child is System.Windows.Controls.Image image)
                    image.Source = null;
            }
        }
    }

    private void OnBack(object sender, RoutedEventArgs e) => ShowPicker();

    public void ShowPicker()
    {
        StopPlayback();
        Editor.Visibility = Visibility.Collapsed;
        Picker.Visibility = Visibility.Visible;
    }

    private async Task LoadThumb(string path, System.Windows.Controls.Image image)
    {
        await _thumbs.WaitAsync();
        try
        {
            var bytes = await Task.Run(() => ClipExport.Frame(_ffmpeg, path));
            if (bytes == null || bytes.Length == 0)
                return;
            image.Dispatcher.Invoke(() =>
            {
                if (_clips.Any(clip => string.Equals(clip.Tag as string, path, StringComparison.OrdinalIgnoreCase)))
                {
                    image.Source = Bitmap(bytes);
                    LayoutClips();
                }
            });
        }
        finally
        {
            _thumbs.Release();
        }
    }

    private static BitmapImage Bitmap(byte[] jpeg)
    {
        var image = new BitmapImage();
        image.BeginInit();
        image.CacheOption = BitmapCacheOption.OnLoad;
        image.StreamSource = new MemoryStream(jpeg);
        image.EndInit();
        image.Freeze();
        return image;
    }

    private StackPanel ThumbCard(UIElement picture, string masterPath)
    {
        var card = new StackPanel();
        card.Children.Add(picture);
        card.Children.Add(new TextBlock
        {
            Text = When(masterPath),
            HorizontalAlignment = System.Windows.HorizontalAlignment.Center,
            Margin = new Thickness(0, 6, 0, 0),
        });
        var duration = new TextBlock
        {
            HorizontalAlignment = System.Windows.HorizontalAlignment.Center,
            Foreground = new SolidColorBrush(Color.FromRgb(0x9A, 0x9A, 0x9A)),
            FontSize = 12,
            Margin = new Thickness(0, 2, 0, 0),
        };
        card.Children.Add(duration);
        _ = LoadDuration(masterPath, duration);
        return card;
    }

    private async Task LoadDuration(string path, TextBlock label)
    {
        var probe = _ffprobe;
        var text = await Task.Run(() => ReadDuration(probe, path));
        if (string.IsNullOrEmpty(text))
            return;
        label.Dispatcher.Invoke(() =>
        {
            if (_clips.Any(clip => string.Equals(clip.Tag as string, path, StringComparison.OrdinalIgnoreCase)))
                label.Text = text;
        });
    }

    private static string? ReadDuration(string? ffprobe, string path)
    {
        if (string.IsNullOrEmpty(ffprobe) || !File.Exists(path))
            return null;
        try
        {
            using var process = FfmpegRun.Start(ffprobe,
            [
                "-v", "error",
                "-show_entries", "format=duration",
                "-of", "csv=p=0",
                path,
            ], redirectStdout: true);
            var stdout = process.StandardOutput.ReadToEnd();
            process.WaitForExit();
            if (!double.TryParse(stdout.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var seconds) || seconds <= 0)
                return null;
            return Clock(seconds);
        }
        catch
        {
            return null;
        }
    }

    private static string When(string masterPath)
    {
        var name = Path.GetFileNameWithoutExtension(masterPath);
        if (!DateTime.TryParseExact(name, "yyyy-MM-dd HH-mm-ss-fff", CultureInfo.InvariantCulture, DateTimeStyles.None, out var stamp))
            return name;
        var clock = stamp.ToString("h:mm tt", CultureInfo.CurrentCulture);
        if (stamp.Date == DateTime.Today)
            return "Today, " + clock;
        if (stamp.Date == DateTime.Today.AddDays(-1))
            return "Yesterday, " + clock;
        if (stamp.Year == DateTime.Today.Year)
            return stamp.ToString("MMM d", CultureInfo.CurrentCulture) + ", " + clock;
        return stamp.ToString("MMM d, yyyy", CultureInfo.CurrentCulture) + ", " + clock;
    }

    private static string Clock(double seconds)
    {
        var whole = TimeSpan.FromSeconds(Math.Max(0, Math.Round(seconds)));
        var minutes = (int)whole.TotalMinutes;
        if (minutes >= 60)
            return $"{minutes / 60}:{(minutes % 60):00}:{whole.Seconds:00}";
        return $"{minutes}:{whole.Seconds:00}";
    }

    private void OpenClip(Border frame, double fallbackSeconds)
    {
        foreach (var clip in _clips)
            clip.BorderBrush = new SolidColorBrush(Color.FromRgb(0x3A, 0x3A, 0x3A));
        frame.BorderBrush = new SolidColorBrush(Color.FromRgb(0xD7, 0xA1, 0x5F));
        StopPlayback();
        _master = frame.Tag as string ?? "";
        _durationReady = false;
        _in = 0;
        _duration = Math.Max(1, fallbackSeconds);
        _out = _duration;
        _audio.Clear();
        AudioPanel.Children.Clear();
        var tracks = AudioTracks.Read(_ffprobe, _master);
        AudioLabel.Visibility = tracks.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        foreach (var track in tracks)
        {
            var box = new CheckBox
            {
                Content = track.Title,
                IsChecked = true,
                Tag = track.Index,
                Foreground = Brushes.White,
                Margin = new Thickness(0, 0, 16, 0),
            };
            _audio.Add(box);
            AudioPanel.Children.Add(box);
        }

        UpdateLabels();
        DrawTimeline();
        Picker.Visibility = Visibility.Collapsed;
        Editor.Visibility = Visibility.Visible;
        _playback = "";
        _previewTicket++;
        if (File.Exists(_master))
            _ = LoadPlayback(_master, _previewTicket);
    }

    private async Task LoadPlayback(string master, int ticket)
    {
        var playback = master;
        Poster.Visibility = Visibility.Collapsed;
        Poster.Source = null;
        try
        {
            if (PreviewFile.IsAv1(master))
            {
                StatusText.Text = "Preparing preview…";
                var still = await Task.Run(() => ClipExport.Frame(_ffmpeg, master));
                if (ticket == _previewTicket && still is { Length: > 0 })
                {
                    Poster.Source = Bitmap(still);
                    Poster.Visibility = Visibility.Visible;
                }

                playback = await Task.Run(() => PreviewFile.Ensure(_ffmpeg, _encoder, master));
            }
        }
        catch (Exception ex)
        {
            if (ticket == _previewTicket && string.Equals(_master, master, StringComparison.OrdinalIgnoreCase))
                StatusText.Text = ex.Message;
            return;
        }

        if (ticket != _previewTicket || !string.Equals(_master, master, StringComparison.OrdinalIgnoreCase))
            return;
        _playback = playback;
        AttachPlayer();
    }

    private void AttachPlayer()
    {
        if (string.IsNullOrEmpty(_playback) || !File.Exists(_playback))
        {
            StatusText.Text = _idleStatus;
            return;
        }

        // Close() leaves this player unable to open another file. Each clip gets a new one.
        _holding = false;
        _opened = false;
        MountPlayer();
        BeginPreview();
        StatusText.Text = _idleStatus;
        Player.Source = new Uri(_playback);
    }

    private void MountPlayer()
    {
        if (Player.Parent is not Grid parent)
            return;
        var index = parent.Children.IndexOf(Player);
        Player.MediaOpened -= OnMediaOpened;
        Player.MediaFailed -= OnMediaFailed;
        parent.Children.RemoveAt(index);

        var fresh = new MediaElement
        {
            LoadedBehavior = MediaState.Manual,
            UnloadedBehavior = MediaState.Manual,
            ScrubbingEnabled = false,
            Stretch = Stretch.Uniform,
            Volume = 0,
        };
        fresh.MediaOpened += OnMediaOpened;
        fresh.MediaFailed += OnMediaFailed;
        parent.Children.Insert(index, fresh);
        Player = fresh;
        _boundEpoch = _mediaEpoch;
    }

    private void StopPlayback()
    {
        _playing = false;
        _opened = false;
        _rewinding = false;
        _mediaEpoch++;
        PlayButton.Content = "Play";
        try
        {
            Player.Volume = 0;
            Player.Stop();
            Player.Close();
            Player.Source = null;
        }
        catch
        {
            // The player is already closed.
        }
    }

    private void ReleasePlayer()
    {
        _playing = false;
        _rewinding = false;
        _playhead.Stop();
        try
        {
            Player.Volume = 0;
            Player.Stop();
            Player.Close();
            Player.Source = null;
        }
        catch
        {
            // The player is already gone.
        }
    }

    public void BeginPreview()
    {
        _playing = false;
        PlayButton.Content = "Play";
        _playhead.Start();
        if (_opened)
            ShowFrame(_in);
    }

    private void OnMediaOpened(object sender, RoutedEventArgs e)
    {
        if (!ReferenceEquals(sender, Player) || _mediaEpoch != _boundEpoch)
            return;
        _opened = true;
        Poster.Visibility = Visibility.Collapsed;
        StatusText.Text = _idleStatus;
        if (Player.NaturalDuration.HasTimeSpan)
        {
            var duration = Math.Max(0.05, Player.NaturalDuration.TimeSpan.TotalSeconds);
            if (!_durationReady)
            {
                _duration = duration;
                _out = duration;
                _durationReady = true;
            }
            else
            {
                _duration = duration;
                _out = Math.Min(_out, duration);
                _in = Math.Min(_in, Math.Max(0, _out - 0.05));
            }

            UpdateLabels();
            DrawTimeline();
        }

        // Play was already requested. Seeking again here drops the clock into a slow scrub.
        if (!_playing)
            ShowFrame(_in);
    }

    private void OnMediaFailed(object? sender, ExceptionRoutedEventArgs e)
    {
        if (!ReferenceEquals(sender, Player) || _mediaEpoch != _boundEpoch)
            return;
        _opened = false;
        _playing = false;
        PlayButton.Content = "Play";
        Poster.Visibility = Visibility.Collapsed;
        StatusText.Text = e.ErrorException?.Message ?? "The preview could not be opened.";
    }

    private void OnKeyDown(object sender, KeyEventArgs e)
    {
        if (Confirm.Visibility == Visibility.Visible && e.Key == Key.Escape)
        {
            e.Handled = true;
            CancelDelete();
            return;
        }

        if (Editor.Visibility != Visibility.Visible || e.Key != Key.Space)
            return;
        e.Handled = true;
        TogglePlay();
    }

    private void OnPlay(object sender, RoutedEventArgs e) => TogglePlay();

    private void TogglePlay()
    {
        if (_playing)
        {
            double held = _in;
            try
            {
                held = Player.Position.TotalSeconds;
            }
            catch
            {
                // Keep the in point on screen.
            }

            _playing = false;
            _needle = held;
            PlayButton.Content = "Play";
            try
            {
                Player.ScrubbingEnabled = false;
                Player.Pause();
            }
            catch
            {
                // The file is still opening.
            }

            return;
        }

        var start = _in;
        try
        {
            var pos = Player.Position.TotalSeconds;
            if (pos >= _in && pos < _out - 0.05)
                start = pos;
        }
        catch
        {
            // The file is still opening. Start at the in point.
        }

        _playing = true;
        PlayButton.Content = "Pause";
        _playhead.Start();
        PlayFrom(start);
    }

    private void PlayFrom(double seconds)
    {
        _needle = Math.Clamp(seconds, 0, _duration);
        _holding = false;
        _scrub.Stop();
        try
        {
            Player.ScrubbingEnabled = false;
            Player.Volume = 1;
            // Seeking while a play is starting, or after a pause, stalls this player.
            // Only move the clock when the viewer actually asked for a different moment.
            double pos = _needle;
            var havePos = false;
            try
            {
                pos = Player.Position.TotalSeconds;
                havePos = true;
            }
            catch
            {
                // Not open yet. Play() is what opens it.
            }

            if (_opened && (!havePos || Math.Abs(pos - _needle) > 0.08))
                Player.Position = TimeSpan.FromSeconds(_needle);
        }
        catch
        {
            // The clock is not ready yet. Play still has to be called.
        }

        try
        {
            Player.Play();
            StatusText.Text = _idleStatus;
        }
        catch (Exception ex)
        {
            _playing = false;
            PlayButton.Content = "Play";
            StatusText.Text = ex.Message;
        }
    }

    private void ShowFrame(double seconds)
    {
        _needle = Math.Clamp(seconds, 0, _duration);
        _followDrag = _drag != 0;
        if (_drag != 0)
        {
            if (!_holding)
                ApplySeek(pause: true);
            if (!_scrub.IsEnabled)
                _scrub.Start();
            return;
        }

        _scrub.Stop();
        ApplySeek(pause: true);
    }

    private void ApplySeek(bool pause, bool scrub = false)
    {
        if (!_opened)
            return;
        try
        {
            Player.ScrubbingEnabled = scrub || pause || _drag != 0;
            Player.Position = TimeSpan.FromSeconds(Math.Clamp(_needle, 0, _duration));
            if (!pause)
                return;
            Player.Volume = 0;
            if (_holding)
                return;
            Player.Pause();

            _holding = true;
        }
        catch
        {
            // The file is still opening.
        }
    }

    private void OnPlayhead()
    {
        if (_drag != 0)
            return;
if (_playing && !_rewinding)
            {
                double pos;
                try
                {
                    pos = Player.Position.TotalSeconds;
                }
                catch
                {
                    return;
                }

                if (pos >= _out - 0.02)
                {
                    _rewinding = true;
                    var at = _in;
                    Dispatcher.BeginInvoke(() =>
                    {
                        _rewinding = false;
                        if (_playing)
                            PlayFrom(at);
                    }, DispatcherPriority.Background);
                }
            }

        DrawTimeline();
    }

    private void OnPreset(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Content: string label } && label.EndsWith(" MB", StringComparison.Ordinal))
            SizeBox.Text = label[..^3].Trim();
    }

    private void OnSizeChanged(object sender, TextChangedEventArgs e)
    {
        if (int.TryParse(SizeBox.Text, out var mb))
            MarkPreset(mb);
        UpdateLabels();
    }

    private void MarkPreset(int megabytes)
    {
        Highlight(Size20, megabytes == 20);
        Highlight(Size50, megabytes == 50);
        Highlight(Size100, megabytes == 100);
    }

    private static void Highlight(Button button, bool on)
    {
        button.Background = on
            ? (Brush)new BrushConverter().ConvertFromString("#D7A15F")!
            : (Brush)new BrushConverter().ConvertFromString("#232323")!;
        button.Foreground = on
            ? Brushes.Black
            : (Brush)new BrushConverter().ConvertFromString("#F2F2F2")!;
    }

    private void OnTimelineSize(object sender, SizeChangedEventArgs e) => DrawTimeline();

    private void OnTimelineDown(object sender, MouseButtonEventArgs e)
    {
        Timeline.CaptureMouse();
        var x = e.GetPosition(Timeline).X;
        _drag = Hit(x);
        if (_drag == 0)
            _drag = 3;
        MoveHandle(x);
    }

    private void OnTimelineMove(object sender, MouseEventArgs e)
    {
        var x = e.GetPosition(Timeline).X;
        if (e.LeftButton != MouseButtonState.Pressed || _drag == 0)
        {
            Timeline.Cursor = Hit(x) == 0 ? System.Windows.Input.Cursors.Arrow : System.Windows.Input.Cursors.SizeWE;
            return;
        }

        MoveHandle(x);
    }

    private void OnTimelineUp(object sender, MouseButtonEventArgs e)
    {
        _drag = 0;
        _followDrag = false;
        _scrub.Stop();
        ApplySeek(pause: true, scrub: true);
        try
        {
            Player.ScrubbingEnabled = false;
        }
        catch
        {
            // The file is still opening.
        }

        Timeline.ReleaseMouseCapture();
    }

    private int Hit(double x)
    {
        var width = Math.Max(1, Timeline.ActualWidth);
        if (_duration <= 0)
            return 0;
        var inX = _in / _duration * width;
        var outX = _out / _duration * width;
        if (Math.Abs(x - inX) <= 12)
            return 1;
        if (Math.Abs(x - outX) <= 12)
            return 2;
        return 0;
    }

    private void MoveHandle(double x)
    {
        var width = Math.Max(1, Timeline.ActualWidth);
        var seconds = Math.Clamp(x / width * _duration, 0, _duration);
        const double minSpan = 0.05;
        if (_drag == 1)
            _in = Math.Min(seconds, Math.Max(0, _out - minSpan));
        else if (_drag == 2)
            _out = Math.Max(seconds, Math.Min(_duration, _in + minSpan));

        if (_out < _in + minSpan)
            _out = Math.Min(_duration, _in + minSpan);
        _playing = false;
        PlayButton.Content = "Play";
        var frame = _drag switch
        {
            2 => _out,
            3 => seconds,
            _ => _in,
        };
        ShowFrame(frame);
        UpdateLabels();
        DrawTimeline();
    }

    private void UpdateLabels()
    {
        var length = Math.Max(0.05, _out - _in);
        InText.Text = Format(_in);
        OutText.Text = Format(_out);
        LengthText.Text = Clock(length);
        if (!int.TryParse(SizeBox.Text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var mb) || mb < 1)
        {
            FitText.Text = "Drag either end to choose the piece that gets copied.";
            return;
        }

        var cap = mb * 1024L * 1024;
        var piece = SelectionBytes(length);
        if (piece > 0 && piece < cap)
        {
            FitText.Text = $"This {Clock(length)} stays about {Bitrate.FormatMegabytes(piece)}. {mb} MB is only the upper limit.";
            return;
        }

        var bits = Bitrate.VideoBitsPerSecond(cap, length);
        var line = piece > 0
            ? $"This {Clock(length)} is about {Bitrate.FormatMegabytes(piece)}, so the copy stays within {mb} MB."
            : $"{mb} MB is the most the copy can be.";
        if (bits / 1_000_000d < 4)
            line += " That will look soft. Shorten the selection or raise the limit.";
        FitText.Text = line;
    }

    private long SelectionBytes(double length)
    {
        if (string.IsNullOrEmpty(_master) || _duration <= 0.05 || length <= 0)
            return 0;
        try
        {
            var file = new FileInfo(_master).Length;
            return (long)(file * (length / _duration));
        }
        catch (IOException)
        {
            return 0;
        }
    }

    private void DrawTimeline()
    {
        TimelineCanvas.Children.Clear();
        var width = Timeline.ActualWidth;
        var height = Timeline.ActualHeight;
        if (width < 2 || _duration <= 0)
            return;
        var x0 = _in / _duration * width;
        var x1 = _out / _duration * width;
        var range = new Rectangle
        {
            Width = Math.Max(1, x1 - x0),
            Height = height,
            Fill = new SolidColorBrush(Color.FromArgb(0xCC, 0xD7, 0xA1, 0x5F)),
        };
        Canvas.SetLeft(range, x0);
        TimelineCanvas.Children.Add(range);
        AddHandle(x0, height);
        AddHandle(x1, height);
        double played;
        if (_followDrag)
            played = _needle;
        else
        {
            try
            {
                played = Player.Position.TotalSeconds;
            }
            catch
            {
                played = _needle;
            }
        }
        var head = new Rectangle
        {
            Width = 2,
            Height = height,
            Fill = Brushes.White,
            IsHitTestVisible = false,
        };
        Canvas.SetLeft(head, Math.Clamp(played / _duration * width, 0, Math.Max(0, width - 2)));
        TimelineCanvas.Children.Add(head);
    }

    private void AddHandle(double center, double height)
    {
        var handle = new Rectangle
        {
            Width = 12,
            Height = height,
            Fill = Brushes.White,
            IsHitTestVisible = false,
        };
        Canvas.SetLeft(handle, Math.Clamp(center - 6, 0, Math.Max(0, Timeline.ActualWidth - 12)));
        TimelineCanvas.Children.Add(handle);
    }

    private async void OnCopy(object sender, RoutedEventArgs e)
    {
        if (!int.TryParse(SizeBox.Text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var mb) || mb < 1 || mb > 1024)
        {
            StatusText.Text = "Size has to be between 1 and 1024 MB.";
            return;
        }

        CopyButton.IsEnabled = false;
        StatusText.Text = "Encoding…";
        Player.Stop();
        Player.Close();
        Player.Source = null;
        _playing = false;
        await Task.Delay(200);
        var length = Math.Max(0.05, _out - _in);
        var discord = Path.Combine(_saveFolder, Path.GetFileNameWithoutExtension(_master) + "-discord.mp4");
        var start = _in;
        var end = _out;
        try
        {
            var tracks = _audio.Where(box => box.IsChecked == true).Select(box => (int)box.Tag).ToList();
            var codec = SettingsStore.Load().Codec;
            var piece = SelectionBytes(length);
            await Task.Run(() =>
                ClipExport.Fit(_ffmpeg, _encoder, _master, discord, mb * 1024L * 1024, length, tracks.Count == 0 ? null : tracks, start, end, codec, piece));
            var size = new FileInfo(discord).Length;
            await Dispatcher.InvokeAsync(() =>
            {
                ClipExport.CopyFileToClipboard(discord);
                StatusText.Text = $"Copied {Bitrate.FormatMegabytes(size)}. Click the Discord message box and press Ctrl+V.";
                AttachPlayer();
                var settings = SettingsStore.Load();
                settings.DiscordMegabytes = mb;
                SettingsStore.Save(settings);
            });
        }
        catch (Exception ex)
        {
            StatusText.Text = ex.Message;
            AttachPlayer();
        }
        finally
        {
            CopyButton.IsEnabled = true;
            _ = length;
        }
    }

    private static string Format(double seconds)
    {
        var whole = TimeSpan.FromSeconds(Math.Max(0, seconds));
        var minutes = (int)whole.TotalMinutes;
        return $"{minutes}:{whole.Seconds:00}.{whole.Milliseconds:000}";
    }
}
