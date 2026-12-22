using System.IO.Pipes;
using System.Runtime.InteropServices;

namespace RipClipShip.Capture;

// Windows process loopback. Discord mixes everyone in the call into one stream.
// There is no per-person tap for another program to open.
public sealed class LoopbackFeed : IDisposable
{
    private readonly NamedPipeServerStream _pipe;
    private readonly CancellationTokenSource _cancel = new();
    private readonly Task _task;
    private readonly uint _processId;
    private readonly bool _exclude;
    private readonly float _gain;
    private readonly Kind _kind;
    private readonly string? _deviceName;

    public string ClientPath { get; }

    private static long _omitUntil;
    private bool _hearsOurApp;

    private enum Kind
    {
        Process,
        RenderLoopback,
        CaptureDevice,
    }

    private LoopbackFeed(uint processId, bool exclude, int volumePercent, Kind kind, string? deviceName)
    {
        _processId = processId;
        _exclude = exclude;
        _kind = kind;
        _deviceName = deviceName;
        _gain = Math.Clamp(volumePercent, 0, 200) / 100f;
        var name = "RipClipShip" + Guid.NewGuid().ToString("N");
        ClientPath = @"\\.\pipe\" + name;
        _pipe = new NamedPipeServerStream(name, PipeDirection.Out, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous, 1 << 20, 1 << 18);
        _task = Task.Run(Loop);
    }

    public static LoopbackFeed Start(uint processId, bool exclude, int volumePercent) =>
        new(processId, exclude, volumePercent, Kind.Process, null);

    // Whole speaker mix. Game recording does not use this. The game track is that process only.
    public static LoopbackFeed StartSpeakers(int volumePercent) =>
        new(0, false, volumePercent, Kind.RenderLoopback, null);

    internal static void OmitOwnSound(TimeSpan duration)
    {
        var until = Stopwatch.GetTimestamp() + (long)(duration.TotalSeconds * Stopwatch.Frequency);
        Interlocked.Exchange(ref _omitUntil, until);
    }

    private static bool OmittingOwnSound =>
        Stopwatch.GetTimestamp() < Interlocked.Read(ref _omitUntil);

    public static LoopbackFeed StartMicrophone(string? deviceName, int volumePercent) =>
        new(0, false, volumePercent, Kind.CaptureDevice, deviceName);

    public static IReadOnlyList<string> MicrophoneNames()
    {
        try
        {
            var enumerator = (IMMDeviceEnumerator)new MMDeviceEnumeratorCom();
            enumerator.EnumAudioEndpoints(1, 1, out var collection);
            collection.GetCount(out var count);
            var names = new List<string>();
            var key = FriendlyName();
            for (var i = 0; i < count; i++)
            {
                collection.Item(i, out var device);
                var name = ReadName(device, key);
                if (!string.IsNullOrWhiteSpace(name))
                    names.Add(name);
            }

            return names;
        }
        catch
        {
            return [];
        }
    }

    public static string MicrophoneId(string? deviceName)
    {
        try
        {
            var enumerator = (IMMDeviceEnumerator)new MMDeviceEnumeratorCom();
            IMMDevice? device = null;
            if (string.IsNullOrWhiteSpace(deviceName) || deviceName == "Default")
                enumerator.GetDefaultAudioEndpoint(1, 0, out device);
            else
            {
                enumerator.EnumAudioEndpoints(1, 1, out var collection);
                collection.GetCount(out var count);
                var key = FriendlyName();
                for (var i = 0; i < count; i++)
                {
                    collection.Item(i, out var candidate);
                    var name = ReadName(candidate, key);
                    if (name != null && name.Equals(deviceName, StringComparison.OrdinalIgnoreCase))
                    {
                        device = candidate;
                        break;
                    }
                }
            }

            if (device == null)
                return "default";
            device.GetId(out var id);
            return string.IsNullOrWhiteSpace(id) ? "default" : id;
        }
        catch
        {
            return "default";
        }
    }

