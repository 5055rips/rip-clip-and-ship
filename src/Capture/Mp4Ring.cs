namespace RipClipShip.Capture;

// Fragmented MP4 ring. One fragment is one keyframe interval.
// The init boxes stay, and older fragments fall off the back.
public sealed class Mp4Ring : IClipBuffer
{
    private readonly object _gate = new();
    private readonly double _seconds;
    private readonly long _maxBytes;
    private readonly List<byte[]> _init = [];
    private readonly List<Fragment> _closed = [];
    private Fragment? _current;
    private byte[] _pending = new byte[1024 * 1024];
    private int _pendingLen;
    private bool _started;

    public Mp4Ring(double seconds, long maxBytes)
    {
        _seconds = Math.Max(1, seconds);
        _maxBytes = Math.Max(64 * 1024, maxBytes);
    }

    public double DurationSeconds
    {
        get
        {
            lock (_gate)
                return _closed.Count + (_current == null ? 0 : 1);
        }
    }

    public void Append(ReadOnlySpan<byte> data)
    {
        if (data.IsEmpty)
            return;
        lock (_gate)
        {
            Ensure(data.Length);
            data.CopyTo(_pending.AsSpan(_pendingLen));
            _pendingLen += data.Length;
            Drain();
            Trim();
        }
    }

    public byte[] Snapshot()
    {
        lock (_gate)
        {
            var parts = new List<byte[]>();
            parts.AddRange(_init);
            foreach (var fragment in _closed)
                parts.AddRange(fragment.Boxes);
            if (_current != null)
                parts.AddRange(_current.Boxes);
            var total = parts.Sum(p => p.Length);
            var output = new byte[total];
            var at = 0;
            foreach (var part in parts)
            {
                Buffer.BlockCopy(part, 0, output, at, part.Length);
                at += part.Length;
            }

            return output;
        }
    }

    private void Drain()
    {
        var offset = 0;
        while (_pendingLen - offset >= 8)
        {
            var size = ReadU32(offset);
            var header = 8;
            if (size == 1)
            {
                if (_pendingLen - offset < 16)
                    break;
                var large = ReadU64(offset + 8);
                if (large > int.MaxValue)
                {
                    offset++;
                    continue;
                }

                size = (int)large;
                header = 16;
            }

            if (size < header)
            {
                offset++;
                continue;
            }

            if (_pendingLen - offset < size)
                break;
            var type = System.Text.Encoding.ASCII.GetString(_pending, offset + 4, 4);
            var box = new byte[size];
            Buffer.BlockCopy(_pending, offset, box, 0, size);
            Take(type, box);
            offset += size;
        }

        if (offset > 0)
        {
            Buffer.BlockCopy(_pending, offset, _pending, 0, _pendingLen - offset);
            _pendingLen -= offset;
        }
    }

    private void Take(string type, byte[] box)
    {
        if (type == "moof")
        {
            if (_current != null)
                _closed.Add(_current);
            _current = new Fragment();
            _started = true;
        }

        if (!_started)
            _init.Add(box);
        else
            _current?.Boxes.Add(box);
    }

    private void Trim()
    {
        while (_closed.Count > 0 && (_closed.Count > _seconds || ByteCount() > _maxBytes))
            _closed.RemoveAt(0);
    }

    private long ByteCount()
    {
        long bytes = _init.Sum(b => (long)b.Length);
        foreach (var fragment in _closed)
            bytes += fragment.Boxes.Sum(b => (long)b.Length);
        if (_current != null)
            bytes += _current.Boxes.Sum(b => (long)b.Length);
        return bytes;
    }

    private void Ensure(int incoming)
    {
        if (_pendingLen + incoming <= _pending.Length)
            return;
        var grown = new byte[Math.Max(_pending.Length * 2, _pendingLen + incoming)];
        Buffer.BlockCopy(_pending, 0, grown, 0, _pendingLen);
        _pending = grown;
    }

    private int ReadU32(int offset)
    {
        var value = ((uint)_pending[offset] << 24)
            | ((uint)_pending[offset + 1] << 16)
            | ((uint)_pending[offset + 2] << 8)
            | _pending[offset + 3];
        return value > int.MaxValue ? 0 : (int)value;
    }

    private long ReadU64(int offset)
    {
        long value = 0;
        for (var i = 0; i < 8; i++)
            value = (value << 8) | _pending[offset + i];
        return value;
    }

    private sealed class Fragment
    {
        public List<byte[]> Boxes { get; } = [];
    }
}
