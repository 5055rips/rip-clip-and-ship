using Windows.Graphics.Capture;
using Windows.Security.Authorization.AppCapabilityAccess;

namespace RipClipShip.Capture;

internal static class CaptureBorder
{
    // Ask once on the UI thread at startup, before a game takes focus.
    private static readonly Lazy<Task<bool>> Access = new(RequestAccessAsync);

    internal static Task<bool> Permission => Access.Value;

    private static async Task<bool> RequestAccessAsync()
    {
        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 20348))
            return false;

        try
        {
            var status = await GraphicsCaptureAccess.RequestAccessAsync(GraphicsCaptureAccessKind.Borderless);
            return status == AppCapabilityAccessStatus.Allowed;
        }
        catch (Exception ex)
        {
            Trace.WriteLine($"Borderless capture unavailable: {ex.Message}");
            return false;
        }
    }

    internal static async Task TryHideAsync(Task<bool> permission, Action hide)
    {
        try
        {
            if (await permission)
                hide();
        }
        catch (Exception ex)
        {
            // A window closing or a policy change must not interrupt recording.
            Trace.WriteLine($"Could not hide capture border: {ex.Message}");
        }
    }
}
