namespace RipClipShip;

public static class ClipCue
{
    private static System.Media.SoundPlayer? _player;

    public static void Warmup()
    {
        try
        {
            _player ??= Load();
        }
        catch
        {
        }
    }

    public static void Play()
    {
        try
        {
            _player ??= Load();
            if (_player == null)
                return;
            LoopbackFeed.OmitOwnSound(TimeSpan.FromMilliseconds(500));
            _player.Play();
        }
        catch
        {
        }
    }

    private static System.Media.SoundPlayer? Load()
    {
        var info = Application.GetResourceStream(new Uri("pack://application:,,,/Assets/flash.wav"));
        if (info == null)
            return null;
        var copy = new MemoryStream();
        info.Stream.CopyTo(copy);
        info.Stream.Dispose();
        copy.Position = 0;
        var player = new System.Media.SoundPlayer(copy);
        player.Load();
        return player;
    }
}
