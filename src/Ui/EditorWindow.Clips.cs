using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;

namespace RipClipShip.Ui;

public partial class EditorWindow
{
    private bool _bindingGames;
    internal Action? ReviewUpdate { get; set; }
    internal void ShowUpdate(bool visible) =>
        PickerSettingsButtonUpdate.Visibility = SettingsButtonUpdate.Visibility =
            visible ? Visibility.Visible : Visibility.Collapsed;
    private void ReviewRelease(object sender, RoutedEventArgs e)
    {
        if (Editor.IsVisible) SetPaused();
        ReviewUpdate?.Invoke();
    }

    private void ChangeGame(object sender, SelectionChangedEventArgs e)
    {
        if (_bindingGames || ClipStrip == null) return;
        _game = GameFilter.SelectedIndex > 0 ? GameFilter.SelectedItem as string : null;
        SortChanged(sender, e);
    }

    internal static bool Matches(LibraryClip clip, string? game, int kind) =>
        (game == null || clip.Label.Game == game) && (kind switch
        {
            1 => clip.Label.Protected,
            2 => clip.Label.Death,
            3 => clip.Managed && !clip.Label.Death,
            4 => !clip.Label.Protected,
            5 => clip.IsDiscordExport,
            _ => true
        });

    private static void SetTitle(Card card)
    {
        card.Title.Text = (card.Info.Label.Protected ? "◆ " : "") + card.Info.Label.Game;
        card.Title.ToolTip = card.Info.Label.Protected ? "Protected" : null;
    }

    private void ProtectSelection(object sender, RoutedEventArgs e) =>
        ChangeProtection(_picked.ToArray(), _picked.Any(f => !Item(f).Info.Label.Protected));

    private async void ChangeProtection(Border[] frames, bool protect)
    {
        StopHover();
        Picker.IsEnabled = false;
        try
        {
            var batch = frames.Select(f => (frame: f, info: Item(f).Info)).ToArray();
            var results = new List<(Border frame, LibraryClip info)>();
            try
            {
                await Task.Run(() =>
                {
                    foreach (var (frame, info) in batch)
                    {
                        var current = LibraryClip.Read(info.Path);
                        if (current.Key != info.Key) throw new IOException("Clip changed. Reopen Clips and try again.");
                        results.Add((frame, current.Label.Protected == protect ? current :
                            current.SetLabel(current.Label with { Protected = protect })));
                    }
                });
            }
            finally
            {
                foreach (var (frame, info) in results)
                {
                    var card = Item(frame);
                    card.Info = info;
                    SetTitle(card);
                }
                _picked.Clear();
                _selecting = false;
                if (!_closed) Rebuild();
            }
        }
        catch (Exception ex) { if (!_closed) AppDialog.ShowMessage(this, ex.Message, "Unable to change protection"); }
        finally { Picker.IsEnabled = true; }
    }

    private Card? _hoverCard;
    private int _segment = -1;
    private DispatcherTimer? _hoverDelay;
    private CancellationTokenSource? _hoverWork;

    private void StopHover()
    {
        _hoverDelay?.Stop();
        _hoverWork?.Cancel();
        if (_hoverCard is { } card) card.Picture.Source = card.PosterImage;
        _hoverCard = null;
    }

    private void Hover(Card card, double x)
    {
        if (_selecting || card.PosterImage == null || card.Picture.ActualWidth <= 0 || !IsActive) return;
        var segment = Math.Clamp((int)(12 * x / card.Picture.ActualWidth), 0, 11);
        if (_hoverCard == card && _segment == segment) return;
        if (_hoverCard != card) StopHover();
        else
        {
            _hoverDelay?.Stop();
            _hoverWork?.Cancel();
        }
        _hoverCard = card;
        _segment = segment;
        if (_hoverDelay == null)
        {
            _hoverDelay = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(320) };
            _hoverDelay.Tick += PreviewHover;
        }
        _hoverDelay.Start();
    }

    private async void PreviewHover(object? sender, EventArgs e)
    {
        _hoverDelay!.Stop();
        if (_hoverCard is not { } card || card.Loading == null || !card.Picture.IsMouseOver ||
            !IsActive || !Picker.IsVisible || _hoverWork != null) return;
        using var work = CancellationTokenSource.CreateLinkedTokenSource(card.Loading.Token);
        _hoverWork = work;
        try
        {
            var bytes = await card.Info.HoverFrame(_ffmpeg, card.Seconds, _segment, work.Token);
            if (bytes == null || work.IsCancellationRequested) return;
            var picture = await Task.Run(() => Bitmap(bytes), work.Token);
            if (!work.IsCancellationRequested && IsActive && card.Picture.IsMouseOver) card.Picture.Source = picture;
        }
        catch (Exception ex) { System.Diagnostics.Debug.WriteLine(ex); }
        finally { _hoverWork = null; }
    }
}