    public static uint FindDiscord()
    {
        var oldest = DateTime.MaxValue;
        uint id = 0;
        foreach (var name in new[] { "Discord", "DiscordCanary", "DiscordPTB" })
        {
            foreach (var process in Process.GetProcessesByName(name))
            {
                try
                {
                    // Retain a usable PID even if every helper hides its start time.
                    if (id == 0)
                        id = (uint)process.Id;
                    var started = process.StartTime;
                    if (started < oldest)
                    {
                        id = (uint)process.Id;
                        oldest = started;
                    }
                }
                catch
                {
                    // Some Discord helper processes hide their start time.
                }
                finally
                {
                    process.Dispose();
                }
            }
        }

        return id;
    }

    public void Dispose()
    {
        _cancel.Cancel();
        try
        {
            _pipe.Dispose();
        }
        catch
        {
            // The reader may already be gone.
        }
    }

    private void Loop()
    {
        try
        {
            try
            {
                _pipe.WaitForConnectionAsync(_cancel.Token).Wait(_cancel.Token);
            }
            catch (OperationCanceledException)
            {
                return;
            }
            // FFmpeg will not open the screen grab until this pipe delivers bytes.
            var queue = new PcmQueue(48000 * 4 * 2);
            var feed = Task.Run(() => Feed(queue));
            IAudioClient? client = null;
            try
            {
                if (!TryCapture(out client, out var capture, out _))
                {
                    WaitUntilStopped();
                    return;
                }

                client.Start();
                Drain(capture, queue);
            }
            finally
            {
                try
                {
                    client?.Stop();
                }
                catch
                {
                    // The device can already be gone.
                }

                try
                {
                    feed.Wait(TimeSpan.FromSeconds(2));
                }
                catch
                {
                    // The pipe write ends when FFmpeg closes it.
                }
            }
        }
        catch
        {
            // FFmpeg closed the pipe, or the capture device went away.
        }
    }

    private void Drain(IAudioCaptureClient capture, PcmQueue queue)
    {
        // The queue copies each packet before the next GetBuffer. Reuse one
        // scratch array even when WASAPI alternates between packet lengths.
        var pcm = new byte[48000 / 50 * 4];
        while (!_cancel.IsCancellationRequested)
        {
            capture.GetNextPacketSize(out var frames);
            if (frames == 0)
            {
                // Each pipe block covers 20 ms. Drain all queued packets on wake.
                Thread.Sleep(3);
                continue;
            }

            while (frames > 0 && !_cancel.IsCancellationRequested)
            {
                capture.GetBuffer(out var data, out frames, out var flags, out _, out _);
                int bytes;
                try
                {
                    bytes = checked(frames * 4);
                    if (bytes > pcm.Length)
                        pcm = new byte[bytes];
                    if ((flags & 2) != 0 || data == IntPtr.Zero || (_hearsOurApp && OmittingOwnSound))
                        Array.Clear(pcm, 0, bytes);
                    else
                    {
                        Marshal.Copy(data, pcm, 0, bytes);
                        ApplyGain(pcm, bytes);
                    }
                }
                finally
                {
                    capture.ReleaseBuffer(frames);
                }
                if (bytes > 0)
                    queue.Add(pcm, bytes);
                capture.GetNextPacketSize(out frames);
            }
        }
    }

