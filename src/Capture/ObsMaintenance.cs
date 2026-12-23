namespace RipClipShip.Capture;

internal enum PortableState { Missing, Current, Outdated, Damaged }

internal readonly record struct PortableStatus(PortableState State, string? Previous = null)
{
    internal string Message => State switch
    {
        PortableState.Current => $"Portable OBS {ObsPortable.Version} is installed.",
        PortableState.Outdated => $"OBS {Previous} installed. Update to {ObsPortable.Version} for OBS Game Capture.",
        PortableState.Damaged => "Portable OBS is incomplete or damaged.",
        _ => "Download portable OBS to use OBS Game Capture."
    };

    internal string Action => State switch
    {
        PortableState.Outdated => "Update OBS",
        PortableState.Damaged => "Repair OBS",
        PortableState.Current => "",
        _ => "Install OBS"
    };
}

internal static partial class ObsPortable
{
    internal static PortableStatus Status => Inspect(Root);

    internal static PortableStatus Inspect(string root)
    {
        try
        {
            if (Path.Exists(root))
                return new(IsInstalledAt(root) && CorrectVersion(root) ? PortableState.Current : PortableState.Damaged);
            var previous = OlderInstalls(root).FirstOrDefault();
            return previous == null ? new(PortableState.Missing) :
                new(PortableState.Outdated, previous.Name[4..]);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {
            return new(PortableState.Damaged);
        }
    }

    private static bool CorrectVersion(string root) =>
        FileVersionInfo.GetVersionInfo(Path.Combine(root, Exe)).ProductVersion == Version;

    private static IEnumerable<DirectoryInfo> OlderInstalls(string root)
    {
        var parent = new DirectoryInfo(Path.GetDirectoryName(root)!);
        if (!parent.Exists || parent.Attributes.HasFlag(FileAttributes.ReparsePoint)) return [];
        var approved = System.Version.Parse(Version);
        return parent.EnumerateDirectories("obs-*")
            .Where(d => System.Version.TryParse(d.Name[4..], out var found) &&
                found.ToString() == d.Name[4..] && found < approved && IsInstalledAt(d.FullName) &&
                new FileInfo(Path.Combine(d.FullName, Marker)).Length == 0)
            .OrderByDescending(d => System.Version.Parse(d.Name[4..])).ToArray();
    }

    // The next package is fully verified before moving the old tree. Only the
    // dedicated version directory is replaceable, never a separate OBS install.
    internal static void Publish(string stage, string root, bool maintenance, Func<string, bool> validate)
    {
        string? backup = null;
        if (Directory.Exists(root))
        {
            var current = new DirectoryInfo(root);
            if (!maintenance || current.Name != "obs-" + Version ||
                current.Attributes.HasFlag(FileAttributes.ReparsePoint) || validate(root))
                throw new IOException("Portable OBS changed during installation. Reopen Settings and try again.");
            backup = stage + ".previous";
            Directory.Move(root, backup);
        }

        try
        {
            Directory.Move(stage, root);
            try
            {
                if (!validate(root)) throw new InvalidDataException("The new OBS installation could not be verified.");
            }
            catch
            {
                Directory.Move(root, stage);
                throw;
            }
        }
        catch
        {
            if (backup != null && !Path.Exists(root)) Directory.Move(backup, root);
            throw;
        }

        if (!maintenance) return;
        try
        {
            if (backup != null && File.Exists(Path.Combine(backup, Marker)))
                Retire(backup, root);
            foreach (var old in OlderInstalls(root))
            {
                var retired = Path.Combine(old.Parent!.FullName, ".obs-retired-" + Guid.NewGuid().ToString("N"));
                Directory.Move(old.FullName, retired);
                Retire(retired, root);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // A locked old version must not invalidate a successful install.
            Debug.WriteLine(ex.Message);
        }
    }

    // Only retire package files also present in the verified release. Preserve
    // replays, configuration, logs and unrecognized files, including user plugins.
    private static void Retire(string old, string current)
    {
        var marker = new FileInfo(Path.Combine(old, Marker));
        if (!marker.Exists || marker.Length != 0 || marker.Attributes.HasFlag(FileAttributes.ReparsePoint)) return;
        var options = new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint };
        var files = Directory.EnumerateFiles(old, "*", options).ToArray();
        foreach (var path in files)
        {
            var relative = Path.GetRelativePath(old, path);
            if (relative.Split(Path.DirectorySeparatorChar)[0] is not ("bin" or "core" or "data")) continue;
            if (File.Exists(Path.Combine(current, relative))) File.Delete(path);
        }
        File.Delete(marker.FullName);
        foreach (var dir in Directory.EnumerateDirectories(old, "*", options).OrderByDescending(d => d.Length))
            if (!Directory.EnumerateFileSystemEntries(dir).Any()) Directory.Delete(dir);
        if (!Directory.EnumerateFileSystemEntries(old).Any()) Directory.Delete(old);
    }
}
