using System.Runtime.InteropServices;

namespace RipClipShip;

internal sealed class DesktopShortcut(string desktop, string executable, string settingsFolder)
{
    internal static DesktopShortcut Startup => new(
        Environment.GetFolderPath(Environment.SpecialFolder.Startup, Environment.SpecialFolderOption.DoNotVerify),
        Environment.ProcessPath ?? "", SettingsStore.DirectoryPath);

    // A portable update may be extracted into a different directory. Only
    // recognize links we created, never a same-named shortcut to another app.
    internal bool StartupEnabled => Available && File.Exists(Link) &&
        (Matches(Link) || PreviousStartupTarget() != null);

    // Repair only a missing target on an app-created Startup link. Leave
    // working installations, custom commands and desktop links untouched.
    internal void RepairMovedStartup()
    {
        if (!Available || !File.Exists(Link) || Matches(Link)) return;
        var previous = PreviousStartupTarget();
        if (previous == null || File.Exists(previous)) return;
        var temp = Path.Combine(desktop, Guid.NewGuid() + ".lnk");
        try
        {
            ReadOrWrite(temp, true);
            if (!Matches(temp)) throw new IOException("Could not verify the startup shortcut.");
            if (File.Exists(Link) && PreviousStartupTarget() == previous && !File.Exists(previous))
                File.Replace(temp, Link, null);
        }
        finally { File.Delete(temp); }
    }

    private string? PreviousStartupTarget()
    {
        var target = ReadOrWrite(Link, false, requireAppMarker: true);
        return Path.IsPathFullyQualified(target) &&
            Path.GetFileName(target).Equals("RipClipShip.exe", StringComparison.OrdinalIgnoreCase) &&
            Path.GetFileName(executable).Equals("RipClipShip.exe", StringComparison.OrdinalIgnoreCase) ? target : null;
    }

    internal void SetStartup(bool enabled)
    {
        if (!Path.IsPathFullyQualified(desktop)) throw new IOException("Windows Startup folder is unavailable.");
        if (enabled)
        {
            Directory.CreateDirectory(desktop);
            if (StartupEnabled) return;
            Create();
        }
        else if (StartupEnabled) File.Delete(Link);
    }

    internal static DesktopShortcut Current => new(
        Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
        Environment.ProcessPath ?? "", SettingsStore.DirectoryPath);

    private string Marker => Path.Combine(settingsFolder, "desktop-shortcut-answered");
    internal string Link => Path.Combine(desktop, "Rip Clip & Ship.lnk");

    internal bool ShouldOffer(bool inGame)
    {
        if (inGame || File.Exists(Marker) || !Available) return false;
        if (!File.Exists(Link)) return true;
        Remember();
        return false;
    }

    internal bool Available => Directory.Exists(desktop) && File.Exists(executable);

    internal void Remember()
    {
        Directory.CreateDirectory(settingsFolder);
        File.WriteAllText(Marker, "1");
    }

    internal bool Exists => Available && File.Exists(Link) && Matches(Link);

    private bool Matches(string path)
    {
        string target = ReadOrWrite(path, false);
        return Path.IsPathFullyQualified(target) &&
            string.Equals(Path.GetFullPath(target), Path.GetFullPath(executable), StringComparison.OrdinalIgnoreCase);
    }

    private string ReadOrWrite(string path, bool create, bool requireAppMarker = false)
    {
        dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell", true)!)!;
        try
        {
            dynamic shortcut = shell.CreateShortcut(path);
            try
            {
                if (create)
                {
                    shortcut.TargetPath = executable;
                    shortcut.WorkingDirectory = Path.GetDirectoryName(executable);
                    shortcut.IconLocation = executable + ",0";
                    shortcut.Description = "Open Rip Clip & Ship";
                    shortcut.Save();
                }
                if (requireAppMarker &&
                    (!string.Equals((string)shortcut.Description, "Open Rip Clip & Ship", StringComparison.Ordinal) ||
                     !string.IsNullOrWhiteSpace((string)shortcut.Arguments)))
                    return "";
                return (string)shortcut.TargetPath;
            }
            finally { Marshal.FinalReleaseComObject(shortcut); }
        }
        finally { Marshal.FinalReleaseComObject(shell); }
    }

    internal void Create()
    {
        if (!Available) throw new IOException("The shortcut folder or application could not be found.");
        if (Exists) return;
        if (File.Exists(Link)) throw new IOException("A different shortcut named Rip Clip & Ship already exists.");
        var temp = Path.Combine(desktop, Guid.NewGuid() + ".lnk");
        try
        {
            ReadOrWrite(temp, true);
            if (!Matches(temp)) throw new IOException("Could not verify the new shortcut.");
            File.Move(temp, Link);
        }
        finally { File.Delete(temp); }
    }

    internal void Remove()
    {
        if (Exists) File.Delete(Link);
    }
}
