namespace RipClipShip.Export;

public static class ClipFiles
{
    public static void Delete(string masterPath)
    {
        // Playback can briefly hold the confirmed clip open. A matching stem
        // doesn't establish ownership of any other file in the save folder.
        for (var attempt = 0; attempt < 8; attempt++)
        {
            try
            {
                File.Delete(masterPath);
                return;
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
            Thread.Sleep(50);
        }

        throw new IOException("The video is still in the save folder.");
    }
}
