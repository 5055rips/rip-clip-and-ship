namespace RipClipShip.Capture;

public static class Bitrate
{
    // Container and mux overhead. The video bitrate is what remains after AAC.
    public const double SizeFactor = 0.92;
    public const long DiscordAudioBits = 128_000;
    public const long MinimumVideoBits = 150_000;
    public const long RecordAudioBits = 160_000;

    // The Discord number is the largest file that can be pasted. A shorter clip keeps the recording's size.
    public static long ShareBudget(long capBytes, long selectionBytes) =>
        selectionBytes > 0 && selectionBytes < capBytes ? selectionBytes : capBytes;

    private static double AvailableBits(long targetBytes, double durationSeconds) =>
        targetBytes * 8d * SizeFactor / Math.Max(0.25, durationSeconds);

    public static bool CanFit(long targetBytes, double durationSeconds, long audioBitsPerSecond = DiscordAudioBits) =>
        durationSeconds > 0 && AvailableBits(targetBytes, durationSeconds) >= MinimumVideoBits + audioBitsPerSecond;

    public static long VideoBitsPerSecond(long targetBytes, double durationSeconds, long audioBitsPerSecond = DiscordAudioBits) =>
        Math.Max(MinimumVideoBits, (long)AvailableBits(targetBytes, durationSeconds) - audioBitsPerSecond);

    // The selection size is approximate. Use the actual limit to decide if
    // encoding is possible, but don't spend extra bits inflating a small clip.
    internal static (bool CanEncode, long VideoBits, long AudioBits) DiscordBudget(
        long capBytes, long selectionBytes, double seconds, bool hasAudio)
    {
        var audio = hasAudio ? DiscordAudioBits : 0;
        return (CanFit(capBytes, seconds, audio),
            VideoBitsPerSecond(ShareBudget(capBytes, selectionBytes), seconds, audio), audio);
    }

    // Scale the entire measured file, then subtract the fixed AAC cost. The encoder
    // takes whole kbps; zero signals that a lower setting is no longer possible.
    public static long RetryVideoBits(long videoBits, long audioBits, long targetBytes, long measuredBytes)
    {
        if (videoBits / 1000 <= MinimumVideoBits / 1000 || measuredBytes <= targetBytes)
            return 0;
        var next = (videoBits + audioBits) * (0.96 * targetBytes / measuredBytes) - audioBits;
        return Math.Max(MinimumVideoBits, (long)next / 1000 * 1000);
    }

    // Favor fluid gameplay over spending the available bits on a large, blocky
    // picture. These are upper bounds, never requests to enlarge slower/smaller input.
    internal static double EquivalentH264Bits(long videoBits, bool av1) => av1 ? videoBits / 0.6 : videoBits;

    public static (int MaxHeight, int MaxFps) DiscordPicture(long videoBits, bool av1) =>
        EquivalentH264Bits(videoBits, av1) switch
        {
            >= 20_000_000 => (0, 0),
            >= 12_000_000 => (1440, 60),
            >= 6_000_000 => (1080, 60),
            >= 3_000_000 => (720, 60),
            >= 2_000_000 => (720, 30),
            >= 1_100_000 => (540, 30),
            >= 600_000 => (432, 30),
            >= 350_000 => (360, 30),
            _ => (270, 24),
        };

