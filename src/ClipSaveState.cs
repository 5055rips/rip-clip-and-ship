namespace RipClipShip;

// Owned by the UI dispatcher, not by any one instance of the library window.
internal sealed class ClipSaveState
{
    private readonly List<(string Path, double Seconds)> _deferred = [];
    private long _deadline;
    private bool _autoOpen;

    public bool Active { get; private set; }
    public bool IsDeath { get; private set; }
    public bool NeedsEditor => _autoOpen || _deferred.Count != 0;
    public IReadOnlyList<(string Path, double Seconds)> Deferred => _deferred;

    public bool TryBegin(bool death, long startedAt, int postRollSeconds, bool editorOpen, bool autoOpen = true)
    {
        // Reserve the same slot for post-roll and remux. A second request must
        // neither take over the countdown nor clear it on its way out.
        if (Active)
            return false;

        Active = true;
        IsDeath = death;
        _deadline = startedAt + (death ? Math.Clamp(postRollSeconds, 0, 15) * 1000 : 0);
        _autoOpen = autoOpen && !editorOpen;
        return true;
    }

    public int RemainingMilliseconds(long now) => Active ? (int)Math.Max(0, _deadline - now) : 0;
    public int RemainingSeconds(long now) => (RemainingMilliseconds(now) + 999) / 1000;

    public void EditorOpened() => CancelAutoOpen();

    public void CancelAutoOpen()
    {
        // Closing a window the user already saw should not immediately reopen it.
        _autoOpen = false;
        _deferred.Clear();
    }

    public void Finish(string? path = null, double seconds = 0)
    {
        if (_autoOpen && path != null)
            _deferred.Add((path, seconds));
        Active = IsDeath = _autoOpen = false;
    }
}
