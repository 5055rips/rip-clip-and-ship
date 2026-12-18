namespace RipClipShip.Capture;

public static class Bitrate
{
    // Container and mux overhead. The video bitrate is what remains after AAC.
    public const double SizeFactor = 0.92;
    public const long DiscordAudioBits = 128_000;
    public const long RecordAudioBits = 160_000;

    public static long VideoBitsPerSecond(long targetBytes, double durationSeconds, long audioBitsPerSecond = DiscordAudioBits)
    {
        if (durationSeconds < 0.25)
            durationSeconds = 0.25;
        var total = (long)(targetBytes * 8 * SizeFactor / durationSeconds);
        var video = total - audioBitsPerSecond;
        if (video < 150_000)
            video = 150_000;
        return video;
    }

    // Low / Medium / High at 720p, 1080p, 1440p, and native.
    public static int PresetMbps(string quality, string resolution)
    {
        var row = quality switch
        {
            "Low" => 0,
            "High" => 2,
            _ => 1,
        };
        var col = resolution switch
        {
            "720p" => 0,
            "1440p" => 2,
            "Native" => 3,
            _ => 1,
        };
        int[,] table =
        {
            { 4, 6, 10, 8 },
            { 8, 12, 18, 16 },
            { 12, 20, 32, 24 },
        };
        return table[row, col];
    }

    public static long BufferBytes(long videoBitsPerSecond, int bufferSeconds, long audioBitsPerSecond = RecordAudioBits)
    {
        if (bufferSeconds < 1)
            bufferSeconds = 1;
        return (videoBitsPerSecond + audioBitsPerSecond) / 8 * bufferSeconds;
    }

    public static string FormatMegabytes(long bytes)
    {
        var mb = bytes / (1024d * 1024d);
        return mb >= 10 ? $"{mb:0} MB" : $"{mb:0.0} MB";
    }
}
