using System.Windows;

namespace RipClipShip.Ui;

public partial class UpdateWindow : ToolWindow
{
    private readonly ReleaseInfo _release;
    private double _fraction;

    public bool SnoozeRequested { get; private set; }
    public bool InstallRequested { get; private set; }

    public UpdateWindow(ReleaseInfo release)
    {
        _release = release;
        InitializeComponent();
        Heading.Text = $"Rip Clip & Ship {release.Version} is available";
        Notes.Text = UpdateCheck.VisibleNotes(release.Notes);
        Status.Text = "The download is checked before anything is replaced.";
    }

    private async void OnInstall(object sender, RoutedEventArgs e)
    {
        InstallButton.IsEnabled = false;
        LaterButton.IsEnabled = false;
        try
        {
            await UpdateClient.Install(
                _release,
                text => Dispatcher.Invoke(() => Status.Text = text),
                sample => Dispatcher.Invoke(() => ShowProgress(sample)),
                CancellationToken.None);
            InstallRequested = true;
            DialogResult = true;
        }
        catch (Exception ex)
        {
            Status.Text = ex.Message;
            InstallButton.IsEnabled = true;
            LaterButton.IsEnabled = true;
        }
    }

    private void ShowProgress(DownloadProgress sample)
    {
        _fraction = sample.Fraction;
        Status.Text = sample.Text;
        ProgressTrack.Visibility = Visibility.Visible;
        PaintProgress();
    }

    private void OnProgressSize(object sender, SizeChangedEventArgs e) => PaintProgress();

    private void PaintProgress()
    {
        var width = ProgressTrack.ActualWidth;
        if (width <= 0)
            return;
        ProgressFill.Width = Math.Max(0, width * _fraction);
    }

    private void OnLater(object sender, RoutedEventArgs e)
    {
        SnoozeRequested = true;
        DialogResult = false;
    }
}
