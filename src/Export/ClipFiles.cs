using System.Runtime.InteropServices;

namespace RipClipShip.Export;

public static class ClipFiles
{
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct FileOperation
    {
        public IntPtr Owner;
        public uint Operation;
        [MarshalAs(UnmanagedType.LPWStr)] public string From;
        public IntPtr To;
        public ushort Flags;
        public int Aborted;
        public IntPtr Mappings, Title;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHFileOperationW(ref FileOperation operation);

    public static void Delete(string masterPath)
    {
        var path = Path.GetFullPath(masterPath);
        if (!File.Exists(path)) return;
        Recycle([path], IntPtr.Zero);
        if (File.Exists(path)) throw new IOException("The video is still in the save folder.");
    }

    internal static void Recycle(string[] paths, IntPtr owner)
    {
        if (paths.Length == 0) return;
        foreach (var path in paths)
        {
            if (!Path.IsPathFullyQualified(path) || path.IndexOfAny(['*', '?', '\0']) >= 0 ||
                !Path.GetExtension(path).Equals(".mp4", StringComparison.OrdinalIgnoreCase) ||
                !File.Exists(path) || new DriveInfo(Path.GetPathRoot(path)!).DriveType != DriveType.Fixed ||
                File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint))
                throw new IOException("Only existing local clip files can be moved to the Recycle Bin.");
        }
        // Full paths, no wildcards. Ask Windows to warn separately if recycling is unavailable.
        const ushort allowUndo = 0x40, noConfirmation = 0x10, warnPermanent = 0x4000, filesOnly = 0x80;
        var operation = new FileOperation
        {
            Owner = owner, Operation = 3, From = string.Join('\0', paths) + "\0\0",
            Flags = allowUndo | noConfirmation | warnPermanent | filesOnly
        };
        if (SHFileOperationW(ref operation) != 0 || operation.Aborted != 0)
            throw new IOException("Windows could not recycle all selected clips.");
    }
}
