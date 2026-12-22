using System.Diagnostics;
using RipClipShip.Native;

namespace RipClipShip.Capture;

public sealed class GameWatch : IDisposable
{
    private readonly TimeSpan _releaseAfter;
    private readonly object _gate = new();
    private HashSet<string> _names;
    private CancellationTokenSource? _cancel;
    private bool _focused;
    private int _awaySamples;
    private DateTime _lostAt;

    public GameWatch(IEnumerable<string> processNames, TimeSpan releaseAfter)
    {
        _names = Normalize(processNames);
        _releaseAfter = releaseAfter;
    }

    public event Action<bool>? FocusChanged;
    public event Action? Left;

    public bool IsInFront() => IsWatchedForeground();

    public uint ForegroundId()
    {
        HashSet<string> names;
        lock (_gate)
            names = _names;
        return ForegroundId(names);
    }

    public bool IsGameRunning() => RunningId() != 0;

    internal uint RunningId(bool requireWindow = false)
    {
        HashSet<string> names;
        lock (_gate)
            names = _names;
        // Normalize stores both the executable and its bare name.
        foreach (var name in names.Where(n => n.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)))
        {
            Process[] found;
            try { found = Process.GetProcessesByName(name[..^4]); }
            catch { continue; }
            try
            {
                foreach (var process in found)
                {
                    var pid = (uint)process.Id;
                    if (!requireWindow || GameWindow.TryClient(names, pid, out var client) && client.ProcessId == pid)
                        return pid;
                }
            }
            catch (InvalidOperationException) { /* Exited during the check. */ }
            catch (System.ComponentModel.Win32Exception) { }
            finally { foreach (var process in found) process.Dispose(); }
        }
        return 0;
    }

    public void UpdateProcesses(IEnumerable<string> processNames)
    {
        lock (_gate)
            _names = Normalize(processNames);
    }

    public void Start()
    {
        _cancel = new CancellationTokenSource();
        var token = _cancel.Token;
        _ = Task.Run(() => Loop(token), token);
    }

    public void Dispose() => _cancel?.Cancel();

    private void Loop(CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            var raw = IsWatchedForeground();
            bool? changed = null;
            var left = false;
            lock (_gate)
            {
                if (raw)
                {
                    _lostAt = DateTime.MinValue;
                    _awaySamples = 0;
                    if (!_focused)
                    {
                        _focused = true;
                        changed = true;
                    }
                }
                else
                {
                    _awaySamples++;
                    if (_awaySamples == 2)
                        left = true;
                    if (_focused)
                    {
                        if (_lostAt == DateTime.MinValue)
                            _lostAt = DateTime.UtcNow;
                        else if (DateTime.UtcNow - _lostAt >= _releaseAfter)
                        {
                            _focused = false;
                            changed = false;
                        }
                    }
                }
            }

            if (left)
                Left?.Invoke();
            if (changed is bool value)
                FocusChanged?.Invoke(value);
            Thread.Sleep(400);
        }
    }

    private bool IsWatchedForeground()
    {
        HashSet<string> names;
        lock (_gate)
            names = _names;
        if (names.Count == 0)
            return false;
        return ForegroundId(names) != 0;
    }

    private static uint ForegroundId(HashSet<string> names)
    {
        if (names.Count == 0)
            return 0;
        var hwnd = User32.GetForegroundWindow();
        if (hwnd == IntPtr.Zero)
            return 0;
        User32.GetWindowThreadProcessId(hwnd, out var pid);
        if (pid == 0)
            return 0;
        try
        {
            using var process = Process.GetProcessById((int)pid);
            var name = process.ProcessName;
            if (names.Contains(name) || names.Contains(name + ".exe"))
                return pid;
        }
        catch
        {
            // The game can close between the check and the open.
        }

        return 0;
    }

    public static bool Matches(string processName, IEnumerable<string> configured) =>
        Normalize(configured).Contains(processName);

    private static HashSet<string> Normalize(IEnumerable<string> processNames)
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var name in processNames)
        {
            var trimmed = name.Trim();
            if (trimmed.Length == 0)
                continue;
            set.Add(trimmed);
            if (trimmed.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                set.Add(trimmed[..^4]);
            else
                set.Add(trimmed + ".exe");
        }

        return set;
    }
}
