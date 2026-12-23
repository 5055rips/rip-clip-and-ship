using System.Runtime.InteropServices;

namespace RipClipShip;

internal sealed class DesktopShortcut(string desktop, string executable, string settingsFolder)
{
    internal static DesktopShortcut Startup => new(
        Environment.GetFolderPath(Environment.SpecialFolder.Startup, Environment.SpecialFolderOption.DoNotVerify),
        Environment.ProcessPath ?? "", SettingsStore.DirectoryPath);

    internal void SetStartup(bool enabled)
    {
        if (!Path.IsPathFullyQualified(desktop)) throw new IOException("Windows Startup folder is unavailable.");
        if (enabled)
        {
            Directory.CreateDirectory(desktop);
            Create();
        }
        else Remove();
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

    private string ReadOrWrite(string path, bool create)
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
                return shortcut.TargetPath;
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