    private void Feed(PcmQueue queue)
    {
        // Process loopback arrives in bursts when another program is also playing.
        // A short read used to be padded with silence, which is the chop in the clip.
        const int tickBytes = 48000 / 50 * 4;
        var cushionBytes = 48000 * WindowCapture.JitterMilliseconds / 1000 * 4;
        var block = new byte[tickBytes];
        try
        {
            var clock = Stopwatch.StartNew();
            var next = 0L;
            var primed = false;
            while (!_cancel.IsCancellationRequested)
            {
                if (!primed && (queue.Count >= cushionBytes || clock.ElapsedMilliseconds >= WindowCapture.JitterMilliseconds))
                    primed = true;

                // Until the cushion is ready, keep sending silence so FFmpeg can open the pipe.
                if (!primed)
                {
                    Array.Clear(block);
                    _pipe.Write(block, 0, tickBytes);
                    next += 20;
                    PauseUntil(clock, next);
                    continue;
                }

                // Captured audio goes out as soon as a tick is ready. Holding it for
                // the next 20 ms leaves the pipe empty, and the encoder waits and
                // the clip freezes.
                var wrote = false;
                while (queue.Count >= tickBytes && !_cancel.IsCancellationRequested)
                {
                    queue.Take(block, tickBytes);
                    _pipe.Write(block, 0, tickBytes);
                    next += 20;
                    wrote = true;
                }

                if (clock.ElapsedMilliseconds >= next)
                {
                    queue.WaitForBlock(tickBytes, 15);
                    var got = queue.Take(block, tickBytes);
                    if (got < tickBytes)
                        Array.Clear(block, got, tickBytes - got);
                    _pipe.Write(block, 0, tickBytes);
                    next += 20;
                    wrote = true;
                }

                if (!wrote)
                    PauseUntil(clock, next);
            }
        }
        catch
        {
            // FFmpeg closed the pipe.
        }
    }

    private static void PauseUntil(Stopwatch clock, long next)
    {
        var pause = (int)(next - clock.ElapsedMilliseconds);
        if (pause > 0)
            Thread.Sleep(pause);
    }

    private void WaitUntilStopped()
    {
        while (!_cancel.IsCancellationRequested)
            Thread.Sleep(50);
    }

    private void WriteSilence()
    {
        var silence = new byte[48000 / 50 * 4];
        while (!_cancel.IsCancellationRequested)
        {
            try
            {
                _pipe.Write(silence, 0, silence.Length);
            }
            catch
            {
                return;
            }

            Thread.Sleep(20);
        }
    }

    private bool TryCapture(out IAudioClient client, out IAudioCaptureClient capture, out int blockAlign)
    {
        client = null!;
        capture = null!;
        blockAlign = 4;
        _hearsOurApp = false;
        try
        {
            if (_kind == Kind.Process)
            {
                if (!TryOpenProcess(_processId, _exclude, out client, out capture))
                    return false;
                _hearsOurApp = _exclude && _processId != (uint)Environment.ProcessId;
                return true;
            }

            var render = _kind == Kind.RenderLoopback;
            if (!TryEndpointCapture(render, out client, out capture, out blockAlign))
                return false;
            _hearsOurApp = render;
            return true;
        }
        catch
        {
            client = null!;
            capture = null!;
            blockAlign = 4;
            _hearsOurApp = false;
            return false;
        }
    }

    private bool TryOpenProcess(uint processId, bool exclude, out IAudioClient client, out IAudioCaptureClient capture)
    {
        return OpenProcessClient(processId, exclude, loopback: true, out client, out capture);
    }

