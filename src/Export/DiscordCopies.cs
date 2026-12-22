namespace RipClipShip.Export;

// Windows file-drop clipboard entries point at a real file, even after the editor closes.
internal static class DiscordCopies
{
    internal static readonly string Cache = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "RipClipShip", "Clipboard");
    private const string Prefix = "Clip-";
    private const string Suffix = "-discord.mp4";

    internal static string Destination(string folder, string source, bool temporary) =>
        Path.Combine(folder, (temporary ? Prefix + Guid.NewGuid().ToString("N") :
            Path.GetFileNameWithoutExtension(source)) + Suffix);

    internal static void StartCleanup() => _ = Task.Run(async () =>
    {
        using var timer = new PeriodicTimer(TimeSpan.FromHours(1));
        do
        {
            try { Sweep(Cache, DateTime.UtcNow); }
            catch (Exception ex) { Debug.WriteLine(ex); }
        } while (await timer.WaitForNextTickAsync());
    });

    internal static void Sweep(string folder, DateTime now)
    {
        var directory = new DirectoryInfo(folder);
        if (!directory.Exists || directory.Attributes.HasFlag(FileAttributes.ReparsePoint)) return;
        foreach (var file in directory.EnumerateFiles(Prefix + "*" + Suffix))
        {
            try
            {
                if (file.Name.Length != Prefix.Length + 32 + Suffix.Length ||
                    !Guid.TryParseExact(file.Name.AsSpan(Prefix.Length, 32), "N", out _) ||
                    file.Attributes.HasFlag(FileAttributes.ReparsePoint) ||
                    now - file.LastWriteTimeUtc < TimeSpan.FromDays(1)) continue;
                file.Delete();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }
}
