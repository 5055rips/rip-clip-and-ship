using System.Globalization;
using System.Windows;
using System.Windows.Threading;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Image = System.Windows.Controls.Image;

namespace RipClipShip.Ui;

public partial class EditorWindow : ToolWindow
{
    private sealed class Card(string path)
    {
        public string Path { get; } = path;
        public Image Picture { get; } = new() { Stretch = Stretch.Uniform, Height = 135 };
        public TextBlock Duration { get; } = new()
        {
            HorizontalAlignment = System.Windows.HorizontalAlignment.Center,
            Foreground = new SolidColorBrush(Color.FromRgb(0x9A, 0x9A, 0x9A)),
            FontSize = 12,
            Margin = new Thickness(0, 2, 0, 0),
        };
        public CancellationTokenSource? Loading;
        public double Aspect = 9d / 16;

        public void Unload()
        {
            Loading?.Cancel();
            Loading?.Dispose();
            Loading = null;
            Picture.Source = null;
        }
    }

    private static readonly SemaphoreSlim CardSlots = new(2);
    private static readonly SemaphoreSlim ProbeSlot = new(1);
    private static readonly SemaphoreSlim CopySlot = new(1);
    private static string? _exportingPath;
    private readonly string _ffmpeg;
    private readonly string? _ffprobe;
    private readonly EncoderKind _encoder;
    private readonly string _saveFolder;
    private readonly List<Border> _clips = [];
    private string _master = "";
    private readonly List<CheckBox> _audio = [];
    private bool _tracksKnown;
    private long _sourceBytes;
    private double _duration;
    private double _in;
    private double _out;
    private readonly DispatcherTimer _scrub;
    private double _needle;
    private int _drag;
    private bool _playing;
    private string? _pendingDelete;
    private Border? _processing;
    private CancellationTokenSource? _selection;
    private readonly SemaphoreSlim _previewSlot = new(1);
    private CancellationTokenSource? _preview;
    private PreviewPlayback? _playback;
    private ClipMetadata? _metadata;
    private bool _closed;
    private string _codec;
    private int _limitMb;

