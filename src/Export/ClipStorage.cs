using System.Runtime.InteropServices;
using System.Text.Json.Serialization;

namespace RipClipShip.Export;

public sealed record CleanupRules(bool LimitSize = false, int Gigabytes = 20, bool LimitAge = false,
    int Days = 30, DateTime? StartUtc = null)
{
    [JsonIgnore] public bool Valid => Gigabytes is >= 1 and <= 100000 && Days is >= 1 and <= 36500;
    internal bool Enabled => LimitSize || LimitAge;
    internal long Capacity => Gigabytes * 1_000_000_000L;
    internal bool Due(DateTime now) => Valid && Enabled && StartUtc is { Kind: DateTimeKind.Utc } start && now >= start;

    internal LibraryClip[] Plan(IEnumerable<LibraryClip> source, DateTime now)
    {
        if (!Valid || !Enabled) return [];
        var clips = source.Where(c => c.Managed).OrderBy(c => c.Modified).ThenBy(c => c.Path).ToArray();
        long total = clips.Sum(c => c.Bytes);
        var result = new List<LibraryClip>();
        foreach (var clip in clips.SkipLast(1))
        {
            if (clip.Label.Protected) continue;
            if ((LimitSize && total > Capacity) || (LimitAge && (now - clip.Modified).TotalDays > Days))
            {
                result.Add(clip);
                total -= clip.Bytes;
            }
        }
        return result.ToArray();
    }
}

internal readonly record struct DriveSpace(long Capacity, long Free)
{
    internal long Used => Capacity - Free;

    // Query the save directory itself so mounted volumes and network shares work.
    internal static DriveSpace? Read(string folder)
    {
        if (!Path.IsPathFullyQualified(folder)) return null;
        var directory = Path.EndsInDirectorySeparator(folder) ? folder : folder + Path.DirectorySeparatorChar;
        if (!GetDiskFreeSpaceExW(directory, out var available, out var capacity, out _) ||
            capacity <= 0 || available < 0 || available > capacity) return null;
        return new DriveSpace(capacity, available);
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern bool GetDiskFreeSpaceExW(string directory, out long available, out long capacity, out long free);
}

internal static class ClipStorage
{
    // Use the same binary units shown by Windows File Explorer.
    internal static string DisplaySize(long bytes) => bytes switch
    {
        0 => "0 MB",
        < 10486 => "<0.01 MB",
        < 1L << 30 => $"{bytes / 1048576d:0.##} MB",
        _ => $"{bytes / 1073741824d:0.##} GB"
    };

    internal static double LimitPercent(long totalBytes, long capacity) =>
        capacity <= 0 ? 0 : Math.Clamp(100d * totalBytes / capacity, 0, 100);

    internal static (long Total, long Protected, long Managed) Usage(IEnumerable<LibraryClip> clips)
    {
        long total = 0, locked = 0, managed = 0;
        foreach (var clip in clips)
        {
            total += clip.Bytes;
            if (clip.Label.Protected) locked += clip.Bytes;
            if (clip.Managed) managed += clip.Bytes;
        }
        return (total, locked, managed);
    }

    internal static LibraryClip[] Scan(string folder) => AppHost.SavedClips(folder, includeExports: true).Select(LibraryClip.Read).ToArray();

    internal static void Validate(LibraryClip clip, bool automatic)
    {
        var current = LibraryClip.Read(clip.Path);
        if (current.Key != clip.Key || current.Label.Protected || (automatic && !current.Managed) ||
            string.Equals(DiscordPreparation.ExportingPath, clip.Path, StringComparison.OrdinalIgnoreCase))
            throw new IOException("Clip changed, is protected or is being exported. Refresh the library.");
        var file = new FileInfo(clip.Path);
        if (!Path.IsPathFullyQualified(clip.Path) || !file.Exists || file.Length == 0 ||
            !file.Extension.Equals(".mp4", StringComparison.OrdinalIgnoreCase) ||
            file.Name.StartsWith(".rip-", StringComparison.OrdinalIgnoreCase) ||
            new DriveInfo(Path.GetPathRoot(file.FullName)!).DriveType != DriveType.Fixed ||
            file.Attributes.HasFlag(FileAttributes.ReparsePoint))
            throw new IOException("Only local clip files can be recycled.");
        for (var dir = file.Directory; dir != null; dir = dir.Parent)
            if (dir.Attributes.HasFlag(FileAttributes.ReparsePoint))
                throw new IOException("Cleanup skipped a linked folder.");
    }

    internal static Task RecycleAsync(LibraryClip[] clips, bool automatic)
    {
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var worker = new Thread(() =>
        {
            try
            {
                foreach (var clip in clips)
                {
                    Validate(clip, automatic);
                    Recycle(clip.Path);
                    clip.ClearPreview();
                    clip.ClearHealth();
                }
                done.SetResult();
            }
            catch (Exception ex) { done.SetException(ex); }
        }) { IsBackground = true };
        worker.SetApartmentState(ApartmentState.STA);
        worker.Start();
        return done.Task;
    }

    // IFileOperation supports FOFX_RECYCLEONDELETE, unlike the legacy 16-bit shell flags.
    // Never retry a failed shell operation with a filesystem delete.
    private static void Recycle(string path)
    {
        const uint recycle = 0x80000, earlyFailure = 0x100000, noUi = 0x614;
        var op = (IFileOperation)Activator.CreateInstance(Type.GetTypeFromCLSID(
            new Guid("3ad05575-8857-4850-9277-11b85bdb8e09"), true)!)!;
        nint item = 0;
        try
        {
            Guid iid = new("43826d1e-e718-42ee-bc55-a1e261c37bfe");
            SHCreateItemFromParsingName(path, 0, ref iid, out item);
            op.SetOperationFlags(recycle | earlyFailure | noUi);
            op.DeleteItem(item, 0);
            op.PerformOperations();
            op.GetAnyOperationsAborted(out var aborted);
            if (aborted || File.Exists(path)) throw new IOException("Windows could not recycle this clip.");
        }
        finally
        {
            if (item != 0) Marshal.Release(item);
            Marshal.ReleaseComObject(op);
        }
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, PreserveSig = false)]
    private static extern void SHCreateItemFromParsingName(string path, nint context, ref Guid iid, out nint item);

    [ComImport, Guid("947aab5f-0a5c-4c13-b4d6-4bf7836fc9f8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IFileOperation
    {
        void Advise(); void Unadvise();
        void SetOperationFlags(uint flags);
        void SetProgressMessage(); void SetProgressDialog(); void SetProperties(); void SetOwnerWindow();
        void ApplyPropertiesToItem(); void ApplyPropertiesToItems(); void RenameItem(); void RenameItems();
        void MoveItem(); void MoveItems(); void CopyItem(); void CopyItems();
        void DeleteItem(nint item, nint sink);
        void DeleteItems(); void NewItem();
        void PerformOperations();
        void GetAnyOperationsAborted([MarshalAs(UnmanagedType.Bool)] out bool aborted);
    }
}
