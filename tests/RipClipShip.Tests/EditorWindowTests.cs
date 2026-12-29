using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using RipClipShip.Capture;
using RipClipShip.Ui;
using Xunit;

namespace RipClipShip.Tests;

public class EditorWindowTests
{
    [Fact]
    public void LibraryCombinesGameAndTypeFilters()
    {
        var clip = new Export.LibraryClip("a.mp4", 1, DateTime.UtcNow, "id",
            new Export.ClipLabel("Game", true, true, true));
        Assert.False(EditorWindow.Matches(clip, "Another game", 1));
        Assert.True(EditorWindow.Matches(clip, "Game", 1));
        Assert.True(EditorWindow.Matches(clip, null, 2));
        Assert.False(EditorWindow.Matches(clip, null, 3));
        Assert.False(EditorWindow.Matches(clip, null, 4));
        Assert.False(EditorWindow.Matches(clip, null, 5));
        Assert.True(EditorWindow.Matches(clip with { Path = "a-discord.mp4" }, null, 5));
    }

    // The editor also runs on Windows CI without a hardware encoder.
    private static string? SoftwareFfmpeg => Environment.GetEnvironmentVariable("RIPCLIPSHIP_EDITOR_FFMPEG");

    public sealed class EditorFactAttribute : FactAttribute
    {
        public EditorFactAttribute()
        {
            if (SoftwareFfmpeg == null && !File.Exists(NvencFactAttribute.Ffmpeg))
                Skip = "Set RIPCLIPSHIP_EDITOR_FFMPEG or RIPCLIPSHIP_TEST_FFMPEG.";
        }
    }

    [Theory]
    [InlineData(799, 797.333, 800, 2)]
    [InlineData(792, 797.333, 800, 1)]
    [InlineData(1, 0, 0.13, 1)]
    [InlineData(8, 0, 0.13, 2)]
    [InlineData(411, 400, 416, 2)]
    [InlineData(405, 400, 416, 1)]
    [InlineData(500, 0, 800, 0)]
    public void HandlesRemainReachable(double x, double start, double end, int expected) =>
        Assert.Equal(expected, EditorWindow.HitTrim(x, start, end, 800));

    [Fact]
    public void HandleMovesByPointerDeltaOnly()
    {
        Assert.Equal(123.45, EditorWindow.DragTime(123.45, 0, 800, 300));
        Assert.Equal(126.45, EditorWindow.DragTime(123.45, 8, 800, 300), 6);
        Assert.Equal(300, EditorWindow.DragTime(299, 20, 800, 300));
    }

    [Fact]
    public void OnlyValidLimitsSurviveReopening()
    {
        Assert.Null(EditorWindow.ValidOverride(0));
        Assert.Null(EditorWindow.ValidOverride(1025));
        Assert.Equal(1, EditorWindow.ValidOverride(1));
        Assert.Equal(1024, EditorWindow.ValidOverride(1024));
    }

    [Theory]
    [InlineData("1:02.500", 62.5)]
    [InlineData("5.125", 5.125)]
    [InlineData("0:00.017", 0.017)]
    public void ParsesTrimTime(string text, double expected)
    {
        Assert.True(EditorWindow.TryTimestamp(text, out var seconds));
        Assert.Equal(expected, seconds);
    }

    [Theory]
    [InlineData("1:60")]
    [InlineData("-9")]
    [InlineData("NaN")]
    [InlineData("1:2:3")]
    public void RejectsInvalidTrimTime(string text) =>
        Assert.False(EditorWindow.TryTimestamp(text, out _));