    public EditorWindow(string ffmpeg, string? ffprobe, EncoderKind encoder, int discordMegabytes, string saveFolder, string codec = "H.264")
    {
        _ffmpeg = ffmpeg;
        _ffprobe = ffprobe;
        _encoder = encoder;
        _saveFolder = saveFolder;
        _codec = codec;
        InitializeComponent();
        for (var i = 0; i < QualityMeter.Columns; i++)
            QualityMeter.Children.Add(new Border { CornerRadius = new CornerRadius(2), Margin = new Thickness(1.5, 0, 1.5, 0) });
        if (discordMegabytes is 20 or 50 or 100)
            SelectLimit(discordMegabytes);
        else
            SizeBox.Text = discordMegabytes.ToString(CultureInfo.InvariantCulture);
        _scrub = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(120) };
        _scrub.Tick += (_, _) =>
        {
            _scrub.Stop();
            ApplySeek();
        };
        Closed += (_, _) =>
        {
            _closed = true;
            StopPlayback();
            foreach (var frame in _clips)
                ((Card)frame.Tag).Unload();
        };
    }

    public void AddClip(string masterPath, double fallbackSeconds, bool newest = false)
    {
        // The host's estimate may be 1 second for a reopened clip. Never use it for editing.
        var card = new Card(masterPath);
        var trash = TrashButton();
        var layer = new Grid();
        layer.Children.Add(ThumbCard(card));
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
            Tag = card,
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
        // Adding a card to a partially filled row may not change the scroll extent.
        frame.Loaded += (_, _) => RefreshCard(frame);
        frame.MouseLeftButtonDown += (_, _) =>
        {
            if (trash.IsMouseOver)
                return;
            OpenClip(frame);
        };
        _clips.Insert(newest ? 0 : _clips.Count, frame);
        ClipStrip.Children.Insert(newest ? 0 : ClipStrip.Children.Count, frame);
        EmptyText.Visibility = Visibility.Collapsed;
        if (ClipScroller.ViewportWidth > 0)
            ResizeCard(frame, CardWidth(ClipScroller.ViewportWidth));
    }

    private void OnClipStripSize(object sender, SizeChangedEventArgs e) => LayoutClips();

    private void LayoutClips()
    {
        var available = ClipScroller.ViewportWidth;
        if (available < 40)
            available = ClipStrip.ActualWidth;
        if (available < 40)
            return;

        var width = CardWidth(available);
        foreach (var child in ClipStrip.Children)
        {
            if (child is Border card)
                ResizeCard(card, width);
        }
    }

    private static double CardWidth(double available)
    {
        const double gap = 12;
        const double ideal = 280;
        var columns = Math.Max(1, (int)Math.Floor((available + gap) / (ideal + gap)));
        var width = (available - gap * columns) / columns;
        if (width < 200 && columns > 1)
        {
            columns--;
            width = (available - gap * columns) / columns;
        }

        return Math.Max(160, width);
    }

    private static void ResizeCard(Border card, double width)
    {
        card.Width = width;
        if (card.Child is not Grid grid)
            return;
        if (card.Tag is Card clip)
            clip.Picture.Height = Math.Max(90, width * clip.Aspect);
        else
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
        RefreshCards();
    }

    private async void OnDeleteConfirm(object sender, RoutedEventArgs e)
    {
        var path = _pendingDelete;
        var frame = _clips.FirstOrDefault(f => f.Tag is Card item && string.Equals(item.Path, path, StringComparison.OrdinalIgnoreCase));
        if (string.IsNullOrEmpty(path) || frame?.Tag is not Card card)
        {
            CancelDelete();
            return;
        }

        Confirm.IsEnabled = false;
        try
        {
            if (string.Equals(_exportingPath, path, StringComparison.OrdinalIgnoreCase))
                throw new IOException("A copy of this clip is still encoding. Try again when it finishes.");
            card.Unload();
            await Task.Run(() => ClipFiles.Delete(path));
        }
        catch (Exception ex)
        {
            if (_closed)
                return;
            ConfirmError.Text = ex.Message;
            ConfirmError.Visibility = Visibility.Visible;
            return;
        }
        finally
        {
            if (!_closed)
                Confirm.IsEnabled = true;
        }

        if (_closed)
            return;
        _clips.Remove(frame);
        ClipStrip.Children.Remove(frame);
        CancelDelete();
        EmptyText.Visibility = _clips.Count == 0 && _processing == null ? Visibility.Visible : Visibility.Collapsed;
    }

    public void ShowLibrary()
    {
        EmptyText.Visibility = _clips.Count == 0 && _processing == null ? Visibility.Visible : Visibility.Collapsed;
        ShowPicker();
    }

    private void OnBack(object sender, RoutedEventArgs e) => ShowPicker();

    public void ShowPicker()
    {
        if (_selection != null)
            StopPlayback();
        Editor.Visibility = Visibility.Collapsed;
        if (Picker.Visibility != Visibility.Visible)
        {
            Picker.Visibility = Visibility.Visible;
            Dispatcher.InvokeAsync(RefreshCards, DispatcherPriority.Loaded);
        }
    }

    private void OnClipScroll(object sender, ScrollChangedEventArgs e)
    {
        if (e.ViewportWidthChange != 0)
            LayoutClips();
        RefreshCards();
    }

    // Keep decoded pictures only for the viewport and one nearby row, not the whole library.
    private void RefreshCards()
    {
        foreach (var frame in _clips)
            RefreshCard(frame);
    }

    private void RefreshCard(Border frame)
    {
        if (_closed || !Picker.IsVisible || ClipScroller.ViewportHeight <= 0 || frame.ActualHeight == 0)
            return;
        var card = (Card)frame.Tag;
        var y = VisualTreeHelper.GetOffset(frame).Y - ClipScroller.VerticalOffset;
        if (y + 2 * frame.ActualHeight < 0 || y - frame.ActualHeight > ClipScroller.ViewportHeight)
        {
            if (card.Loading != null)
                card.Unload();
        }
        else if (card.Loading == null && (Confirm.IsEnabled || _pendingDelete != card.Path))
        {
            card.Loading = new CancellationTokenSource();
            _ = LoadCard(frame, card, card.Loading.Token);
        }
    }

    private async Task LoadCard(Border frame, Card card, CancellationToken token)
    {
        try
        {
            await CardSlots.WaitAsync(token);
            try
            {
                if (card.Duration.Text.Length == 0)
                {
                    var info = await Task.Run(() => AudioTracks.Inspect(_ffmpeg, _ffprobe, card.Path), token);
                    token.ThrowIfCancellationRequested();
                    card.Duration.Text = Clock(info.Duration);
                }
                var picture = await Task.Run(() =>
                {
                    var bytes = ClipExport.Frame(_ffmpeg, card.Path, 480);
                    return bytes is { Length: > 0 } ? Bitmap(bytes) : null;
                }, token);
                if (token.IsCancellationRequested || picture == null)
                    return;
                card.Picture.Source = picture;
                card.Aspect = (double)picture.PixelHeight / picture.PixelWidth;
                ResizeCard(frame, frame.Width);
                if (_master == card.Path && Poster.Source == null)
                    Poster.Source = picture;
            }
            finally
            {
                CardSlots.Release();
            }
        }
        catch (Exception)
        {
            if (!token.IsCancellationRequested)
                card.Duration.Text = "Preview unavailable";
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

    private static StackPanel ThumbCard(Card clip)
    {
        var card = new StackPanel();
        card.Children.Add(clip.Picture);
        card.Children.Add(new TextBlock
        {
            Text = When(clip.Path),
            HorizontalAlignment = System.Windows.HorizontalAlignment.Center,
            Margin = new Thickness(0, 6, 0, 0),
        });
        card.Children.Add(clip.Duration);
        return card;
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

    private async void OpenClip(Border frame)
    {
        if (_closed || Confirm.Visibility == Visibility.Visible)
            return;
        var defaultBorder = new SolidColorBrush(Color.FromRgb(0x3A, 0x3A, 0x3A));
        foreach (var clip in _clips)
            clip.BorderBrush = defaultBorder;
        frame.BorderBrush = new SolidColorBrush(Color.FromRgb(0xD7, 0xA1, 0x5F));
        StopPlayback();
        _selection = new CancellationTokenSource();
        var token = _selection.Token;
        var card = (Card)frame.Tag;
        var master = _master = card.Path;
        _in = _out = _needle = _duration = 0;
        _sourceBytes = 0;
        SetEditing(false);
        PlayButton.IsEnabled = true;
        Poster.Source = card.Picture.Source;
        StatusText.Text = "";
        PreviewStatus.Text = "Reading clip details…";
        SetTracks(null);
        UpdateLabels();
        DrawTimeline();
        Picker.Visibility = Visibility.Collapsed;
        Editor.Visibility = Visibility.Visible;

        try
        {
            ClipMetadata info;
            await ProbeSlot.WaitAsync(token);
            try
            {
                info = await Task.Run(() => AudioTracks.Inspect(_ffmpeg, _ffprobe, master), token);
            }
            finally
            {
                ProbeSlot.Release();
            }
            token.ThrowIfCancellationRequested();
            _sourceBytes = new FileInfo(master).Length;
            _out = _duration = info.Duration;
            _metadata = info;
            card.Duration.Text = Clock(_duration);
            SetTracks(info.Tracks);
            DrawTimeline();
            SetEditing(true);

            PreviewStatus.Text = "";
            ApplySeek();
        }
        catch (Exception ex)
        {
            if (!token.IsCancellationRequested)
                PreviewFailed(ex.Message);
        }
    }

    private void SetEditing(bool enabled)
    {
        Timeline.IsEnabled = AudioPanel.IsEnabled = SizeControls.IsEnabled = CopyButton.IsEnabled = enabled;
        if (enabled)
            UpdateLabels();
    }

    private void SetTracks(IReadOnlyList<AudioTrack>? tracks)
    {
        _tracksKnown = tracks != null;
        _audio.Clear();
        AudioPanel.Children.Clear();
        AudioLabel.Visibility = tracks is { Count: > 0 } ? Visibility.Visible : Visibility.Collapsed;
        if (tracks == null)
            return;
        foreach (var track in tracks)
        {
            var box = new CheckBox
            {
                Content = track.Title,
                IsChecked = true,
                Tag = track.Index,
                Style = (Style)Editor.FindResource("TrackToggle"),
                Margin = new Thickness(0, 2, 22, 12),
            };
            box.Click += (_, _) =>
            {
                _playback?.Select(SelectedAudio());
                StatusText.Text = "";
                UpdateLabels();
            };
            _audio.Add(box);
            AudioPanel.Children.Add(box);
        }
    }

    private int[] SelectedAudio() =>
        _audio.Where(box => box.IsChecked == true).Select(box => (int)box.Tag).ToArray();

    private void StopPlayback()
    {
        SetPaused();
        _metadata = null;
        _selection?.Cancel();
        _selection?.Dispose();
        _selection = null;
        _master = "";
        _drag = 0;
        Timeline.ReleaseMouseCapture();
        Poster.Source = null;
    }

    private void CancelPreview()
    {
        _scrub.Stop();
        _preview?.Cancel();
        _preview = null;
        _playback = null;
    }

    private void SetPaused()
    {
        _playing = false;
        PlayButton.Content = "Play";
        CancelPreview();
        if (_metadata != null)
            PreviewStatus.Text = "";
    }

    private void PreviewFailed(string message)
    {
        SetPaused();
        PlayButton.IsEnabled = _metadata != null;
        PreviewStatus.Text = (_duration > 0 ? "Preview unavailable: " : "Cannot edit: ") + message;
    }

    private void OnKeyDown(object sender, KeyEventArgs e)
    {
        if (Confirm.Visibility == Visibility.Visible && Confirm.IsEnabled && e.Key == Key.Escape)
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
        if (!PlayButton.IsEnabled || _selection == null || _drag != 0)
            return;
        if (_playing)
        {
            SetPaused();
            return;
        }

        _playing = true;
        PlayButton.Content = "Pause";
        ApplySeek();
    }

    private async void ApplySeek()
    {
        // Play is allowed during the metadata probe. OpenClip will pick up
        // the latest intent and position as soon as the timeline is known.
        if (_metadata is not { } info || _selection == null)
            return;
        CancelPreview();
        var still = !_playing || _drag != 0;
        if (!still && (_needle < _in || _needle >= _out))
            _needle = _in;
        var start = Math.Min(_needle, Math.Max(0, _duration - 0.05));
        var end = _out;
        PreviewStatus.Text = still ? "Loading frame…" : "Starting playback…";
        using var request = CancellationTokenSource.CreateLinkedTokenSource(_selection.Token);
        _preview = request;
        var token = request.Token;
        var playback = _playback = new PreviewPlayback(_ffmpeg, _master, info, _encoder, SelectedAudio());
        try
        {
            var (width, height) = PreviewDecoder.Size(info);
            void Present(byte[] pixels, double position) => Dispatcher.Invoke(() =>
            {
                token.ThrowIfCancellationRequested();
                if (Poster.Source is not WriteableBitmap bitmap)
                {
                    bitmap = new WriteableBitmap(width, height, 96, 96, PixelFormats.Bgr32, null);
                    Poster.Source = bitmap;
                }
                bitmap.WritePixels(new Int32Rect(0, 0, width, height), pixels, width * 4, 0);
                PreviewStatus.Text = "";
                if (!still)
                {
                    _needle = position;
                    DrawPlayhead();
                }
            }, DispatcherPriority.Render, token);

            await _previewSlot.WaitAsync(token);
            try
            {
                await Task.Run(() => playback.Run(start, end, still, Present, token), token);
            }
            finally
            {
                _previewSlot.Release();
            }
        }
        catch (Exception ex)
        {
            if (!token.IsCancellationRequested)
                PreviewFailed(ex.Message);
            return;
        }
        finally
        {
            if (_preview == request)
            {
                _preview = null;
                _playback = null;
            }
        }
        if (!still && !token.IsCancellationRequested)
        {
            _needle = _in;
            ApplySeek();
        }
    }

    private void OnPreset(object sender, RoutedEventArgs e)
    {
        SizeBox.Clear();
        SelectLimit(sender == Size20 ? 20 : sender == Size50 ? 50 : 100);
    }

    private void OnSizeChanged(object sender, TextChangedEventArgs e)
    {
        int.TryParse(SizeBox.Text, NumberStyles.None, CultureInfo.InvariantCulture, out var mb);
        SelectLimit(mb);
    }

    private void SelectLimit(int megabytes)
    {
        _limitMb = megabytes;
        StatusText.Text = "";
        var preset = SizeBox.Text.Length == 0;
        CustomHint.Visibility = preset ? Visibility.Visible : Visibility.Collapsed;
        Highlight(Size20, preset && megabytes == 20);
        Highlight(Size50, preset && megabytes == 50);
        Highlight(Size100, preset && megabytes == 100);
        UpdateLabels();
    }

    private static void Highlight(Button button, bool on)
    {
        button.SetResourceReference(BackgroundProperty, on ? "Accent" : "Panel");
        button.Foreground = on ? Brushes.Black : (Brush)button.FindResource("Text");
        button.FontWeight = on ? FontWeights.SemiBold : FontWeights.Normal;
        System.Windows.Automation.AutomationProperties.SetItemStatus(button, on ? "Selected" : "");
    }

    internal void SetExportCodec(string codec)
    {
        _codec = codec;
        if (SizeControls.IsEnabled)
            UpdateLabels();
    }

    private void OnTimelineSize(object sender, SizeChangedEventArgs e) => DrawTimeline();

    private void OnTimelineDown(object sender, MouseButtonEventArgs e)
    {
        if (_duration <= 0 || !Timeline.CaptureMouse())
            return;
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
        Timeline.ReleaseMouseCapture();
    }

    private void OnTimelineLostCapture(object sender, MouseEventArgs e)
    {
        if (_drag == 0)
            return;
        _drag = 0;
        _scrub.Stop();
        ApplySeek();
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
        if (_drag == 3)
            CancelPreview();
        else
            SetPaused();
        _needle = _drag switch
        {
            2 => _out,
            3 => seconds,
            _ => _in,
        };
        _scrub.Start();
        if (_drag != 3)
        {
            StatusText.Text = "";
            UpdateLabels();
        }
        DrawTimeline();
    }

    private void UpdateLabels()
    {
        if (_metadata == null || _duration <= 0)
        {
            InText.Text = OutText.Text = LengthText.Text = "";
            Summary.Visibility = Visibility.Collapsed;
            return;
        }
        Summary.Visibility = Visibility.Visible;
        var length = _out - _in;
        InText.Text = Format(_in);
        OutText.Text = Format(_out);
        LengthText.Text = (length < 1 ? "<1s" : Clock(length)) + " selected";
        var piece = SelectionBytes(length);
        var full = _in == 0 && _out == _duration;
        OriginalSize.Text = (full ? "" : "~") + Bitrate.FormatMegabytes(piece);
        if (_limitMb is < 1 or > 1024)
        {
            ShowLimitError("Choose an upload limit from 1 to 1024 MB.");
            return;
        }

        var cap = _limitMb * 1024L * 1024;
        var hasAudio = !_tracksKnown || _audio.Any(box => box.IsChecked == true);
        if (DiscordEstimate.Calculate(_metadata, piece, length, full, cap, _codec, hasAudio) is not { } estimate)
        {
            ShowLimitError("This selection won’t fit. Shorten the clip or raise the upload limit.");
            return;
        }

        LimitError.Visibility = Visibility.Collapsed;
        QualityRow.Visibility = Visibility.Visible;
        CopyButton.IsEnabled = SizeControls.IsEnabled;
        ExportSize.Text = piece > 0 && piece < cap ? "~" + Bitrate.FormatMegabytes(piece) : $"{_limitMb} MB max";
        ResolutionText.Text = estimate.Width > 0 && estimate.Height > 0 ? $"{estimate.Width} × {estimate.Height}" : "Unknown";
        FpsText.Text = estimate.Fps > 0 ? $"Up to {estimate.Fps:0} fps" : "Original";
        BitrateText.Text = estimate.VideoBits > 0 ? $"{estimate.VideoBits / 1_000_000d:0.00} Mbps" : "Original";
        ShowQuality(estimate.Quality);
    }

    private void ShowLimitError(string message)
    {
        ExportSize.Text = ResolutionText.Text = FpsText.Text = "Unavailable";
        QualityRow.Visibility = Visibility.Collapsed;
        LimitError.Text = message;
        LimitError.Visibility = Visibility.Visible;
        CopyButton.IsEnabled = false;
    }

    private void ShowQuality(ExportQuality quality)
    {
        var (label, brush) = quality switch
        {
            ExportQuality.Original => ("Original", Brushes.LightGreen),
            ExportQuality.Excellent => ("Excellent", Brushes.MediumAquamarine),
            ExportQuality.High => ("High", Brushes.DarkSeaGreen),
            ExportQuality.Moderate => ("Moderate", Brushes.BurlyWood),
            ExportQuality.Low => ("Low", Brushes.SandyBrown),
            _ => ("Very low", Brushes.LightCoral),
        };
        QualityText.Text = label;
        QualityText.Foreground = brush;
        var empty = (Brush)FindResource("Line");
        for (var i = 0; i < QualityMeter.Children.Count; i++)
            ((Border)QualityMeter.Children[i]).Background = i < (int)quality ? brush : empty;
    }

    private long SelectionBytes(double length) => (long)(_sourceBytes * (length / _duration));

    private void DrawTimeline()
    {
        var width = Timeline.ActualWidth;
        var height = Timeline.ActualHeight;
        SelectionRange.Height = InHandle.Height = OutHandle.Height = Playhead.Height = _duration > 0 ? height : 0;
        if (width < 2 || _duration <= 0)
            return;
        var x0 = _in / _duration * width;
        var x1 = _out / _duration * width;
        SelectionRange.Width = Math.Max(1, x1 - x0);
        Canvas.SetLeft(SelectionRange, x0);
        Canvas.SetLeft(InHandle, Math.Clamp(x0 - 6, 0, Math.Max(0, width - 12)));
        Canvas.SetLeft(OutHandle, Math.Clamp(x1 - 6, 0, Math.Max(0, width - 12)));
        DrawPlayhead();
    }

    private void DrawPlayhead()
    {
        var width = Timeline.ActualWidth;
        Canvas.SetLeft(Playhead, Math.Clamp(_needle / _duration * width, 0, Math.Max(0, width - 2)));
    }

    private async void OnCopy(object sender, RoutedEventArgs e)
    {
        if (_selection == null || !CopyButton.IsEnabled || _duration <= 0 || _out <= _in)
            return;
        var mb = _limitMb;

        // Snapshot everything before yielding. An obsolete encode must never change the clipboard.
        var token = _selection.Token;
        var source = _master;
        var duration = _duration;
        var start = _in;
        var end = _out;
        var length = end - start;
        var piece = SelectionBytes(length);
        var cap = mb * 1024L * 1024;
        int[]? tracks = _tracksKnown ? SelectedAudio() : null;
        SetEditing(false);
        StatusText.Text = "Waiting for the previous export…";
        try
        {
            var discord = Path.Combine(_saveFolder, Path.GetFileNameWithoutExtension(source) + "-discord.mp4");
            var codec = _codec;
            string output;
            await CopySlot.WaitAsync(token);
            try
            {
                token.ThrowIfCancellationRequested();
                _exportingPath = source;
                StatusText.Text = "Preparing your Discord clip…";
                output = await Task.Run(() =>
                    ClipExport.Fit(_ffmpeg, _encoder, source, discord, cap, length, tracks, start, end, codec, piece, duration), token);
            }
            finally
            {
                _exportingPath = null;
                CopySlot.Release();
            }
            token.ThrowIfCancellationRequested();
            var size = new FileInfo(output).Length;
            if (size <= 0 || size > cap)
                throw new IOException(size <= 0 ? "The encoded file is empty." : $"The encoded file exceeds {mb} MB. Shorten the clip or raise the limit.");
            ClipExport.CopyFileToClipboard(output);
            StatusText.Text = $"Copied {Bitrate.FormatMegabytes(size)}. Press Ctrl+V in Discord to paste.";
            try
            {
                var settings = SettingsStore.Load();
                settings.DiscordMegabytes = mb;
                SettingsStore.Save(settings);
            }
            catch (Exception ex)
            {
                StatusText.Text += " Could not remember the size: " + ex.Message;
            }
        }
        catch (Exception ex)
        {
            if (!token.IsCancellationRequested)
                StatusText.Text = "Copy failed: " + ex.Message;
        }
        finally
        {
            if (!token.IsCancellationRequested)
                SetEditing(true);
        }
    }

    private static string Format(double seconds)
    {
        var whole = TimeSpan.FromSeconds(Math.Max(0, seconds));
        var minutes = (int)whole.TotalMinutes;
        return $"{minutes}:{whole.Seconds:00}.{whole.Milliseconds:000}";
    }
}
