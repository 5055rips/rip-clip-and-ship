namespace RipClipShip.Export;

public static class ClipFiles
{
    public static void DiscardThumbnail(string masterPath)
    {
        var jpg = Path.ChangeExtension(masterPath, ".jpg");
        try
        {
            if (!File.Exists(jpg))
                return;
            File.SetAttributes(jpg, FileAttributes.Normal);
            File.Delete(jpg);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    public static void Delete(string masterPath)
    {
        var files = Siblings(masterPath);
        for (var attempt = 0; attempt < 8; attempt++)
        {
            var pending = false;
            foreach (var path in files)
            {
                if (!File.Exists(path))
                    continue;
                try
                {
                    File.SetAttributes(path, FileAttributes.Normal);
                    File.Delete(path);
                }
                catch (IOException)
                {
                }
                catch (UnauthorizedAccessException)
                {
                }

                if (File.Exists(path))
                    pending = true;
            }

            if (!pending)
                return;
            Thread.Sleep(50);
        }

        throw new IOException("The video is still in the save folder.");
    }

    public static IReadOnlyList<string> Siblings(string masterPath)
    {
        var directory = Path.GetDirectoryName(masterPath) ?? "";
        var stem = Path.GetFileNameWithoutExtension(masterPath);
        return
        [
            masterPath,
            Path.Combine(directory, stem + ".jpg"),
            Path.Combine(directory, stem + ".ts"),
            Path.Combine(directory, stem + "-discord.mp4"),
        ];
    }
}
