namespace RipClipShip;

public static class StackInfo
{
    public const string Product = "Rip Clip & Ship";
    public static string Version =>
        typeof(StackInfo).Assembly.GetName().Version is { } version ? version.ToString(3) : "0.1.0";

    public static readonly string[] Stack =
    [
        "C# and WPF on .NET 8. The window is native. There is no web view.",
        "FFmpeg " + FfmpegPin.Version + " and FFprobe, LGPL shared build, started as their own process. This program does not link FFmpeg.",
        "Hardware H.264 only: h264_nvenc, h264_amf, or h264_qsv. No libx264.",
        "The watched game window, or the whole monitor when that game is fullscreen, converted on the GPU to BT.709. WASAPI process loopback for that game's audio. RegisterHotKey for the shortcut. A file drop on the clipboard for Discord.",
        "The microphone stays off unless you turn it on. It is its own track, with its own volume.",
        "Discord, if you turn it on, is the Discord process via Windows process loopback. Everyone in the call stays one mix. Discord does not offer a separate stream per person.",
        "Clips stay in the folder you pick. No admin install. The first launch downloads the pinned FFmpeg build if it is not already beside the app, and checks its hash. After that, the only network use is GitHub Releases: a newer version is offered, and downloaded only if you accept it. The zip is checked against the SHA-256 GitHub records for that release.",
    ];

    public static readonly string[] DoesNot =
    [
        "It does not inject a DLL into the game.",
        "It does not install a driver.",
        "It does not draw an overlay inside the game.",
        "It does not send clips, settings, or an account anywhere. The first launch may download the pinned FFmpeg build. It asks GitHub if a release is newer, and downloads that zip only after you accept.",
        "It does not read game memory. The optional death clip only tails new lines in Client.txt.",
    ];
}
