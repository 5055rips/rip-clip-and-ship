namespace RipClipShip.Capture;

// Live NV12 frames with the recording-clock time of each picture. FFmpeg keeps
// that time through the hardware encoder, so a stall holds the last picture
// instead of shortening the clip.
public sealed class NutMux
{
    private const ulong MainStart = 0x4E4D7A561F5F04AD;
    private const ulong StreamStart = 0x4E5311405BF2F9DB;
    private const ulong InfoStart = 0x4E49AB68B596BA78;
    private const ulong SyncStart = 0x4E4BE4ADEECA4569;
    private const int PtsShift = 7;
    private const byte FrameCode = 1;
    private readonly int _width;
    private readonly int _height;
    private readonly int _fps;
    private readonly MemoryStream _packet = new();
    private readonly MemoryStream _prefix = new();
    private bool _started;

    private readonly bool _encoded;

    private readonly byte[]? _av1Header;

    public NutMux(int width, int height, int fps, bool h264 = false, byte[]? av1Header = null)
    {
        _av1Header = av1Header;
        _encoded = h264 || av1Header != null;
        _width = width;
        _height = height;
        _fps = Math.Clamp(fps, 1, 240);
    }

    public void WriteHeader(Stream stream)
    {
        _prefix.Write("nut/multimedia container\0"u8);
        MainHeader(_packet);
        AppendPacket(MainStart);
        StreamHeader(_packet);
        AppendPacket(StreamStart);
        // Without this, FFmpeg treats the microsecond time base as the frame rate.
        // NVENC then budgets bits for a million frames a second and the picture falls apart.
        StreamInfo(_packet);
        AppendPacket(InfoStart);
        WritePrefix(stream);
    }

    public void WriteFrame(Stream stream, byte[] nv12, long pts)
    {
        FrameHeader(stream, nv12.Length, pts, true);
        stream.Write(nv12, 0, nv12.Length);
    }

    internal void WritePacket(Stream stream, ReadOnlySpan<byte> packet, long pts, bool key)
    {
        FrameHeader(stream, packet.Length, pts, key);
        stream.Write(packet);
    }

    private void FrameHeader(Stream stream, int size, long pts, bool key)
    {
        if (pts < 0)
            pts = 0;
        // The live pipe cannot seek. FFmpeg retains each sync point until input
        // closes, so emit only the required initial one. Each frame still has
        // its own absolute timestamp, size and header checksum.
        if (!_started)
        {
            PutV(_packet, (ulong)pts);
            PutV(_packet, 0);
            AppendPacket(SyncStart);
            _started = true;
        }
        var headerAt = (int)_prefix.Position;
        _prefix.WriteByte(FrameCode);
        if (_encoded) PutV(_prefix, key ? 1UL : 0UL);
        PutV(_prefix, (ulong)pts + (1UL << PtsShift));
        PutV(_prefix, (ulong)size);
        AppendCrc(_prefix.GetBuffer().AsSpan(headerAt, (int)_prefix.Position - headerAt));
        WritePrefix(stream);
    }

    private void MainHeader(Stream body)
    {
        PutV(body, 4); // NUT v4 with explicit pipe mode
        PutV(body, 1); // minor version
        PutV(body, 1);
        PutV(body, 32767);
        PutV(body, 1);
        PutV(body, 1);
        PutV(body, 1_000_000);
        // Code 0 and the unused codes stay invalid. Code 1 carries the time and size.
        PutV(body, 8192);
        PutV(body, 0);
        PutV(body, (_encoded ? 4096UL : 1UL) | 8 | 32 | 64);
        PutV(body, 4);
        PutV(body, 0);
        PutV(body, 1);
        PutV(body, 0);
        PutV(body, 0);
        PutV(body, 8192);
        PutV(body, 6);
        PutV(body, 0);
        PutV(body, 1);
        PutV(body, 0);
        PutV(body, 0);
        PutV(body, 0);
        PutV(body, 253);
        PutV(body, 0); // no elision headers
        PutV(body, 2); // NUT_PIPE
    }

    private void StreamHeader(Stream body)
    {
        PutV(body, 0);
        PutV(body, 0);
        PutV(body, 4);
        body.Write(_av1Header != null ? "AV01"u8 : _encoded ? "H264"u8 : "NV12"u8);
        PutV(body, 0);
        PutV(body, PtsShift);
        PutV(body, 1_000_000);
        PutV(body, 0);
        PutV(body, 0);
        PutV(body, (ulong)(_av1Header?.Length ?? 0));
        if (_av1Header != null) body.Write(_av1Header);
        PutV(body, (ulong)_width);
        PutV(body, (ulong)_height);
        PutV(body, 1);
        PutV(body, 1);
        PutV(body, 2);
    }

    private void StreamInfo(Stream body)
    {
        PutV(body, 1);
        PutV(body, 0);
        PutV(body, 0);
        PutV(body, 0);
        PutV(body, 1);
        PutText(body, "r_frame_rate");
        PutV(body, 1);
        PutText(body, _fps + "/1");
    }

    private void AppendPacket(ulong start)
    {
        var body = _packet.GetBuffer().AsSpan(0, (int)_packet.Length);
        for (var i = 0; i < 8; i++)
            _prefix.WriteByte((byte)(start >> (56 - 8 * i)));
        PutV(_prefix, (ulong)body.Length + 4);
        _prefix.Write(body);
        AppendCrc(body);
        _packet.SetLength(0);
    }

    private void AppendCrc(ReadOnlySpan<byte> bytes)
    {
        var crc = Crc(bytes);
        _prefix.WriteByte((byte)(crc >> 24));
        _prefix.WriteByte((byte)(crc >> 16));
        _prefix.WriteByte((byte)(crc >> 8));
        _prefix.WriteByte((byte)crc);
    }

    // One pipe write for all metadata.
    private void WritePrefix(Stream stream)
    {
        var length = (int)_prefix.Length;
        stream.Write(_prefix.GetBuffer(), 0, length);
        _prefix.SetLength(0);
    }

    private static void PutText(Stream stream, string text)
    {
        var bytes = System.Text.Encoding.ASCII.GetBytes(text);
        PutV(stream, (ulong)bytes.Length);
        stream.Write(bytes);
    }

    private static void PutV(Stream stream, ulong value)
    {
        var shift = 0;
        var rest = value;
        while (rest >= 128)
        {
            rest >>= 7;
            shift += 7;
        }

        for (var i = shift; i > 0; i -= 7)
            stream.WriteByte((byte)(0x80 | ((value >> i) & 0x7F)));
        stream.WriteByte((byte)(value & 0x7F));
    }

    // NUT checksum: CRC-32, polynomial 0x04C11DB7, starting at zero, stored high byte first.
    internal static uint Crc(ReadOnlySpan<byte> data)
    {
        uint crc = 0;
        foreach (var value in data)
        {
            crc ^= (uint)value << 24;
            for (var bit = 0; bit < 8; bit++)
                crc = (crc & 0x80000000) != 0 ? (crc << 1) ^ 0x04C11DB7 : crc << 1;
        }

        return crc;
    }
}
