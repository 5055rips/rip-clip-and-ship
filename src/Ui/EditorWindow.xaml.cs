using System.Globalization;
using System.Windows;
using System.Windows.Threading;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Image = System.Windows.Controls.Image;

namespace RipClipShip.Ui;

public partial class EditorWindow : System.Windows.Controls.UserControl
{
    private sealed class Card(LibraryClip info)
    {
        public LibraryClip Info = info;
        public string Path => Info.Path;
        public TextBlock Title { get; } = new() { VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis, FontWeight = FontWeights.SemiBold };
        public TextBlock Check { get; } = new() { Visibility = Visibility.Collapsed, Width = 22, Height = 22,
            TextAlignment = TextAlignment.Center, FontSize = 16, Margin = new Thickness(10),
            HorizontalAlignment = System.Windows.HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top };
        public Image Picture { get; } = new() { Stretch = Stretch.UniformToFill, Height = 135 };
        public TextBlock Duration { get; } = new()
        {
            Foreground = Brushes.White, FontSize = 12, FontWeight = FontWeights.SemiBold,
        };
        public ImageSource? PosterImage;
        public double Seconds;
        public CancellationTokenSource? Loading;

        public void Unload()
        {
            Loading?.Cancel();
            Loading?.Dispose();
            Loading = null;
            Picture.Source = null;
            PosterImage = null;
        }
    }


    private static readonly SemaphoreSlim ProbeSlot = new(1);

    private readonly string _ffmpeg;
    private readonly string? _ffprobe;
    private readonly EncoderKind _encoder;
    private string _saveFolder;
    private bool _keepExports;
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
    private double _grabX, _grabTime;
    private bool _applyingLimit;
    private int? _limitOverride;
    private bool _playing;
    private (double Time, int Width, int Height)? _displayedStill, _requestedStill;
    internal int DecoderOpens => _session?.Opens ?? 0;
    internal int StillRequests { get; private set; }

    private Border? _processing;
    private CancellationTokenSource? _selection;
    private readonly SemaphoreSlim _previewSlot = new(1);
    private CancellationTokenSource? _preview;
    private bool _reducedPreview;
    private PreviewSession? _session;
    private PreviewPlayback? _playback;
    private ClipMetadata? _metadata;
    private bool _closed;
    private string _codec;
    private int _limitMb;

    internal SettingsWindow Host { get; }
    private bool IsActive => Host.IsActive && IsVisible;

