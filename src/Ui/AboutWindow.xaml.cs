namespace RipClipShip.Ui;

public partial class AboutWindow : ToolWindow
{
    public AboutWindow(string encoderLine)
    {
        InitializeComponent();
        VersionText.Text = "Version " + StackInfo.Version;
        Encoder.Text = encoderLine;
        Ffmpeg.Text = "FFmpeg " + FfmpegPin.Version + ", " + FfmpegPin.License;
    }
}
