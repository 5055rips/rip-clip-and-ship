namespace RipClipShip.Capture;

internal static class ObsSourceSelection
{
    internal const string Game = "Game Capture";
    internal const string Window = "Window Capture";

    // The shared files may belong to a different OBS installation. Only OBS
    // can tell us whether the selected game's renderer is supplying frames.
    internal static string? Start(Func<string, bool> wait, Action enableWindow, CancellationToken cancel)
    {
        cancel.ThrowIfCancellationRequested();
        if (wait(Game)) return null;
        cancel.ThrowIfCancellationRequested();
        enableWindow();
        if (!wait(Window))
            throw new InvalidOperationException("OBS could not capture the game or its window.");
        return "OBS Game Capture did not start. Recording with Window Capture, which may show a yellow border.";
    }
}
