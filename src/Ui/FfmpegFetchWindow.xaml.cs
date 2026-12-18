using System.Windows;

namespace RipClipShip.Ui;

public partial class FfmpegFetchWindow : ToolWindow
{
    private readonly CancellationTokenSource _cancel = new();
    private bool _done;

    public FfmpegFetchWindow()
    {
        InitializeComponent();
    }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        try
        {
            await FfmpegFetch.Ensure(text => Dispatcher.Invoke(() => Status.Text = text), _cancel.Token);
            _done = true;
            DialogResult = true;
        }
        catch (OperationCanceledException)
        {
            // The window was closed.
        }
        catch (Exception ex)
        {
            Status.Text = ex.Message;
        }
    }

    protected override void OnClosed(EventArgs e)
    {
        if (!_done)
            _cancel.Cancel();
        base.OnClosed(e);
    }
}
