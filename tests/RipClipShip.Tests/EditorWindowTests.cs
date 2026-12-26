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
    [Theory]
    [InlineData(false, false, false, true)]
    [InlineData(true, false, false, false)]
    [InlineData(false, true, false, false)]
    [InlineData(true, true, false, false)]
    [InlineData(false, false, true, false)]
    public void OnlyPrepareWhileIdle(bool playing, bool dragging, bool copying, bool expected) =>
        Assert.Equal(expected, EditorWindow.CanPrepare(playing, dragging, copying));

    [NvencFact]
    public async Task ProgressReplacesTheEmptyStateAndSavingDoesNotInterruptQueuedPlay()
    {
        var temp = Directory.CreateTempSubdirectory("rip-editor-");
        var ffmpeg = NvencFactAttribute.Ffmpeg;
        var file = Path.Combine(temp.FullName, "clip.mp4");
        try
        {
            FfmpegRun.Run(ffmpeg, ["-v", "error", "-nostdin", "-f", "lavfi", "-i",
                "testsrc2=s=320x180:r=30:d=8", "-c:v", "h264_nvenc", file]);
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
            await done.Task.WaitAsync(TimeSpan.FromSeconds(15));
        }
        finally { temp.Delete(true); }
    }

    // Construct the real WPF controls without starting the recorder or showing a window.
    private static void CheckEditor(string ffmpeg, string file)
    {
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(app.Dispatcher));
        app.Resources.Source = new Uri("/RipClipShip;component/Ui/Theme.xaml", UriKind.Relative);
        var editor = new EditorWindow(ffmpeg, FfmpegLocator.ProbeBeside(ffmpeg), EncoderKind.Nvenc, 20, Path.GetDirectoryName(file)!);
        try
        {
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

            editor.AddClip("old.mp4", 1);
            editor.ShowProcessing(0);
            editor.AddSavedClip(file, 8);
            var cards = editor.ClipStrip.Children.OfType<Border>().ToArray();
            Assert.Equal(2, cards.Length);
            var latest = cards[0];
            Assert.Equal("clip", latest.ToolTip);
            static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Click(editor.SelectMode);
            Click(editor.SelectAllClips);
            Assert.Contains("2 selected", editor.SelectedSize.Text);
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
            Click(editor.PlayButton);
            editor.BeginScrub(120);
            editor.PreviewStatus.Text = "Waiting for a frame";
            var drag = new DispatcherFrame();
            var motion = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(25) };
            int moves = 0;
            timer.Restart();
            motion.Tick += (_, _) =>
            {
                editor.MoveHandle(120 + (++moves % 60) * 8);
                drag.Continue = timer.ElapsedMilliseconds < 4000 &&
                    (moves < 6 || editor.PreviewStatus.Text.Length > 0);
            };
            motion.Start();
            Dispatcher.PushFrame(drag);
            motion.Stop();
            editor.EndScrub();
            Assert.True(moves >= 6 && timer.ElapsedMilliseconds < 4000,
                "The preview did not complete a frame during continuous dragging.");
            CheckSummary(editor);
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
            editor.Close();
            app.Shutdown();
        }
    }

    private static void CheckSummary(EditorWindow editor)
    {
        Assert.Equal("Original", editor.QualityText.Text);
        Assert.Equal("320 × 180", editor.ResolutionText.Text);
        Assert.Equal("Up to 30 fps", editor.FpsText.Text);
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
            Assert.True(editor.Poster.ActualHeight > 80);
            Assert.True(editor.CopyButton.TranslatePoint(new Point(0, editor.CopyButton.ActualHeight), editor.Editor).Y <= size.Height);
            Assert.True(editor.QualityText.TranslatePoint(new Point(editor.QualityText.ActualWidth, 0), editor.Editor).X <
                        editor.BitrateText.TranslatePoint(new Point(0, 0), editor.Editor).X);
        }
    }

}