    private static bool OpenProcessClient(uint processId, bool exclude, bool loopback, out IAudioClient client, out IAudioCaptureClient capture)
    {
        client = null!;
        capture = null!;
        var iid = typeof(IAudioClient).GUID;
        var handler = new Completion();
        var blob = new ActivationParams
        {
            ActivationType = 1,
            ProcessId = processId,
            Mode = exclude ? 1u : 0u,
        };
        var blobPtr = Marshal.AllocHGlobal(Marshal.SizeOf<ActivationParams>());
        Marshal.StructureToPtr(blob, blobPtr, false);
        var prop = new PropVariant { Vt = 65, BlobSize = Marshal.SizeOf<ActivationParams>(), BlobData = blobPtr };
        var propPtr = Marshal.AllocHGlobal(Marshal.SizeOf<PropVariant>());
        Marshal.StructureToPtr(prop, propPtr, false);
        try
        {
            ActivateAudioInterfaceAsync(@"VAD\Process_Loopback", ref iid, propPtr, handler, out _);
            if (!handler.Done.Wait(TimeSpan.FromSeconds(3)) || handler.Result != 0 || handler.Client == null)
                return false;
            client = handler.Client;
            const uint convert = 0x80000000;
            const uint src = 0x08000000;
            const uint loop = 0x00020000;
            var flags = convert | src;
            if (loopback)
                flags |= loop;
            if (!InitializePcm16(client, flags, 0))
                return false;
            var serviceId = typeof(IAudioCaptureClient).GUID;
            client.GetService(ref serviceId, out var service);
            capture = (IAudioCaptureClient)service;
            return true;
        }
        finally
        {
            Marshal.FreeHGlobal(propPtr);
            Marshal.FreeHGlobal(blobPtr);
        }
    }

    private bool TryEndpointCapture(bool renderLoopback, out IAudioClient client, out IAudioCaptureClient capture, out int blockAlign)
    {
        client = null!;
        capture = null!;
        blockAlign = 4;
        var enumerator = (IMMDeviceEnumerator)new MMDeviceEnumeratorCom();
        var device = FindEndpoint(enumerator, renderLoopback);
        if (device == null)
            return false;
        var iid = typeof(IAudioClient).GUID;
        device.Activate(ref iid, 23, IntPtr.Zero, out var activated);
        client = (IAudioClient)activated;
        uint flags = 0x80000000 | 0x08000000;
        if (renderLoopback)
            flags |= 0x00020000;
        if (!InitializePcm16(client, flags, 10_000_000))
            return false;
        var serviceId = typeof(IAudioCaptureClient).GUID;
        client.GetService(ref serviceId, out var service);
        capture = (IAudioCaptureClient)service;
        return true;
    }

    private IMMDevice? FindEndpoint(IMMDeviceEnumerator enumerator, bool renderLoopback)
    {
        var flow = renderLoopback ? 0 : 1;
        if (renderLoopback || string.IsNullOrWhiteSpace(_deviceName) || _deviceName == "Default")
        {
            enumerator.GetDefaultAudioEndpoint(flow, 0, out var device);
            return device;
        }

        enumerator.EnumAudioEndpoints(flow, 1, out var collection);
        collection.GetCount(out var count);
        var key = FriendlyName();
        for (var i = 0; i < count; i++)
        {
            collection.Item(i, out var device);
            var name = ReadName(device, key);
            if (name != null && name.Equals(_deviceName, StringComparison.OrdinalIgnoreCase))
                return device;
        }

        enumerator.GetDefaultAudioEndpoint(flow, 0, out var fallback);
        return fallback;
    }

    private static PropertyKey FriendlyName() => new()
    {
        Fmtid = new Guid("a45c254e-df1c-4efd-8020-67d146a850e0"),
        Pid = 14,
    };

    private static string? ReadName(IMMDevice device, PropertyKey key)
    {
        device.OpenPropertyStore(0, out var store);
        store.GetValue(ref key, out var value);
        var name = value.Vt == 31 ? Marshal.PtrToStringUni(value.Pointer) : null;
        PropVariantClear(ref value);
        return name;
    }

    private void ApplyGain(byte[] pcm, int bytes)
    {
        if (Math.Abs(_gain - 1f) < 0.001f)
            return;
        for (var i = 0; i + 1 < bytes; i += 2)
        {
            var sample = BitConverter.ToInt16(pcm, i) * _gain;
            var clipped = (short)Math.Clamp(sample, short.MinValue, short.MaxValue);
            pcm[i] = (byte)clipped;
            pcm[i + 1] = (byte)(clipped >> 8);
        }
    }