    [EditorFact]
    public async Task ProgressReplacesTheEmptyStateAndSavingDoesNotInterruptQueuedPlay()
    {
        var temp = Directory.CreateTempSubdirectory("rip-editor-");
        var ffmpeg = SoftwareFfmpeg ?? NvencFactAttribute.Ffmpeg;
        var file = Path.Combine(temp.FullName, "clip.mp4");
        try
        {
            FfmpegRun.Run(ffmpeg, ["-v", "error", "-nostdin", "-f", "lavfi", "-i",
                "testsrc2=s=320x180:r=30:d=8", "-c:v", SoftwareFfmpeg == null ? "h264_nvenc" : "mpeg4", file]);
            var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var thread = new Thread(() =>
            {
                try
                {
                    CheckEditor(ffmpeg, file);
                    done.SetResult();
                }
                catch (Exception ex) { done.SetException(ex); }
            }) { IsBackground = true };
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            await done.Task.WaitAsync(TimeSpan.FromSeconds(35));
        }
        finally { temp.Delete(true); }
    }

    // Construct the real WPF controls without starting the recorder or showing a window.
    private static void CheckEditor(string ffmpeg, string file)
    {
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(app.Dispatcher));
        app.Resources.Source = new Uri("/RipClipShip;component/Ui/Theme.xaml", UriKind.Relative);
        var host = new SettingsWindow(new AppSettings(), "Test");
        var editor = new EditorWindow(host, ffmpeg, FfmpegLocator.ProbeBeside(ffmpeg), SoftwareFfmpeg == null ? EncoderKind.Nvenc : EncoderKind.None, 20, Path.GetDirectoryName(file)!);
        try
        {
            var preferences = new SettingsWindow(new AppSettings { BufferSeconds = 75 }, "Test");
            Assert.Equal(30, preferences.ReplayGrace.SelectedValue);
            Assert.Equal("30 seconds", Assert.IsType<ComboBoxItem>(preferences.ReplayGrace.SelectedItem).Content);
            preferences.ReplayGrace.SelectedValue = 75;
            Assert.True(preferences.SaveButton.IsEnabled);
            preferences.BufferBox.Text = "45";
            Assert.Equal(45, preferences.ReplayGrace.SelectedValue);
            preferences.ReplayGrace.SelectedValue = 0;
            preferences.BufferBox.Text = "300";
            Assert.Equal(0, preferences.ReplayGrace.SelectedValue);
            preferences.BufferBox.Text = "75";
            preferences.ReplayGrace.SelectedValue = 30;
            Assert.False(preferences.SaveButton.IsEnabled);
            preferences.Close();
            editor.ShowProcessing(8);
            editor.ShowLibrary();
            Assert.Equal(Visibility.Collapsed, editor.EmptyText.Visibility);
            var card = Assert.IsType<Border>(Assert.Single(editor.ClipStrip.Children.Cast<UIElement>()));
            Assert.False(card.IsHitTestVisible);
            var label = Assert.IsType<TextBlock>(((Grid)card.Child).Children[0]);
            Assert.Contains("8", label.Text);
            editor.ShowProcessing(0);
            Assert.Contains("Saving", label.Text);
            editor.ClearProcessing();
            Assert.Equal(Visibility.Visible, editor.EmptyText.Visibility);

            host.LibraryPage.Content = editor;
            host.SetCaptureStatus("Capturing Path of Exile 2", true);
            var footer = (DockPanel)host.CaptureStatusText.Parent;
            (double Height, double Label, double Dot) MeasureFooter()
            {
                footer.Measure(new Size(870, double.PositiveInfinity));
                footer.Arrange(new Rect(0, 0, 870, footer.DesiredSize.Height));
                return (footer.ActualHeight, host.CaptureStatusText.TranslatePoint(new Point(), footer).Y,
                    host.RecordingDot.TranslatePoint(new Point(), footer).Y);
            }
            host.LibraryPage.IsSelected = true;
            var clipsFooter = MeasureFooter();
            Assert.True(host.LibraryPage.IsSelected);
            editor.Navigate = host.FromEditor;
            host.GeneralPage.IsSelected = true;
            Assert.True(host.GeneralPage.IsSelected);
            Assert.Equal(clipsFooter, MeasureFooter());
            host.LibraryPage.IsSelected = true;
            Assert.Same(editor, host.Pages.SelectedContent);
            Assert.Null(editor.FindName("PickerManageButton"));
            Assert.Null(editor.FindName("ManageButton"));
            Assert.Equal(Visibility.Visible, editor.Picker.Visibility);
            editor.Picker.Measure(new Size(660, 440));
            editor.Picker.Arrange(new Rect(0, 0, 660, 440));
            Assert.Null(editor.FindName("PickerSettingsButton"));
            Assert.True(editor.SortClips.TranslatePoint(new Point(), editor.Picker).Y >= editor.PickerNav.ActualHeight);

            foreach (var control in new FrameworkElement[] { editor.GameFilter, editor.ClipKind,
                         editor.SortClips, editor.SelectMode })
            {
                Assert.Equal(148, control.ActualWidth);
                Assert.Equal(36, control.ActualHeight);
                Assert.Equal(editor.SelectMode.TranslatePoint(new Point(), editor.Picker).Y,
                    control.TranslatePoint(new Point(), editor.Picker).Y);
            }
            Assert.True(editor.ClipKind.TranslatePoint(new Point(148, 0), editor.Picker).X <=
                        editor.SortClips.TranslatePoint(new Point(), editor.Picker).X);
            editor.AddClip("old.mp4", 1);
            editor.ShowProcessing(0);
            editor.AddSavedClip(file, 8);
            var cards = editor.ClipStrip.Children.OfType<Border>().ToArray();
            Assert.Equal(2, cards.Length);
            editor.ClipKind.SelectedIndex = 1;
            Assert.Empty(editor.ClipStrip.Children.OfType<Border>());
            editor.ClipKind.SelectedIndex = 0;
            editor.ShowUpdate(true);
            Assert.Equal(Visibility.Visible, editor.PickerSettingsButtonUpdate.Visibility);
            Assert.Equal(Visibility.Visible, editor.SettingsButtonUpdate.Visibility);
            editor.ShowUpdate(false);
            var latest = cards[0];
            Assert.Equal("clip", latest.ToolTip);
            static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Click(editor.SelectMode);
            Click(editor.SelectAllClips);
            Assert.Contains("2 selected   \u00B7", editor.SelectedSize.Text);
            host.GeneralPage.IsSelected = true;
            Assert.True(host.GeneralPage.IsSelected);
            host.LibraryPage.IsSelected = true;
            Assert.Same(editor, host.Pages.SelectedContent);
            Assert.Contains("2 selected   \u00B7", editor.SelectedSize.Text);
            Click(editor.DeleteSelected);
            Assert.Equal(Visibility.Visible, editor.Confirm.Visibility);
            Click(editor.CancelRecycle);
            Assert.True(File.Exists(file));
            Click(editor.ClearSelectionButton);
            Assert.False(editor.DeleteSelected.IsEnabled);
            Click(editor.SelectMode);
            latest.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left)
                { RoutedEvent = UIElement.MouseLeftButtonDownEvent });
            editor.PlayButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Equal("Pause", editor.PlayButton.Content);
            editor.Timeline.Measure(new Size(800, 48));
            editor.Timeline.Arrange(new Rect(0, 0, 800, 48));
            editor.ShowProcessing(0);
            editor.AddSavedClip("new.mp4", 1);
            Assert.Equal(Visibility.Visible, editor.Editor.Visibility);
            var timer = Stopwatch.StartNew();
            var frame = new DispatcherFrame();
            var tick = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(25) };
            tick.Tick += (_, _) => frame.Continue = timer.ElapsedMilliseconds < 6000 &&
                !(Canvas.GetLeft(editor.Playhead) > 15) && editor.PlayButton.Content.Equals("Pause");
            tick.Start();
            Dispatcher.PushFrame(frame);
            tick.Stop();
            Assert.True(Canvas.GetLeft(editor.Playhead) > 15, editor.PreviewStatus.Text);
            Assert.IsType<WriteableBitmap>(editor.Poster.Source);
            host.RecordingPage.IsSelected = true;
            Assert.Equal("Play", editor.PlayButton.Content);
            Assert.Equal(Visibility.Visible, host.SaveButton.Visibility);
            host.LibraryPage.IsSelected = true;
            Assert.Equal(Visibility.Hidden, host.SaveButton.Visibility);
            Assert.Equal(Visibility.Visible, editor.Editor.Visibility);
            Assert.Same(editor, host.Pages.SelectedContent);
            editor.BeginScrub(120);
            byte[] Snapshot()
            {
                var image = Assert.IsType<WriteableBitmap>(editor.Poster.Source);
                var pixels = new byte[image.PixelWidth * image.PixelHeight * 4];
                image.CopyPixels(pixels, image.PixelWidth * 4, 0);
                return pixels;
            }
            var initial = Snapshot();
            bool sawStatus = false;
            var drag = new DispatcherFrame();
            var motion = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(25) };
            int moves = 0;
            timer.Restart();
            motion.Tick += (_, _) =>
            {
                editor.MoveHandle(120 + (++moves % 60) * 8);
                sawStatus |= editor.PreviewStatus.Text.Length != 0 || editor.StatusText.Text.Length != 0;
                drag.Continue = timer.ElapsedMilliseconds < 4000 &&
                    (moves < 6 || Snapshot().SequenceEqual(initial));
            };
            motion.Start();
            Dispatcher.PushFrame(drag);
            motion.Stop();
            editor.EndScrub();
            Assert.True(moves >= 6 && timer.ElapsedMilliseconds < 4000,
                "The preview did not complete a frame during continuous dragging.");
            Assert.False(sawStatus);
            CheckSummary(editor);
            editor.BeginScrub(0);
            editor.MoveHandle(180);
            editor.EndScrub();
            editor.BeginScrub(Canvas.GetLeft(editor.OutHandle) + 7);
            editor.MoveHandle(640);
            editor.EndScrub();
            Assert.NotEqual("0:08.000", editor.OutText.Text);
            var before = (editor.InText.Text, editor.OutText.Text);
            editor.BeginScrub(Canvas.GetLeft(editor.InHandle) + 4);
            editor.EndScrub();
            Assert.Equal(before, (editor.InText.Text, editor.OutText.Text));
            editor.SizeBox.Text = "37";
            editor.SetSharing(new AppSettings { DiscordMegabytes = 50 });
            Assert.Equal("37", editor.SizeBox.Text);
            var idle = new DispatcherFrame();
            var settle = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1200) };
            settle.Tick += (_, _) => idle.Continue = false;
            settle.Start();
            Dispatcher.PushFrame(idle);
            settle.Stop();
            // The shared build should reuse a single decoder through the drag.
            if (File.Exists(Path.Combine(Path.GetDirectoryName(ffmpeg)!, "avformat-62.dll")))
                Assert.InRange(editor.DecoderOpens, 1, 2);
            var stillCount = editor.StillRequests;
            editor.BeginScrub(Canvas.GetLeft(editor.InHandle) + 7);
            editor.EndScrub();
            Assert.Equal(stillCount, editor.StillRequests);
            Click(editor.ResetTrim);
            Assert.Equal("0:00.000", editor.InText.Text);
            Assert.Equal("0:08.000", editor.OutText.Text);
            Assert.True(Canvas.GetLeft(editor.InHandle) >= 0);
            Assert.True(Canvas.GetLeft(editor.OutHandle) + editor.OutHandle.Width <= editor.Timeline.ActualWidth);
            Assert.Equal(System.Windows.Input.Cursors.Arrow, editor.Timeline.Cursor);
            Click(editor.NextFrame);
            Assert.StartsWith("0:00.033", editor.PositionText.Text);
            Click(editor.PreviousFrame);
            Assert.StartsWith("0:00.000", editor.PositionText.Text);
            using var source = new System.Windows.Interop.HwndSource(new System.Windows.Interop.HwndSourceParameters("Key test") { WindowStyle = 0 });
            foreach (var frameButton in new[] { editor.NextFrame, editor.PreviousFrame })
            {
                Click(frameButton);
                var space = new KeyEventArgs(Keyboard.PrimaryDevice, source, 0, Key.Space)
                    { RoutedEvent = Keyboard.PreviewKeyDownEvent };
                frameButton.RaiseEvent(space);
                Assert.True(space.Handled);
                Assert.Equal("Pause", editor.PlayButton.Content);
                Click(editor.PlayButton);
            }
            editor.SetSharing(new AppSettings { ReducedPreview = true, DiscordMegabytes = 50 });
            Assert.False(editor.HasCopyJob);
            Assert.Empty(editor.StatusText.Text);
            Assert.Empty(editor.PreviewStatus.Text);
            editor.Editor.UpdateLayout();
            Assert.Equal(Visibility.Hidden, editor.ClipDetails.Visibility);
            editor.PreviewStatus.Text = "Preparing";
            Assert.Equal(Visibility.Visible, editor.ClipDetails.Visibility);
            editor.PreviewStatus.Text = "";
            Assert.True(editor.CopyButton.IsEnabled);
            // A changed source must be validated on click without publishing to the clipboard.
            File.SetLastWriteTimeUtc(file, File.GetLastWriteTimeUtc(file).AddMinutes(-2));
            Click(editor.CopyButton);
            Assert.StartsWith("Copy failed: The recording changed", editor.StatusText.Text);
            editor.ShowLibrary();
            Assert.Null(editor.Poster.Source);
            Assert.Equal("Play", editor.PlayButton.Content);
            // Back must release the original asynchronously, without blocking the UI.
            Assert.True(SpinWait.SpinUntil(() =>
            {
                try
                {
                    using var handle = File.Open(file, FileMode.Open, FileAccess.Read, FileShare.None);
                    return true;
                }
                catch (IOException) { return false; }
            }, TimeSpan.FromSeconds(2)));
        }
        finally
        {
            host.Close();
            app.Shutdown();
        }
    }

    private static void CheckSummary(EditorWindow editor)
    {
        if (SoftwareFfmpeg == null) Assert.Equal("Original", editor.QualityText.Text);
        Assert.Equal("320 × 180", editor.ResolutionText.Text);
        // MPEG-4 requires conversion at the selected budget. H.264 can pass through.
        Assert.Equal(SoftwareFfmpeg == null ? "Up to 30 fps" : "Up to 24 fps", editor.FpsText.Text);
        Assert.Equal(5, editor.QualityMeter.Children.Count);
        Assert.Equal(Visibility.Collapsed, editor.AudioLabel.Visibility);
        Assert.Equal(Visibility.Visible, editor.CustomHint.Visibility);
        editor.SizeBox.Text = "1025";
        Assert.False(editor.CopyButton.IsEnabled);
        Assert.Equal(Visibility.Visible, editor.LimitError.Visibility);
        Assert.Equal(Visibility.Collapsed, editor.QualityRow.Visibility);
        editor.SizeBox.Text = "75";
        Assert.True(editor.CopyButton.IsEnabled);
        Assert.Equal(Visibility.Collapsed, editor.CustomHint.Visibility);
        editor.Size50.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.Empty(editor.SizeBox.Text);
        Assert.Equal(Visibility.Collapsed, editor.LimitError.Visibility);
        Assert.Equal(Visibility.Visible, editor.QualityRow.Visibility);
        editor.SetExportCodec("AV1");
        Assert.NotEqual("Original", editor.QualityText.Text);
        Assert.EndsWith(" Mbps", editor.BitrateText.Text);
        foreach (var size in new[] { new Size(660, 440), new Size(900, 620) })
        {
            editor.Editor.Measure(size);
            editor.Editor.Arrange(new Rect(size));
            Assert.True(editor.Poster.ActualHeight > 80, $"Preview height {editor.Poster.ActualHeight} at {size}");
            Assert.True(editor.CopyButton.TranslatePoint(new Point(0, editor.CopyButton.ActualHeight), editor.Editor).Y <= size.Height);
            Assert.True(editor.QualityText.TranslatePoint(new Point(editor.QualityText.ActualWidth, 0), editor.Editor).X <
                        editor.BitrateText.TranslatePoint(new Point(0, 0), editor.Editor).X);
        }
    }

}
