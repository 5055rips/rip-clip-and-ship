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
    private readonly DispatcherTimer _playhead;
    private readonly DispatcherTimer _scrub;
    private double _needle;
    private bool _holding;
    private int _drag;
    private bool _playing;
    private string? _pendingDelete;
    private Border? _processing;
    private CancellationTokenSource? _selection;
    private CancellationTokenSource? _remix;
    private string? _previewVideo;
    private ClipMetadata? _metadata;
    private int[] _previewTracks = [];
    private bool _opened;
    private bool _closed;
    private readonly string _idleStatus;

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
        MarkPreset(discordMegabytes);
    }

    public void AddClip(string masterPath, double fallbackSeconds)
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
        _clips.Add(frame);
        ClipStrip.Children.Add(frame);
        EmptyText.Visibility = Visibility.Collapsed;
        if (ClipScroller.ViewportWidth > 0)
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
            await Task.Run(() =>
            {
                ClipFiles.Delete(path);
                PreviewFile.Discard(path);
            });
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
                if (_master == card.Path && !_opened)
                {
                    Poster.Source = picture;
                    Poster.Visibility = Visibility.Visible;
                }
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
        Poster.Visibility = Poster.Source == null ? Visibility.Collapsed : Visibility.Visible;
        StatusText.Text = _idleStatus;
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
            card.Duration.Text = Clock(_duration);
            SetTracks(info.Tracks);
            UpdateLabels();
            DrawTimeline();
            SetEditing(true);

            PreviewStatus.Text = "Preparing preview…";
            var playback = await Task.Run(() => PreviewFile.Ensure(_ffmpeg, _encoder, master, info, token), token);
            token.ThrowIfCancellationRequested();
            _metadata = info;
            _previewVideo = playback;
            _previewTracks = _audio.Select(box => (int)box.Tag).ToArray();
            // The user can change the mix while the picture is still being prepared.
            RefreshAudio();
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
                Foreground = Brushes.White,
                Margin = new Thickness(0, 0, 16, 0),
            };
            box.Click += (_, _) => RefreshAudio();
            _audio.Add(box);
            AudioPanel.Children.Add(box);
        }
    }

    private int[] SelectedAudio() =>
        _audio.Where(box => box.IsChecked == true).Select(box => (int)box.Tag).ToArray();

    private async void RefreshAudio()
    {
        if (_previewVideo is not { } video || _metadata is not { } info || _selection == null)
            return;
        var selected = SelectedAudio();
        var mute = _tracksKnown && selected.Length == 0;
        Player.IsMuted = mute;
        if (mute || selected.SequenceEqual(_previewTracks))
        {
            if (_remix == null && Player.Source != null)
                return;
            CancelRemix();
            OpenPreview(video, mute);
            return;
        }

        // Pause at the current needle and keep the user's play/pause intent.
        // Collapse rapid checkbox changes into a single stream copy.
        CancelRemix();
        _playhead.Stop();
        _scrub.Stop();
        _opened = _holding = false;
        ClosePlayer();
        PreviewStatus.Text = "Updating preview audio…";
        var master = _master;
        _remix = CancellationTokenSource.CreateLinkedTokenSource(_selection.Token);
        var token = _remix.Token;
        try
        {
            await Task.Delay(200, token);
            var path = await Task.Run(() => PreviewFile.Ensure(_ffmpeg, _encoder, master, info, token, video, selected), token);
            token.ThrowIfCancellationRequested();
            _previewVideo = path;
            _previewTracks = selected;
            OpenPreview(path, false);
        }
        catch (Exception ex)
        {
            if (!token.IsCancellationRequested)
                PreviewFailed(ex.Message);
        }
        finally
        {
            if (!token.IsCancellationRequested)
                CancelRemix();
        }
    }

    private void CancelRemix()
    {
        _remix?.Cancel();
        _remix?.Dispose();
        _remix = null;
    }

    private void OpenPreview(string path, bool mute)
    {
        try
        {
            MountPlayer();
            PlayButton.IsEnabled = true;
            Player.IsMuted = mute;
            Player.Source = new Uri(path);
            Player.Pause();
        }
        catch (Exception ex)
        {
            PreviewFailed(ex.Message);
        }
    }

    private void MountPlayer()
    {
        if (Player.Parent is not Grid parent)
            return;
        var index = parent.Children.IndexOf(Player);
        parent.Children.RemoveAt(index);

        var fresh = new MediaElement
        {
            LoadedBehavior = MediaState.Manual,
            UnloadedBehavior = MediaState.Manual,
            ScrubbingEnabled = true,
            Stretch = Stretch.Uniform,
            Volume = 0,
        };
        fresh.MediaOpened += OnMediaOpened;
        fresh.MediaFailed += OnMediaFailed;
        fresh.MediaEnded += OnMediaEnded;
        parent.Children.Insert(index, fresh);
        Player = fresh;
        FitPreview();
    }

    private void OnPreviewSize(object sender, SizeChangedEventArgs e) => FitPreview();

    // MediaElement reports no size until the file opens, and a resize before Play
    // is otherwise ignored. Give it the preview area so the picture stays fitted.
    private void FitPreview()
    {
        var width = PreviewHost.ActualWidth;
        var height = PreviewHost.ActualHeight;
        if (width < 1 || height < 1)
            return;
        Player.Width = width;
        Player.Height = height;
    }

    private void StopPlayback()
    {
        CancelRemix();
        _previewVideo = null;
        _metadata = null;
        _selection?.Cancel();
        _selection?.Dispose();
        _selection = null;
        _master = "";
        _holding = false;
        _opened = false;
        _drag = 0;
        _scrub.Stop();
        Timeline.ReleaseMouseCapture();
        SetPaused();
        Poster.Source = null;
        Poster.Visibility = Visibility.Collapsed;
        ClosePlayer();
    }

    private void ClosePlayer()
    {
        Player.MediaOpened -= OnMediaOpened;
        Player.MediaFailed -= OnMediaFailed;
        Player.MediaEnded -= OnMediaEnded;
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

    private void SetPaused()
    {
        _playing = false;
        PlayButton.Content = "Play";
        _playhead.Stop();
    }

    private void OnMediaOpened(object sender, RoutedEventArgs e)
    {
        if (!ReferenceEquals(sender, Player) || _selection == null || !PlayButton.IsEnabled)
            return;
        _opened = true;
        FitPreview();
        Poster.Visibility = Visibility.Collapsed;
        PreviewStatus.Text = "";
        // The proxy can be a few frames longer or shorter. Keep all edits in master time.
        if (_playing)
            PlayFrom(_needle);
        else
            ShowFrame(_needle);
    }

    private void OnMediaFailed(object? sender, ExceptionRoutedEventArgs e)
    {
        if (ReferenceEquals(sender, Player) && _selection != null)
            PreviewFailed(e.ErrorException?.Message ?? "The video could not be opened.");
    }

    private void OnMediaEnded(object sender, RoutedEventArgs e)
    {
        if (ReferenceEquals(sender, Player) && _opened && _playing)
            PlayFrom(_in);
    }

    private void PreviewFailed(string message)
    {
        _opened = false;
        _scrub.Stop();
        SetPaused();
        Player.Volume = 0;
        PlayButton.IsEnabled = false;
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
            if (!_opened)
                return;
            try
            {
                Player.Pause();
                _needle = Math.Clamp(Player.Position.TotalSeconds, 0, _duration);
                DrawTimeline();
            }
            catch (Exception ex)
            {
                PreviewFailed(ex.Message);
            }

            return;
        }

        var start = _needle;
        if (start < _in || start >= _out - 0.05)
            start = _in;

        _playing = true;
        PlayButton.Content = "Pause";
        _needle = start;
        if (_opened)
            PlayFrom(start);
    }

    private void PlayFrom(double seconds)
    {
        _needle = Math.Clamp(seconds, 0, _duration);
        _holding = false;
        _scrub.Stop();
        try
        {
            FitPreview();
            StartPlayback(Player, _needle);
            _playhead.Start();
        }
        catch (Exception ex)
        {
            PreviewFailed(ex.Message);
        }
    }

    internal static void StartPlayback(MediaElement player, double seconds)
    {
        // WPF resets the paused scrub position on its first Play, even when
        // Position already reports the requested frame. Seek after that transition.
        var seek = player.ScrubbingEnabled || Math.Abs(player.Position.TotalSeconds - seconds) > 0.01;
        player.ScrubbingEnabled = false;
        player.Play();
        if (seek)
            player.Position = TimeSpan.FromSeconds(seconds);
        player.Volume = 1;
    }

    private void ShowFrame(double seconds)
    {
        _needle = Math.Clamp(seconds, 0, _duration);
        if (!_opened)
            return;
        if (_drag != 0)
        {
            if (!_holding)
                ApplySeek();
            else if (!_scrub.IsEnabled)
                _scrub.Start();
            return;
        }

        _scrub.Stop();
        ApplySeek();
    }

    private void ApplySeek()
    {
        if (!_opened)
            return;
        try
        {
            Player.ScrubbingEnabled = true;
            Player.Volume = 0;
            if (!_holding)
                Player.Pause();
            _holding = true;
            Player.Position = TimeSpan.FromSeconds(_needle);
        }
        catch (Exception ex)
        {
            PreviewFailed(ex.Message);
        }
    }

    private void OnPlayhead()
    {
        if (!_playing || !_opened || _drag != 0)
            return;
        try
        {
            var position = Player.Position.TotalSeconds;
            if (position >= _out - 0.02)
                PlayFrom(_in);
            else
                _needle = position;
            DrawPlayhead();
        }
        catch (Exception ex)
        {
            PreviewFailed(ex.Message);
        }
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
        SetPaused();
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
        if (_duration <= 0)
        {
            InText.Text = OutText.Text = LengthText.Text = "—";
            FitText.Text = "";
            return;
        }
        var length = _out - _in;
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
        if (!int.TryParse(SizeBox.Text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var mb) || mb < 1 || mb > 1024)
        {
            StatusText.Text = "Size has to be between 1 and 1024 MB.";
            return;
        }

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
        StatusText.Text = "Waiting for the previous copy…";
        try
        {
            var discord = Path.Combine(_saveFolder, Path.GetFileNameWithoutExtension(source) + "-discord.mp4");
            var codec = SettingsStore.Load().Codec;
            string output;
            await CopySlot.WaitAsync(token);
            try
            {
                token.ThrowIfCancellationRequested();
                _exportingPath = source;
                StatusText.Text = "Encoding…";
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
            StatusText.Text = $"Copied {Bitrate.FormatMegabytes(size)}. Click the Discord message box and press Ctrl+V.";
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
