using System.Text;

namespace RipClipShip.Ui;

public partial class AboutWindow : ToolWindow
{
    public AboutWindow(string encoderLine)
    {
        InitializeComponent();
        var text = new StringBuilder();
        text.AppendLine(StackInfo.Product + " " + StackInfo.Version);
        text.AppendLine();
        text.AppendLine(encoderLine);
        text.AppendLine();
        text.AppendLine("Stack");
        foreach (var line in StackInfo.Stack)
            text.AppendLine(line);
        text.AppendLine();
        text.AppendLine("FFmpeg " + FfmpegPin.Version);
        text.AppendLine(FfmpegPin.License);
        text.AppendLine(FfmpegPin.Source);
        text.AppendLine(FfmpegPin.Build);
        text.AppendLine();
        text.AppendLine("What this does not do");
        foreach (var line in StackInfo.DoesNot)
            text.AppendLine(line);
        Body.Text = text.ToString().TrimEnd();
    }
}
