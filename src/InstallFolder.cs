namespace RipClipShip;

static class InstallFolder
{
    public static void CheckUpdateDestination(string install, string staging)
    {
        // Don't follow an existing link (including an ffmpeg junction) into
        // another directory when replacing files from the release.
        foreach (var entry in Directory.EnumerateFileSystemEntries(staging, "*", SearchOption.AllDirectories))
        {
            var target = Path.Combine(install, Path.GetRelativePath(staging, entry));
            try
            {
                if ((File.GetAttributes(target) & FileAttributes.ReparsePoint) != 0)
                    throw new InvalidOperationException("The update would overwrite a link: " + target);
            }
            catch (FileNotFoundException)
            {
            }
            catch (DirectoryNotFoundException)
            {
            }
        }

        var probe = Path.Combine(install, Path.GetRandomFileName());
        try
        {
            using var file = new FileStream(probe, FileMode.CreateNew, FileAccess.Write,
                FileShare.None, 1, FileOptions.DeleteOnClose);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new InvalidOperationException("Can't write the app folder. Move it somewhere your account can write, then try again. " + ex.Message, ex);
        }
    }
}
