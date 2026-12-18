using System.Text;

namespace RipClipShip.Death;

public sealed class ClientLogWatch : IDisposable
{
    private readonly object _gate = new();
    private List<string> _paths;
    private readonly Dictionary<string, long> _positions = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string> _partial = new(StringComparer.OrdinalIgnoreCase);
    private CancellationTokenSource? _cancel;

    public ClientLogWatch(IEnumerable<string> paths)
    {
        _paths = paths.Where(p => !string.IsNullOrWhiteSpace(p)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    public event Action<string>? Line;

    public void Update(IEnumerable<string> paths)
    {
        lock (_gate)
        {
            _paths = paths.Where(p => !string.IsNullOrWhiteSpace(p)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            var keep = new HashSet<string>(_paths, StringComparer.OrdinalIgnoreCase);
            foreach (var key in _positions.Keys.Where(k => !keep.Contains(k)).ToList())
            {
                _positions.Remove(key);
                _partial.Remove(key);
            }
        }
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
            List<string> paths;
            lock (_gate)
                paths = _paths.ToList();
            foreach (var path in paths)
                ReadNew(path);
            Thread.Sleep(200);
        }
    }

    private void ReadNew(string path)
    {
        if (!File.Exists(path))
            return;
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            long position;
            lock (_gate)
            {
                if (!_positions.TryGetValue(path, out position))
                    position = stream.Length;
            }

            if (stream.Length < position)
                position = stream.Length;
            if (stream.Length == position)
            {
                lock (_gate)
                    _positions[path] = position;
                return;
            }

            stream.Seek(position, SeekOrigin.Begin);
            var count = (int)Math.Min(stream.Length - position, 256 * 1024);
            var buffer = new byte[count];
            var read = stream.Read(buffer, 0, buffer.Length);
            position += read;
            lock (_gate)
                _positions[path] = position;

            _partial.TryGetValue(path, out var pending);
            var text = (pending ?? "") + Encoding.UTF8.GetString(buffer, 0, read);
            string[] lines = text.Split('\n');
            var last = lines.Length - 1;
            _partial[path] = lines[last];
            for (var i = 0; i < last; i++)
            {
                var line = lines[i];
                if (line.Length > 0 && line.Length < 8192)
                    Line?.Invoke(line);
            }
        }
        catch
        {
            // The game may be locking a rename. The next poll retries.
        }
    }
}