    private static bool InitializePcm16(IAudioClient client, uint flags, long duration)
    {
        var format = new WaveFormat16
        {
            FormatTag = 1,
            Channels = 2,
            SamplesPerSec = 48000,
            AvgBytesPerSec = 192000,
            BlockAlign = 4,
            BitsPerSample = 16,
            Size = 0,
        };
        var ptr = Marshal.AllocCoTaskMem(Marshal.SizeOf<WaveFormat16>());
        try
        {
            Marshal.StructureToPtr(format, ptr, false);
            return client.Initialize(0, flags, duration, 0, ptr, IntPtr.Zero) >= 0;
        }
        finally
        {
            Marshal.FreeCoTaskMem(ptr);
        }
    }

    [StructLayout(LayoutKind.Sequential, Pack = 2)]
    private struct WaveFormat16
    {
        public ushort FormatTag;
        public ushort Channels;
        public uint SamplesPerSec;
        public uint AvgBytesPerSec;
        public ushort BlockAlign;
        public ushort BitsPerSample;
        public ushort Size;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ActivationParams
    {
        public int ActivationType;
        public uint ProcessId;
        public uint Mode;
    }

    [StructLayout(LayoutKind.Explicit)]
    private struct PropVariant
    {
        [FieldOffset(0)] public ushort Vt;
        [FieldOffset(8)] public int BlobSize;
        [FieldOffset(8)] public IntPtr Pointer;
        [FieldOffset(16)] public IntPtr BlobData;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PropertyKey
    {
        public Guid Fmtid;
        public uint Pid;
    }

