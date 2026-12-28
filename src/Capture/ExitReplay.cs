namespace RipClipShip.Capture;

// Owned by the UI dispatcher. A save can outlive the grace period.
internal sealed class ExitReplay(long now, int seconds, string game, IReadOnlyList<string> titles,
    IClipBuffer? ring = null, Task<string>? file = null) : IDisposable
{
    private readonly long _expires = now + seconds * 1000L;
    private bool _disposed;
    private bool _saving;
    public string Game { get; } = game;
    public IReadOnlyList<string> Titles { get; } = titles;
    public IClipBuffer? Ring { get; } = ring;
    public Task<string>? FileTask { get; } = file;

    public static int[] Options(int limit) =>
        new[] { 0, 15, 30, 60, 120, 300, limit }.Where(n => n <= limit).Distinct().Order().ToArray();

    public bool Available(long tick) => !_disposed && tick < _expires &&
        FileTask is not { IsFaulted: true } and not { IsCanceled: true };
    public bool BeginSave(long tick)
    {
        if (_saving || !Available(tick)) return false;
        return _saving = true;
    }
    public void EndSave()
    {
        _saving = false;
        if (_disposed) Cleanup();
    }
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        if (!_saving) Cleanup();
    }
    private void Cleanup()
    {
        if (FileTask != null) _ = DeleteTemporaryAsync(FileTask);
    }
    private static async Task DeleteTemporaryAsync(Task<string> pending)
    {
        string path;
        try { path = await pending.ConfigureAwait(false); }
        catch (Exception) { return; } // OBS failed before producing a replay.
        for (var attempt = 0; attempt < 3; attempt++)
        {
            try { File.Delete(path); return; }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            await Task.Delay(250).ConfigureAwait(false);
        }
    }
}