    public EditorWindow(SettingsWindow host, string ffmpeg, string? ffprobe, EncoderKind encoder, int discordMegabytes, string saveFolder, string codec = "H.264")
    {
        Host = host;
        _ffmpeg = ffmpeg;
        _ffprobe = ffprobe;
        _encoder = encoder;
        _defaultLimit = discordMegabytes;
        _saveFolder = saveFolder;
        _codec = codec;
        InitializeComponent();
        for (var i = 0; i < QualityMeter.Columns; i++)
            QualityMeter.Children.Add(new Border { CornerRadius = new CornerRadius(2), Margin = new Thickness(1.5, 0, 1.5, 0) });
        ApplyLimit(discordMegabytes);
        IsVisibleChanged += (_, _) =>
        {
            if (!IsVisible || _closed) return;
            if (_folderDirty) _changes?.Start();
            if (Picker.Visibility == Visibility.Visible)
                Dispatcher.InvokeAsync(RefreshCards, DispatcherPriority.Loaded);
        };
        Host.Deactivated += (_, _) =>
        {
            StopHover();
            if (_playing) SetPaused();
        };
        _scrub = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(33) };
        _scrub.Tick += (_, _) =>
        {
            // One decode in flight. Pointer events overwrite the target instead of queuing work.
            if (_preview != null || _previewSlot.CurrentCount == 0) return;
            _scrub.Stop();
            ApplySeek();
        };
        Host.Closed += (_, _) =>
        {
            StopHover();
            _closed = true;
            StopPlayback();
            foreach (var frame in _clips)
                ((Card)frame.Tag).Unload();
        };
    }

    public void AddClip(string masterPath, double fallbackSeconds, bool newest = false)
    {
        // The host's estimate may be 1 second for a reopened clip. Never use it for editing.
        AddLibraryClip(LibraryClip.Read(masterPath), newest);
    }

    internal void AddLibraryClip(LibraryClip info, bool newest = false)
    {
        var masterPath = info.Path;
        var card = new Card(info);
        card.Picture.MouseMove += (_, e) => Hover(card, e.GetPosition(card.Picture).X);
        card.Picture.MouseLeave += (_, _) => { if (_hoverCard == card) StopHover(); };
        var frame = new Border
        {
            Width = 240,
            Margin = new Thickness(0, 0, 12, 12),
            CornerRadius = new CornerRadius(7),
            Focusable = true,
            BorderThickness = new Thickness(2),
            BorderBrush = new SolidColorBrush(Color.FromRgb(0x3A, 0x3A, 0x3A)),
            Background = new SolidColorBrush(Color.FromRgb(0x23, 0x23, 0x23)),
            Cursor = System.Windows.Input.Cursors.Hand,
            Tag = card,
            ToolTip = Path.GetFileNameWithoutExtension(masterPath),
            Height = 197,
        };
        frame.KeyDown += (_, e) =>
        {
            if (e.Key is Key.Enter or Key.Space) { e.Handled = true; Choose(frame); }
        };
        // Adding a card to a partially filled row may not change the scroll extent.
        frame.Loaded += (_, _) => RefreshCard(frame);
        frame.MouseLeftButtonDown += (_, _) =>
        {
            if (frame.Child is Grid panel && panel.Children[1].IsMouseOver)
                return;
            Choose(frame);
        };
        _clips.Insert(newest ? 0 : _clips.Count, frame);
        if (newest) Rebuild();
        else QueueLibrary();
        EmptyText.Visibility = Visibility.Collapsed;
        if (ClipScroller.ViewportWidth > 0)
            ResizeCard(frame, CardWidth(ClipScroller.ViewportWidth));
    }

    // Keep offscreen cards as lightweight placeholders until they approach the viewport.
    private void PopulateCard(Border frame, Card card)
    {
        var layer = new Grid();
        var actions = ActionsButton();
        layer.Children.Add(ThumbCard(card));
        layer.Children.Add(actions);
        frame.Child = layer;
        actions.Click += (_, e) =>
        {
            e.Handled = true;
            AssignMenu(frame);
            frame.ContextMenu.PlacementTarget = actions;
            frame.ContextMenu.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom;
            frame.ContextMenu.IsOpen = true;
        };
        frame.ContextMenu = new ContextMenu();
        frame.ContextMenuOpening += (_, e) =>
        {
            if (_selecting) { e.Handled = true; return; }
            AssignMenu(frame);
        };
        frame.MouseEnter += (_, _) => { if (!_selecting) actions.Visibility = Visibility.Visible; };
        frame.MouseLeave += (_, _) => actions.Visibility = Visibility.Collapsed;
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
            else if (child is FrameworkElement heading)
                heading.Width = Math.Max(1, available - 1);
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
        if (card.Tag is Card clip)
        {
            clip.Picture.Height = Math.Max(90, (width - 4) * 9 / 21.5);
            card.Height = clip.Picture.Height + 64;
        }
        else if (card.Child is Grid grid)
            grid.Height = width * 9 / 16;
    }

    private static Button ActionsButton()
    {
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
            ToolTip = "Clip actions",
            Content = "•••",
        };
    }

    public void ShowLibrary()
    {
        EmptyText.Visibility = _clips.Count == 0 && _processing == null ? Visibility.Visible : Visibility.Collapsed;
        ShowPicker();
    }

    private void OnBack(object sender, RoutedEventArgs e)
    {
        ShowPicker();
    }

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
        if (_closed || frame.Parent != ClipStrip || !Picker.IsVisible || ClipScroller.ViewportHeight <= 0 || frame.ActualHeight == 0)
            return;
        var card = (Card)frame.Tag;
        var y = VisualTreeHelper.GetOffset(frame).Y - ClipScroller.VerticalOffset;
        if (y + 2 * frame.ActualHeight < 0 || y - frame.ActualHeight > ClipScroller.ViewportHeight)
        {
            if (card.Loading != null)
                card.Unload();
        }
        else if (card.Loading == null && !_pending.Contains(frame))
        {
            if (frame.Child == null) PopulateCard(frame, card);
            card.Loading = new CancellationTokenSource();
            _ = LoadCard(card, card.Loading.Token);
        }
    }

    private async Task LoadCard(Card card, CancellationToken token)
    {
        try
        {
            var preview = await card.Info.Preview(_ffmpeg, _ffprobe, token);
            token.ThrowIfCancellationRequested();
            var picture = await Task.Run(() => Bitmap(preview.Jpeg), token);
            if (token.IsCancellationRequested) return;
            card.Duration.Text = Clock(preview.Duration);
            card.Seconds = preview.Duration;
            card.PosterImage = card.Picture.Source = picture;
            if (_master == card.Path && Poster.Source == null)
                Poster.Source = picture;
        }
        catch (Exception)
        {
            if (!token.IsCancellationRequested)
            {
                card.Info.ClearPreview();
                card.Duration.Text = "Preview unavailable";
            }
        }
    }

    internal static BitmapImage Bitmap(byte[] jpeg)
    {
        var image = new BitmapImage();
        image.BeginInit();
        image.CacheOption = BitmapCacheOption.OnLoad;
        image.StreamSource = new MemoryStream(jpeg);
        image.EndInit();
        image.Freeze();
        return image;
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
        PositionText.Text = "";
        Poster.Source = card.Picture.Source;
        StatusText.Text = "";
        PreviewStatus.Text = "Reading clip details…";
        SetTracks(null);
        UpdateLabels();
        DrawTimeline();
        StopHover();
        Picker.Visibility = Visibility.Collapsed;
        Editor.Visibility = Visibility.Visible;

        try
        {
            ClipMetadata info;
            int detected;
            var opening = FileStamp.Read(master);
            await ProbeSlot.WaitAsync(token);
            try
            {
                (info, detected) = await Task.Run(() =>
                {
                    var metadata = AudioTracks.Inspect(_ffmpeg, _ffprobe, master);
                    return (metadata, SideBars.Detect(_ffmpeg, master, metadata, token));
                }, token);
            }
            finally
            {
                ProbeSlot.Release();
            }
            token.ThrowIfCancellationRequested();
            _openedStamp = FileStamp.Read(master);
            if (_openedStamp != opening) throw new IOException("The recording changed. Please reopen it.");
            _sourceBytes = _openedStamp.Bytes;
            _out = _duration = info.Duration;
            _metadata = info;
            _detectedSide = detected;
            CropBars.Visibility = detected > 0 ? Visibility.Visible : Visibility.Collapsed;
            CropBars.IsChecked = detected > 0;
            _scrub.Interval = TimeSpan.FromMilliseconds(_reducedPreview ? 80 : 33);
            _session = new PreviewSession(_ffmpeg, master, info, _encoder == EncoderKind.Nvenc);
            card.Duration.Text = Clock(_duration);
            SetTracks(info.Tracks);
            RestoreEdit();
            FitPreview();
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

    private int _detectedSide;
    private int SideCrop => CropBars.IsChecked == true ? _detectedSide : 0;

    private void OnCropBars(object sender, RoutedEventArgs e)
    {
        DiscardPreparation();
        StatusText.Text = "";
        FitPreview();
        UpdateLabels();
    }

    private void OnPreviewSize(object sender, SizeChangedEventArgs e) => FitPreview();

    private void FitPreview()
    {
        if (Poster == null || CropBars == null) return;
        var w = Poster.ActualWidth;
        var h = Poster.ActualHeight;
        if (SideCrop == 0 || _metadata == null || w <= 0 || h <= 0)
        {
            Poster.Clip = null;
            Poster.RenderTransform = Transform.Identity;
            return;
        }
        // The Image is already uniformly fitted. Zoom only as far as both
        // edges of the remaining picture can fit, including on wide monitors.
        var inset = w * SideCrop / _metadata.Width;
        var visible = w - 2 * inset;
        Poster.Clip = new RectangleGeometry(new Rect(inset, 0, visible, h));
        var zoom = Math.Min(PreviewArea.ActualWidth / visible, PreviewArea.ActualHeight / h);
        Poster.RenderTransform = new ScaleTransform(zoom, zoom);
    }

    private void SetEditing(bool enabled)
    {
        CropBars.IsEnabled = TimeRow.IsEnabled = PreviousFrame.IsEnabled = NextFrame.IsEnabled = ResetTrim.IsEnabled = enabled;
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
        if (!_closed) RememberEdit();
        DiscardPreparation();
        SetPaused();
        _metadata = null;
        _detectedSide = 0;
        CropBars.Visibility = Visibility.Collapsed;
        FitPreview();
        if (_session is { } previous)
        {
            _session = null;
            _ = ReleaseSession(previous);
        }
        _selection?.Cancel();
        _selection?.Dispose();
        _selection = null;
        _master = "";
        _drag = 0;
        Timeline.ReleaseMouseCapture();
        _displayedStill = null;
        Poster.Source = null;
    }

    private async Task ReleaseSession(PreviewSession session)
    {
        // Never free a decoder while the worker is reading or waiting for the UI.
        await _previewSlot.WaitAsync().ConfigureAwait(false);
        try { await Task.Run(session.Dispose).ConfigureAwait(false); }
        finally { _previewSlot.Release(); }
    }

    private void CancelPreview()
    {
        _scrub.Stop();
        _requestedStill = null;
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

    private void ShowStatusDetails(object sender, RoutedEventArgs e)
    {
        var text = StatusText.Text.Length > 0 ? StatusText.Text : PreviewStatus.Text;
        if (text.Length == 0) return;
        var dialog = new AppDialog(Host, "Clip details", text);
        dialog.CopyAction.Content = "Copy details";
        dialog.CopyAction.Visibility = Visibility.Visible;
        dialog.CopyAction.Click += (_, _) => dialog.DialogResult = true;
        if (dialog.ShowDialog() == true)
        {
            try { System.Windows.Clipboard.SetText(text); }
            catch (System.Runtime.InteropServices.COMException ex)
            {
                AppDialog.ShowMessage(Host, ex.Message, "Clipboard unavailable");
            }
        }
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

        if (Picker.IsVisible && _selecting && _pending.Length == 0 && e.Key == Key.Escape)
        {
            ToggleSelection(sender, e);
            e.Handled = true;
            return;
        }
        if (Editor.Visibility != Visibility.Visible || e.OriginalSource is TextBox) return;
        if (e.Key == Key.Space)
        {
            e.Handled = true;
            if (!e.IsRepeat) TogglePlay();
            return;
        }
        if (!Timeline.IsEnabled || _drag != 0 || Keyboard.Modifiers is not (ModifierKeys.None or ModifierKeys.Shift)) return;
        var step = Keyboard.Modifiers == ModifierKeys.Shift ? 1 : FrameSeconds;
        switch (e.Key)
        {
            case Key.Left: SeekPaused(_needle - step); break;
            case Key.Right: SeekPaused(_needle + step); break;
            case Key.Home: SeekPaused(_in); break;
            case Key.End: SeekPaused(_out); break;
            case Key.I: SetBoundary(true, _needle); break;
            case Key.O: SetBoundary(false, _needle); break;
            default: return;
        }
        e.Handled = true;
    }

    private void OnPlay(object sender, RoutedEventArgs e) => TogglePlay();

    private void TogglePlay()
    {
        if (CancelCopy.Visibility == Visibility.Visible || !PlayButton.IsEnabled || _selection == null || _drag != 0)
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
        var start = Math.Min(_needle, Math.Max(0, _duration - FrameSeconds));
        var end = _out;
        PreviewStatus.Text = "";
        var detail = still && _drag == 0;
        (int width, int height) dimensions;
        try { dimensions = PreviewDecoder.Size(info, still, _reducedPreview, detail); }
        catch (FfmpegException ex) { PreviewFailed(ex.Message); return; }
        var (width, height) = dimensions;
        var key = (start, width, height);
        // A smaller drag frame at this time must not suppress the detailed still.
        if (still && _displayedStill == key && Poster.Source is WriteableBitmap) return;
        if (still)
        {
            _requestedStill = key;
            StillRequests++;
            if (_session?.Failure != null)
                _scrub.Interval = TimeSpan.FromMilliseconds(_reducedPreview ? 200 : 120);
        }
        using var request = CancellationTokenSource.CreateLinkedTokenSource(_selection.Token);
        _preview = request;
        var token = request.Token;
        var playback = _playback = new PreviewPlayback(_ffmpeg, _master, info, _encoder, SelectedAudio(), _reducedPreview, _session, detail);
        try
        {
            void Present(byte[] pixels, double position) => Dispatcher.Invoke(() =>
            {
                token.ThrowIfCancellationRequested();
                if (Poster.Source is not WriteableBitmap bitmap ||
                    bitmap.PixelWidth != width || bitmap.PixelHeight != height)
                {
                    bitmap = new WriteableBitmap(width, height, 96, 96, PixelFormats.Bgr32, null);
                    Poster.Source = bitmap;
                }
                bitmap.WritePixels(new Int32Rect(0, 0, width, height), pixels, width * 4, 0);
                _displayedStill = still ? key : null;
                PreviewStatus.Text = "";
                if (!still)
                {
                    _needle = position;
                    DrawPlayhead();
                }
            }, DispatcherPriority.Render, token);

            // Release on the worker even if the window dispatcher is closing.
            await Task.Run(async () =>
            {
                await _previewSlot.WaitAsync(token).ConfigureAwait(false);
                try
                {
                    token.ThrowIfCancellationRequested();
                    playback.Run(start, end, still, Present, token);
                }
                finally { _previewSlot.Release(); }
            }, token);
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
            SetPaused();
            _needle = _out;
            DrawPlayhead();
        }
    }

    private void OnPreset(object sender, RoutedEventArgs e)
    {
        var mb = sender == Size20 ? 20 : sender == Size50 ? 50 : 100;
        _limitOverride = mb;
        ApplyLimit(mb);
    }

    private void OnSizeChanged(object sender, TextChangedEventArgs e)
    {
        if (_applyingLimit) return;
        int.TryParse(SizeBox.Text, NumberStyles.None, CultureInfo.InvariantCulture, out var mb);
        _limitOverride = ValidOverride(mb);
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

    internal void SetSharing(AppSettings settings)
    {
        if (_reducedPreview != settings.ReducedPreview)
        {
            _displayedStill = null;
            _reducedPreview = settings.ReducedPreview;
            _scrub.Interval = TimeSpan.FromMilliseconds(_reducedPreview ? 80 : 33);
            if (_metadata != null && _selection != null) ApplySeek();
        }
        if (_keepExports != settings.SaveDiscordExports || _saveFolder != settings.SaveFolder)
        {
            DiscardPreparation();
            _keepExports = settings.SaveDiscordExports;
            var moved = _saveFolder != settings.SaveFolder;
            _saveFolder = settings.SaveFolder;
            if (moved && _changes != null)
            {
                WatchFolder();
                _changes.Start();
            }
        }
        if (_defaultLimit != settings.DiscordMegabytes)
        {
            _defaultLimit = settings.DiscordMegabytes;
            if (_limitOverride == null) ApplyLimit(_defaultLimit);
        }
    }

    internal void SetExportCodec(string codec)
    {
        if (_codec == codec) return;
        DiscardPreparation();
        _codec = codec;
        if (SizeControls.IsEnabled)
            UpdateLabels();
    }

    private void OnTimelineSize(object sender, SizeChangedEventArgs e) => DrawTimeline();

    private void OnTimelineDown(object sender, MouseButtonEventArgs e)
    {
        if (TimeRow.IsKeyboardFocusWithin) Keyboard.ClearFocus();
        if (_duration <= 0 || !Timeline.CaptureMouse())
            return;
        BeginScrub(e.GetPosition(Timeline).X);
    }

    internal void BeginScrub(double x)
    {
        _drag = Hit(x);
        if (_drag == 0)
            _drag = 3;
        SetPaused();
        if (_drag != 3)
        {
            _grabX = x;
            _grabTime = _drag == 1 ? _in : _out;
        }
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
        if (_drag != 0) MoveHandle(e.GetPosition(Timeline).X);
        Timeline.ReleaseMouseCapture();
    }

    private void OnTimelineLostCapture(object sender, MouseEventArgs e) => EndScrub();

    internal void EndScrub()
    {
        if (_drag == 0)
            return;
        var wasTrimming = _drag != 3;
        _drag = 0;
        if (wasTrimming) UpdateLabels();
        // Keep a matching in-flight read. Otherwise cancel stale work and seek to the exact drop point.
        _scrub.Stop();
        if (_preview != null && _metadata is { Width: >= 2, Height: >= 2 } info && _requestedStill is { } request)
        {
            var size = PreviewDecoder.Size(info, still: true, detail: true);
            if (request == (Math.Min(_needle, Math.Max(0, _duration - FrameSeconds)), size.Width, size.Height)) return;
        }
        ApplySeek();
    }

    private int Hit(double x)
    {
        var width = Math.Max(1, Timeline.ActualWidth);
        if (_duration <= 0)
            return 0;
        var left = TimelineX(_in);
        var right = TimelineX(_out);
        if (x >= left - 14 && x <= left) return 1;
        if (x >= right && x <= right + 14) return 2;
        return HitTrim(x, left, right, width);
    }

    internal static int HitTrim(double x, double start, double end, double width)
    {
        if (x < start - 12 || x > end + 12) return 0;
        if (end - start <= 12)
        {
            // Split a shared target, leaving a usable half at either screen edge.
            var margin = Math.Min(6, width / 2);
            return x < Math.Clamp((start + end) / 2, margin, width - margin) ? 1 : 2;
        }
        var left = Math.Abs(x - start);
        var right = Math.Abs(x - end);
        return Math.Min(left, right) > 12 ? 0 : left <= right ? 1 : 2;
    }

    internal static double DragTime(double time, double delta, double width, double duration) =>
        Math.Clamp(time + delta / width * duration, 0, duration);

    internal void MoveHandle(double x)
    {
        var width = TrackWidth;
        var seconds = _drag == 3 ? Math.Clamp((x - 14) / width * _duration, 0, _duration)
            : DragTime(_grabTime, x - _grabX, width, _duration);
        var previous = (_in, _out);
        var minSpan = MinSpan;
        if (_drag == 1)
            _in = Math.Min(seconds, Math.Max(0, _out - minSpan));
        else if (_drag == 2)
            _out = Math.Max(seconds, Math.Min(_duration, _in + minSpan));

        if (_drag == 1 && _out < _in + minSpan)
            _out = Math.Min(_duration, _in + minSpan);
        _needle = _drag switch
        {
            2 => _out,
            3 => seconds,
            _ => _in,
        };
        if (!_scrub.IsEnabled) _scrub.Start();
        if (previous != (_in, _out))
        {
            DiscardPreparation();
            StatusText.Text = "";
            // Keep pointer feedback immediate. Resolve bitrate, quality and size on release.
            UpdateTrimTimes();
        }
        DrawTimeline();
    }

    private void UpdateTrimTimes()
    {
        if (_drag != 2) InText.Text = Format(_in);
        if (_drag != 1) OutText.Text = Format(_out);
        LengthText.Text = $"{_out - _in:0.###}s selected";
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
        UpdateTrimTimes();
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
        AudioLabel.Text = hasAudio ? "Audio" : "Silent clip";
        if (DiscordEstimate.Calculate(_metadata, piece, length, full, cap, _codec, hasAudio, SideCrop) is not { } estimate)
        {
            ShowLimitError("This selection won’t fit. Shorten the clip or raise the upload limit.");
            return;
        }

        LimitError.Visibility = Visibility.Collapsed;
        QualityRow.Visibility = Visibility.Visible;
        CopyButton.IsEnabled = SizeControls.IsEnabled;
        ExportSize.Text = $"{_limitMb} MB max ↗";
        LimitLink.ToolTip = (piece > 0 && piece < cap ? $"Estimated export: ~{Bitrate.FormatMegabytes(piece)}. " : "") +
            "Change the default Discord limit in Storage & Sharing.";
        ResolutionText.Text = estimate.Width > 0 && estimate.Height > 0 ? $"{estimate.Width} × {estimate.Height}" : "Unknown";
        FpsText.Text = estimate.Fps > 0 ? $"Up to {estimate.Fps:0} fps" : "Original";
        BitrateText.Text = estimate.VideoBits > 0 ? $"{estimate.VideoBits / 1_000_000d:0.00} Mbps" : "Original";
        ShowQuality(estimate.Quality);
    }

    private void ShowLimitError(string message)
    {
        DiscardPreparation();
        ExportSize.Text = _limitMb is >= 1 and <= 1024 ? $"{_limitMb} MB max ↗" : "Set limit ↗";
        LimitLink.ToolTip = "Change the default Discord limit in Storage & Sharing.";
        ResolutionText.Text = FpsText.Text = "Unavailable";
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
        BeforeTrim.Height = AfterTrim.Height = SelectionRange.Height = InHandle.Height = OutHandle.Height = Playhead.Height = _duration > 0 ? height : 0;
        if (width < 2 || _duration <= 0)
            return;
        var x0 = TimelineX(_in);
        var x1 = TimelineX(_out);
        BeforeTrim.Width = x0;
        AfterTrim.Width = Math.Max(0, width - x1);
        Canvas.SetLeft(AfterTrim, x1);
        SelectionRange.Width = Math.Max(1, x1 - x0);
        Canvas.SetLeft(SelectionRange, x0);
        Canvas.SetLeft(InHandle, x0 - 14);
        Canvas.SetLeft(OutHandle, x1);
        DrawPlayhead();
    }

    private void DrawPlayhead()
    {
        if (_duration <= 0) return;
        Canvas.SetLeft(Playhead, TimelineX(_needle) - 1);
        PositionText.Text = $"{Format(_needle)}  /  {Format(_duration)}";
    }

    private DiscordPreparation? _discord;
    private FileStamp _openedStamp;

    // Created exclusively by OnCopy. Keep a completed export for repeated copies.
    internal bool HasCopyJob => _discord != null;

    private void DiscardPreparation()
    {
        _discord?.Dispose();
        _discord = null;
    }

    private DiscordPreparation GetCopyJob()
    {
        var tracks = _tracksKnown ? SelectedAudio() : null;
        var request = new DiscordRequest(_master, _openedStamp, _duration, _in, _out, _codec,
            _limitMb * 1024L * 1024, SelectionBytes(_out - _in),
            tracks == null ? null : string.Join(',', tracks),
            DiscordRequest.Unchanged(_metadata!, _codec, tracks), _metadata!.CanDecodeOnGpu, SideCrop);
        if (_discord != null && _discord.Request == request && _discord.Reusable) return _discord;
        DiscardPreparation();
        return _discord = new DiscordPreparation(request, _ffmpeg, _encoder,
            _keepExports ? _saveFolder : DiscordCopies.Cache, temporary: !_keepExports);
    }

    private async void OnCopy(object sender, RoutedEventArgs e)
    {
        if (_drag != 0 || _selection == null || !CopyButton.IsEnabled || _duration <= 0 || _out <= _in)
            return;
        SetPaused();
        CancelCopy.IsEnabled = true;
        CancelCopy.Visibility = Visibility.Visible;
        CopyButton.Visibility = Visibility.Hidden;
        EditorNav.IsEnabled = LimitLink.IsEnabled = false;
        var token = _selection.Token;
        SetEditing(false);
        var elapsed = Stopwatch.StartNew();
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(400) };
        try
        {
            var job = GetCopyJob();
            StatusText.Text = job.Status(elapsed.Elapsed);
            timer.Tick += (_, _) =>
            {
                if (!token.IsCancellationRequested && _discord == job)
                    StatusText.Text = job.Status(elapsed.Elapsed);
            };
            timer.Start();
            var output = await job.Publish();
            token.ThrowIfCancellationRequested();
            if (job != _discord || !job.Reusable)
                throw new IOException("Export settings or the file changed. Try copying again.");
            var size = new FileInfo(output).Length;
            if (size <= 0 || size > job.Request.Cap) throw new IOException("Check the upload limit.");
            ClipExport.CopyFileToClipboard(output);
            ClipHealth.Shared(job, _ffmpeg, output, size);
            StatusText.Text = $"Copied {Bitrate.FormatMegabytes(size)}. Press Ctrl+V in Discord to paste.";

        }
        catch (Exception ex)
        {
            if (!token.IsCancellationRequested)
            {
                DiscardPreparation();
                StatusText.Text = CancelCopy.IsEnabled ? "Copy failed: " + ex.Message : "Export cancelled.";
            }
        }
        finally
        {
            timer.Stop();
            CancelCopy.Visibility = Visibility.Collapsed;
            CopyButton.Visibility = Visibility.Visible;
            EditorNav.IsEnabled = LimitLink.IsEnabled = true;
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