    [ComImport]
    [Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")]
    private class MMDeviceEnumeratorCom
    {
    }

    [ComImport]
    [Guid("A95664D2-9614-4F35-A746-DE8DB63617E6")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDeviceEnumerator
    {
        void EnumAudioEndpoints(int dataFlow, int stateMask, out IMMDeviceCollection devices);
        void GetDefaultAudioEndpoint(int dataFlow, int role, out IMMDevice device);
    }

    [ComImport]
    [Guid("0BD7A1BE-7A1A-44DB-8397-CC5392387B5E")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDeviceCollection
    {
        void GetCount(out int count);
        void Item(int index, out IMMDevice device);
    }

    [ComImport]
    [Guid("D666063F-1587-4E43-81F1-B948E807363F")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDevice
    {
        void Activate(ref Guid iid, uint clsCtx, IntPtr activationParams, [MarshalAs(UnmanagedType.IUnknown)] out object iface);
        void OpenPropertyStore(uint access, out IPropertyStore store);
        void GetId([MarshalAs(UnmanagedType.LPWStr)] out string id);
    }

    [ComImport]
    [Guid("886d8eeb-8cf2-4446-8d02-cdba1dbdcf99")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IPropertyStore
    {
        void GetCount(out int count);
        void GetAt(int index, out PropertyKey key);
        void GetValue(ref PropertyKey key, out PropVariant value);
    }

    private sealed class PcmQueue
    {
        private readonly byte[] _buffer;
        private readonly object _gate = new();
        private int _start;
        private int _count;

        public PcmQueue(int bytes) => _buffer = new byte[bytes];

        public int Count
        {
            get
            {
                lock (_gate)
                    return _count;
            }
        }

        public void Add(byte[] data, int length)
        {
            lock (_gate)
            {
                if (length >= _buffer.Length)
                {
                    Buffer.BlockCopy(data, length - _buffer.Length, _buffer, 0, _buffer.Length);
                    _start = 0;
                    _count = _buffer.Length;
                    Monitor.Pulse(_gate);
                    return;
                }

                var overflow = _count + length - _buffer.Length;
                if (overflow > 0)
                {
                    _start = (_start + overflow) % _buffer.Length;
                    _count -= overflow;
                }

                var writeAt = (_start + _count) % _buffer.Length;
                var first = Math.Min(length, _buffer.Length - writeAt);
                Buffer.BlockCopy(data, 0, _buffer, writeAt, first);
                if (first < length)
                    Buffer.BlockCopy(data, first, _buffer, 0, length - first);
                _count += length;
                Monitor.Pulse(_gate);
            }
        }

        public void WaitForBlock(int length, int timeoutMs)
        {
            lock (_gate)
            {
                var start = Stopwatch.GetTimestamp();
                while (_count < length)
                {
                    var remaining = timeoutMs - (int)Stopwatch.GetElapsedTime(start).TotalMilliseconds;
                    if (remaining <= 0 || !Monitor.Wait(_gate, remaining))
                        return;
                }
            }
        }

        public int Take(byte[] dest, int length)
        {
            lock (_gate)
            {
                var n = Math.Min(length, _count);
                var first = Math.Min(n, _buffer.Length - _start);
                Buffer.BlockCopy(_buffer, _start, dest, 0, first);
                if (first < n)
                    Buffer.BlockCopy(_buffer, 0, dest, first, n - first);
                _start = (_start + n) % _buffer.Length;
                _count -= n;
                return n;
            }
        }
    }

    [DllImport("ole32.dll")]
    private static extern int PropVariantClear(ref PropVariant value);

    [ComImport]
    [Guid("41D949AB-9862-444A-80F6-C261334DA5EB")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IActivateAudioInterfaceCompletionHandler
    {
        void ActivateCompleted(IActivateAudioInterfaceAsyncOperation operation);
    }

    [ComImport]
    [Guid("72A22D78-CDE4-431D-B8CC-843A71199B6D")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IActivateAudioInterfaceAsyncOperation
    {
        void GetActivateResult(out int activateResult, [MarshalAs(UnmanagedType.IUnknown)] out object activatedInterface);
    }

    [ComImport]
    [Guid("1CB9AD4C-DBFA-4c32-B178-C2F568A703B2")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioClient
    {
        [PreserveSig] int Initialize(int shareMode, uint streamFlags, long bufferDuration, long periodicity, IntPtr format, IntPtr sessionGuid);
        int GetBufferSize(out int numFrames);
        int GetStreamLatency(out long latency);
        int GetCurrentPadding(out int numPadding);
        int IsFormatSupported(int shareMode, IntPtr format, out IntPtr closest);
        int GetMixFormat(out IntPtr deviceFormat);
        int GetDevicePeriod(out long defaultPeriod, out long minimumPeriod);
        [PreserveSig] int Start();
        [PreserveSig] int Stop();
        int Reset();
        int SetEventHandle(IntPtr handle);
        void GetService(ref Guid iid, [MarshalAs(UnmanagedType.IUnknown)] out object service);
    }

    [ComImport]
    [Guid("C8ADBD64-E71E-48a0-A4DE-185C395CD317")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioCaptureClient
    {
        void GetBuffer(out IntPtr data, out int numFrames, out int flags, out long devicePosition, out long qpcPosition);
        void ReleaseBuffer(int numFrames);
        void GetNextPacketSize(out int numFrames);
    }

    private sealed class Completion : IActivateAudioInterfaceCompletionHandler
    {
        public readonly ManualResetEventSlim Done = new(false);
        public int Result;
        public IAudioClient? Client;

        public void ActivateCompleted(IActivateAudioInterfaceAsyncOperation operation)
        {
            operation.GetActivateResult(out Result, out var activated);
            Client = activated as IAudioClient;
            Done.Set();
        }
    }

    [DllImport("Mmdevapi.dll", ExactSpelling = true, PreserveSig = false)]
    private static extern void ActivateAudioInterfaceAsync(
        [MarshalAs(UnmanagedType.LPWStr)] string deviceInterfacePath,
        ref Guid riid,
        IntPtr activationParams,
        IActivateAudioInterfaceCompletionHandler handler,
        out IActivateAudioInterfaceAsyncOperation result);
}