    // Low / Medium / High at 720p, 1080p, 1440p (2K), 2160p (4K), and native.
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
            "2160p" => 3,
            "Native" => 4,
            _ => 1,
        };
        int[,] table =
        {
            { 4, 6, 10, 16, 8 },
            { 8, 12, 18, 28, 16 },
            { 12, 20, 32, 48, 24 },
        };
        return table[row, col];
    }

    public static string TierForHeight(int height) => height switch
    {
        <= 800 => "720p",
        <= 1200 => "1080p",
        <= 1800 => "1440p",
        _ => "2160p",
    };

    // Named sizes shrink a taller picture. They do not enlarge a shorter one.
    public static int OutputHeight(string resolution, int screenHeight)
    {
        var cap = resolution switch
        {
            "720p" => 720,
            "1440p" => 1440,
            "2160p" => 2160,
            "Native" => 0,
            _ => 1080,
        };
        var screen = Math.Max(2, screenHeight);
        return cap <= 0 ? screen : Math.Min(cap, screen);
    }

    public static int MbpsForHeight(AppSettings settings, int encodedHeight) =>
        new AppSettings
        {
            Quality = settings.Quality,
            Codec = settings.Codec,
            Resolution = TierForHeight(encodedHeight),
            FrameRate = settings.FrameRate,
        }.EffectiveMbps;

    public static string LoadLabel(int height, int frameRate)
    {
        var fps = frameRate >= 120 ? 120 : frameRate <= 30 ? 30 : 60;
        var score = Math.Max(1, height) / 1080d * (fps / 60d);
        if (score <= 0.75)
            return "light";
        if (score <= 1.15)
            return "modest";
        if (score <= 1.6)
            return "higher";
        return "high";
    }

    public static string ResolutionNote(string resolution, int screenWidth, int screenHeight)
    {
        var screen = screenWidth + "×" + screenHeight;
        if (resolution == "Native")
            return "Native keeps this " + screen + " screen.";
        var height = OutputHeight(resolution, screenHeight);
        var name = resolution switch
        {
            "1440p" => "2K is 1440p",
            "2160p" => "4K is 2160p",
            _ => resolution,
        };
        var asked = resolution switch
        {
            "720p" => 720,
            "1440p" => 1440,
            "2160p" => 2160,
            _ => 1080,
        };
        if (height < asked)
            return name + ". This " + screen + " screen stays " + height + "p.";
        return name + " records at " + height + "p on this " + screen + " screen.";
    }

    public static int AskedHeight(string resolution) => resolution switch
    {
        "720p" => 720,
        "1080p" => 1080,
        "1440p" => 1440,
        "2160p" => 2160,
        _ => 0,
    };

    public static string Picture(
        string quality,
        string codec,
        string resolution,
        int frameRate,
        int screenWidth,
        int screenHeight,
        int bufferSeconds,
        bool av1Available)
    {
        var label = resolution switch
        {
            "1440p" => "2K",
            "2160p" => "4K",
            "Native" => "Native",
            _ => resolution,
        };
        var fps = frameRate >= 120 ? 120 : frameRate <= 30 ? 30 : 60;
        var seconds = Math.Clamp(bufferSeconds, 30, 300);
        var asked = AskedHeight(resolution);
        var recordedHeight = OutputHeight(resolution, screenHeight);
        var selectedHeight = asked > 0 ? asked : recordedHeight;
        var selectedTier = TierForHeight(selectedHeight);
        var recordedTier = TierForHeight(recordedHeight);
        var selected = Rate(quality, codec, selectedTier, frameRate);
        var line = quality + " at " + label + ", " + codec + ", " + fps + " fps. About " + Minute(selected) + " for each minute you save.";
        if (av1Available)
        {
            var other = codec == "AV1" ? "H.264" : "AV1";
            line += " " + other + " would be about " + Minute(Rate(quality, other, selectedTier, frameRate)) + " a minute.";
        }
        else
        {
            line += " This GPU encodes H.264.";
        }

        long Memory(string tier) => BufferBytes((long)Rate(quality, codec, tier, frameRate) * 1_000_000, seconds);
        var selectedBytes = Memory(selectedTier);
        var recordedBytes = Memory(recordedTier);
        line += " About " + FormatMegabytes(selectedBytes) + " of memory for " + seconds + " seconds. CPU load is " + LoadLabel(selectedHeight, frameRate) + ".";
        if (selectedHeight > recordedHeight + 8 && recordedBytes < selectedBytes)
            line += " This screen is " + recordedHeight + "p tall, so the recording stays about " + FormatMegabytes(recordedBytes) + ".";
        else
            line += " This " + screenWidth + "×" + screenHeight + " screen records at " + recordedHeight + "p.";
        return line + " The encoder is on the GPU.";
    }

    public static string Usage(long selectedBytes, int selectedHeight, int frameRate, int screenHeight = 0, long screenBytes = 0)
    {
        var line = "About " + FormatMegabytes(selectedBytes) + " of memory for the replay. CPU load is " + LoadLabel(selectedHeight, frameRate) + ".";
        if (screenHeight > 0 && selectedHeight > screenHeight + 8 && screenBytes > 0 && screenBytes < selectedBytes)
            line += " This screen is " + screenHeight + "p tall, so the recording stays about " + FormatMegabytes(screenBytes) + ".";
        return line + " The encoder is on the GPU.";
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

    public static string Choices(string quality, string codec, string resolution, int frameRate, bool av1Available)
    {
        var selected = Rate(quality, codec, resolution, frameRate);
        var line = "About " + Minute(selected) + " for each minute you save.";
        if (!av1Available)
            return line;

        var otherCodec = codec == "AV1" ? "H.264" : "AV1";
        var other = Rate(quality, otherCodec, resolution, frameRate);
        if (other == selected)
            return line;
        return line + " " + otherCodec + " would be about " + Minute(other) + " a minute for a similar picture.";
    }

    private static int Rate(string quality, string codec, string resolution, int frameRate) =>
        new AppSettings
        {
            Quality = quality,
            Codec = codec,
            Resolution = resolution,
            FrameRate = frameRate,
        }.EffectiveMbps;

    private static string Minute(int mbps) => FormatMegabytes(BufferBytes((long)mbps * 1_000_000, 60));

    public static string FormatMegabytes(long bytes)
    {
        var mb = bytes / (1024d * 1024d);
        return mb >= 10 ? $"{mb:0} MB" : $"{mb:0.0} MB";
    }
}
