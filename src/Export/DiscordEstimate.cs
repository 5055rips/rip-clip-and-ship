namespace RipClipShip.Export;

internal enum ExportQuality { VeryLow = 1, Low, Moderate, High, Excellent, Original }

// Predict the first export attempt from the clip metadata already in memory.
// The encoder can retry at a lower bitrate after measuring the actual file.
internal readonly record struct DiscordEstimate(int Width, int Height, double Fps, long VideoBits, ExportQuality Quality)
{
    internal static DiscordEstimate? Calculate(ClipMetadata source, long selectionBytes, double seconds,
        bool fullClip, long capBytes, string codec, bool hasAudio, int sideCrop = 0)
    {
        var compatible = codec == "AV1" ? source.IsAv1 : source.VideoCodec == "h264";
        if (sideCrop == 0 && fullClip && compatible && selectionBytes > 0 && selectionBytes <= capBytes)
            return new(source.Width, source.Height, source.FrameRate, source.VideoBits, ExportQuality.Original);

        var (canEncode, bits, _) = Bitrate.DiscordBudget(capBytes, selectionBytes, seconds, hasAudio);
        if (!canEncode)
            return null;

        var av1 = codec == "AV1";
        var (maxHeight, maxFps) = Bitrate.DiscordPicture(bits, av1);
        var (width, height) = FitPicture(source.Width - 2 * sideCrop, source.Height, maxHeight, FrameSize.EncoderLimit(codec));
        var fps = maxFps == 0 ? source.FrameRate : source.FrameRate > 0 ? Math.Min(source.FrameRate, maxFps) : maxFps;
        var quality = EstimateQuality(Bitrate.EquivalentH264Bits(bits, av1), width, height, fps, source);
        return new(width, height, fps, bits, quality);
    }

    private static (int Width, int Height) FitPicture(int width, int height, int maxHeight, int limit)
    {
        if (maxHeight == 0 || width <= 0 || height <= 0)
            return (width, height);

        var pixels = maxHeight * 16 / 9 * maxHeight;
        var scale = Math.Min(1, Math.Min((double)maxHeight / height,
            Math.Min((double)limit / width, Math.Sqrt(pixels / ((double)width * height)))));
        int Even(int edge) => Math.Max(2, 2 * (int)Math.Round(edge * scale / 2, MidpointRounding.AwayFromZero));
        return (Even(width), Even(height));
    }

    private static ExportQuality EstimateQuality(double equivalentBits, int width, int height, double fps, ClipMetadata source)
    {
        // Relative gameplay estimate, not a perceptual measurement. Distinguish
        // bitrates within the same resolution tier and account for lost motion
        // and detail. A native 720p30 source need not pay for 1080p60.
        var native = width == source.Width && height == source.Height;
        if (source.FrameRate is > 0 and <= 30)
            equivalentBits *= 1.5;
        if (fps is > 0 and <= 30 && source.FrameRate > 30)
            equivalentBits = Math.Min(equivalentBits, 3_000_000);

        var longEdge = Math.Max(width, height);
        return equivalentBits switch
        {
            >= 18_000_000 when native || longEdge >= 2560 => ExportQuality.Excellent,
            >= 9_000_000 when native || longEdge >= 1920 => ExportQuality.High,
            >= 4_000_000 when native || longEdge >= 1280 => ExportQuality.Moderate,
            >= 2_000_000 when native || longEdge >= 960 => ExportQuality.Low,
            _ => ExportQuality.VeryLow,
        };
    }
}
