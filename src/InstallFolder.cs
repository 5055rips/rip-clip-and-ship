namespace RipClipShip;

static class InstallFolder
{
    private static readonly HashSet<string> DumpDirectories = new(StringComparer.OrdinalIgnoreCase)
    {
        "cs", "de", "es", "fr", "it", "ja", "ko", "pl", "pt-BR", "ru", "tr", "zh-Hans", "zh-Hant", "runtimes",
    };

    public static void RemoveRuntimeDump()
    {
#pragma warning disable IL3000
        var bundled = string.IsNullOrEmpty(typeof(InstallFolder).Assembly.Location);
#pragma warning restore IL3000
        if (!bundled)
            return;

        var root = AppContext.BaseDirectory;
        try
        {
            foreach (var file in Directory.EnumerateFiles(root))
            {
                var name = Path.GetFileName(file);
                if (name.Equals("RipClipShip.exe", StringComparison.OrdinalIgnoreCase))
                    continue;
                var ext = Path.GetExtension(name);
                if (ext.Equals(".dll", StringComparison.OrdinalIgnoreCase)
                    || ext.Equals(".json", StringComparison.OrdinalIgnoreCase)
                    || ext.Equals(".pdb", StringComparison.OrdinalIgnoreCase)
                    || name.Equals("createdump.exe", StringComparison.OrdinalIgnoreCase))
                    TryDeleteFile(file);
            }

            foreach (var dir in Directory.EnumerateDirectories(root))
            {
                if (!DumpDirectories.Contains(Path.GetFileName(dir)))
                    continue;
                try
                {
                    Directory.Delete(dir, recursive: true);
                }
                catch
                {
                    // A file still in use can be removed on the next launch.
                }
            }
        }
        catch
        {
            // Leave the folder alone if it cannot be listed.
        }
    }

    private static void TryDeleteFile(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch
        {
            // A file still in use can be removed on the next launch.
        }
    }
}
