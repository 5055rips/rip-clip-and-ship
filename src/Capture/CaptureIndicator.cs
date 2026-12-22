namespace RipClipShip.Capture;

internal readonly record struct CaptureIndicator(string Text, bool Active)
{
    internal static CaptureIndicator Create(bool running, string? game) =>
        running
            ? new(string.IsNullOrWhiteSpace(game) ? "Capturing gameplay" : $"Capturing {game}", true)
            : new("Ready to capture", false);
}
