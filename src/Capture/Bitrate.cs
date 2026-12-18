namespace RipClipShip.Capture;

public static class Bitrate
{
    // Container and mux overhead. The video bitrate is what remains after AAC.
    public const double SizeFactor = 0.92;
    public const long DiscordAudioBits = 128_000;
    public const long RecordAudioBits = 160_000;

    // The Discord number is the largest file that can be pasted. A shorter clip keeps the recording's size.
    public static long ShareBudget(long capBytes, long selectionBytes) =>
        selectionBytes > 0 && selectionBytes < capBytes ? selectionBytes : capBytes;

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

    // Hardware AV1 holds the same picture at about 60% of the H.264 bitrate.
    // The same constant bitrate would write the same size file either way.
    public static int Av1Mbps(int h264Mbps) => Math.Max(2, (h264Mbps * 3 + 2) / 5);

    public static long BufferBytes(long videoBitsPerSecond, int bufferSeconds, long audioBitsPerSecond = RecordAudioBits)
    {
        if (bufferSeconds < 1)
            bufferSeconds = 1;
        return (videoBitsPerSecond + audioBitsPerSecond) / 8 * bufferSeconds;
    }

    public static string Choices(string quality, string codec, string resolution, int frameRate, int customMbps, bool av1Available)
    {
        var selected = Rate(quality, codec, resolution, frameRate, customMbps);
        var line = "About " + Minute(selected) + " for each minute you save.";
        if (quality == "Custom")
            line += " The rate is under Advanced, and both codecs use it.";
        if (!av1Available || quality == "Custom")
            return line;

        var otherCodec = codec == "AV1" ? "H.264" : "AV1";
        var other = Rate(quality, otherCodec, resolution, frameRate, customMbps);
        if (other == selected)
            return line;
        return line + " " + otherCodec + " would be about " + Minute(other) + " a minute for a similar picture.";
    }

    private static int Rate(string quality, string codec, string resolution, int frameRate, int customMbps) =>
        new AppSettings
        {
            Quality = quality,
            Codec = codec,
            Resolution = resolution,
            FrameRate = frameRate,
            RecordMbps = customMbps,
        }.EffectiveMbps;

    private static string Minute(int mbps) => FormatMegabytes(BufferBytes((long)mbps * 1_000_000, 60));

    public static string FormatMegabytes(long bytes)
    {
        var mb = bytes / (1024d * 1024d);
        return mb >= 10 ? $"{mb:0} MB" : $"{mb:0.0} MB";
    }
}
