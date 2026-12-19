using System.Diagnostics;
using System.Security.Cryptography;

namespace RipClipShip.Capture;

// OBS injects Game Capture from ProgramData, and it keeps an older DLL when the
// version number matches. A leftover hook then attaches and never sends frames.
internal static class ObsHook
{
    private static readonly string[] Files =
    [
        "graphics-hook64.dll",
        "graphics-hook32.dll",
        "obs-vulkan64.json",
        "obs-vulkan32.json",
    ];

    public static string SharedDirectory =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "obs-studio-hook");

    public static string BackupDirectory =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "RipClipShip", "obs-hook-backup");

    public static bool Ensure(string installRoot) =>
        Ensure(Path.Combine(installRoot, "core", "win-capture", "data"), SharedDirectory, BackupDirectory);

    public static void RestoreIfIdle() => RestoreIfIdle(SharedDirectory, BackupDirectory);

    internal static bool Ensure(string sourceDirectory, string sharedDirectory, string backupDirectory)
    {
        RestoreIfIdle(sharedDirectory, backupDirectory);
        Directory.CreateDirectory(sharedDirectory);
        var matched = true;
        foreach (var name in Files)
        {
            var source = Path.Combine(sourceDirectory, name);
            if (!File.Exists(source))
            {
                matched = false;
                continue;
            }

            var shared = Path.Combine(sharedDirectory, name);
            if (File.Exists(shared) && SameFile(source, shared))
                continue;

            try
            {
                if (File.Exists(shared))
                    Backup(shared, Path.Combine(backupDirectory, name));
                Directory.CreateDirectory(backupDirectory);
                File.Copy(source, shared, overwrite: true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                matched = false;
            }
        }

        return matched && Files.All(name =>
        {
            var source = Path.Combine(sourceDirectory, name);
            var shared = Path.Combine(sharedDirectory, name);
            return File.Exists(source) && File.Exists(shared) && SameFile(source, shared);
        });
    }

    internal static void RestoreIfIdle(string sharedDirectory, string backupDirectory)
    {
        if (!Directory.Exists(backupDirectory) || HookLoaded(sharedDirectory))
            return;

        foreach (var name in Files)
        {
            var backup = Path.Combine(backupDirectory, name);
            var shared = Path.Combine(sharedDirectory, name);
            try
            {
                if (File.Exists(backup))
                    File.Copy(backup, shared, overwrite: true);
                else if (File.Exists(shared) && File.Exists(Path.Combine(backupDirectory, name + ".missing")))
                    File.Delete(shared);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return;
            }
        }

        try { Directory.Delete(backupDirectory, recursive: true); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    internal static bool LoadedFrom(string sharedDll, uint processId)
    {
        if (processId == 0 || !File.Exists(sharedDll))
            return false;
        try
        {
            using var process = Process.GetProcessById((int)processId);
            foreach (ProcessModule module in process.Modules)
            {
                if (module.FileName.Equals(sharedDll, StringComparison.OrdinalIgnoreCase))
                    return true;
            }
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or ArgumentException)
        {
            return false;
        }

        return false;
    }

    private static void Backup(string shared, string backup)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(backup)!);
        if (!File.Exists(backup) && !File.Exists(backup + ".missing"))
            File.Copy(shared, backup, overwrite: false);
    }

    private static bool SameFile(string left, string right)
    {
        try
        {
            using var leftStream = File.OpenRead(left);
            using var rightStream = File.OpenRead(right);
            return SHA256.HashData(leftStream).AsSpan().SequenceEqual(SHA256.HashData(rightStream));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static bool HookLoaded(string sharedDirectory)
    {
        foreach (var name in new[] { "graphics-hook64.dll", "graphics-hook32.dll" })
        {
            var path = Path.Combine(sharedDirectory, name);
            if (!File.Exists(path))
                continue;
            try
            {
                using var stream = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return true;
            }
        }

        return false;
    }
}
