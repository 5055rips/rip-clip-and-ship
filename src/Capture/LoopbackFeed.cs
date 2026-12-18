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
    private bool _leaksOwnAudio;

    private enum Kind
    {
        Process,
        RenderLoopback,
        CaptureDevice,
        Speakers,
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
        _pipe = new NamedPipeServerStream(name, PipeDirection.Out, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous, 1 << 20, 0);
        _task = Task.Run(Loop);
    }

    public static LoopbackFeed Start(uint processId, bool exclude, int volumePercent) =>
        new(processId, exclude, volumePercent, Kind.Process, null);

    // Desktop mix with this app left out, so the shutter is not in the clip.
    public static LoopbackFeed StartSpeakers(int volumePercent) =>
        new(0, false, volumePercent, Kind.Speakers, null);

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

    public static uint FindDiscord()
    {
        Process? oldest = null;
        foreach (var name in new[] { "Discord", "DiscordCanary", "DiscordPTB" })
        {
            foreach (var process in Process.GetProcessesByName(name))
            {
                try
                {
                    if (oldest == null || process.StartTime < oldest.StartTime)
                        oldest = process;
                }
                catch
                {
                    // Some Discord helper processes hide their start time.
                }
            }
        }

        return oldest == null ? 0 : (uint)oldest.Id;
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
            if (!_pipe.WaitForConnectionAsync(_cancel.Token).Wait(TimeSpan.FromSeconds(8)))
                return;
            if (!TryCapture(out var client, out var capture, out var blockAlign))
            {
                WriteSilence();
                return;
            }

            IAudioClient? shieldClient = null;
            IAudioCaptureClient? shield = null;
            if (_leaksOwnAudio && TryOpenProcess((uint)Environment.ProcessId, true, out var opened, out var openedCapture))
            {
                shieldClient = opened;
                shield = openedCapture;
            }

            client.Start();
            if (shieldClient != null && shieldClient.Start() < 0)
            {
                shieldClient = null;
                shield = null;
            }

            var silence = new byte[48000 / 50 * blockAlign];
            var clock = Stopwatch.StartNew();
            long sentFrames = 0;
            while (!_cancel.IsCancellationRequested)
            {
                // While the shutter plays, write the mix that leaves this app out.
                var omit = shield != null && OmittingOwnSound;
                var source = omit ? shield! : capture;
                var other = omit ? capture : shield;
                source.GetNextPacketSize(out var frames);
                if (frames == 0)
                {
                    if (other != null)
                        Discard(other);
                    // An empty read means the next packet is not ready yet. Padding there chops the sound.
                    var expected = clock.ElapsedTicks * 48000 / Stopwatch.Frequency;
                    var behind = expected - sentFrames;
                    if (behind >= 48000 / 50)
                    {
                        var padFrames = (int)Math.Min(behind, 48000 / 50);
                        _pipe.Write(silence, 0, padFrames * blockAlign);
                        sentFrames += padFrames;
                    }
                    else
                    {
                        Thread.Sleep(2);
                    }

                    continue;
                }

                source.GetBuffer(out var data, out frames, out var flags, out _, out _);
                var bytes = frames * blockAlign;
                if ((flags & 2) != 0 || data == IntPtr.Zero)
                {
                    var left = bytes;
                    while (left > 0)
                    {
                        var n = Math.Min(left, silence.Length);
                        _pipe.Write(silence, 0, n);
                        left -= n;
                    }
                }
                else
                {
                    var raw = new byte[bytes];
                    Marshal.Copy(data, raw, 0, bytes);
                    ApplyGain(raw);
                    _pipe.Write(raw, 0, raw.Length);
                }

                source.ReleaseBuffer(frames);
                if (other != null)
                    Discard(other);
                sentFrames += frames;
            }

            client.Stop();
            shieldClient?.Stop();
        }
        catch
        {
            // FFmpeg closed the pipe, or the capture device went away.
        }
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

    private static void Discard(IAudioCaptureClient capture)
    {
        while (true)
        {
            capture.GetNextPacketSize(out var frames);
            if (frames == 0)
                return;
            capture.GetBuffer(out _, out frames, out _, out _, out _);
            capture.ReleaseBuffer(frames);
        }
    }

    private bool TryCapture(out IAudioClient client, out IAudioCaptureClient capture, out int blockAlign)
    {
        client = null!;
        capture = null!;
        blockAlign = 4;
        _leaksOwnAudio = false;
        try
        {
            if (_kind == Kind.Speakers)
            {
                try
                {
                    if (TryOpenProcess((uint)Environment.ProcessId, true, out client, out capture))
                        return true;
                }
                catch
                {
                    client = null!;
                    capture = null!;
                }

                _leaksOwnAudio = true;
                return TryEndpointCapture(true, out client, out capture, out blockAlign);
            }

            if (_kind == Kind.Process)
            {
                if (!TryOpenProcess(_processId, _exclude, out client, out capture))
                    return false;
                _leaksOwnAudio = _exclude && _processId != (uint)Environment.ProcessId;
                return true;
            }

            var render = _kind == Kind.RenderLoopback;
            if (!TryEndpointCapture(render, out client, out capture, out blockAlign))
                return false;
            _leaksOwnAudio = render;
            return true;
        }
        catch
        {
            client = null!;
            capture = null!;
            blockAlign = 4;
            _leaksOwnAudio = false;
            return false;
        }
    }

    private bool TryOpenProcess(uint processId, bool exclude, out IAudioClient client, out IAudioCaptureClient capture)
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
            var format = MakePcm16();
            const uint convert = 0x80000000;
            const uint src = 0x08000000;
            var hr = client.Initialize(0, convert | src, 0, 0, format, IntPtr.Zero);
            if (hr < 0)
                hr = client.Initialize(0, 0x00020000 | convert | src, 0, 0, format, IntPtr.Zero);
            Marshal.FreeCoTaskMem(format);
            if (hr < 0)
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
        var format = MakePcm16();
        uint flags = 0x80000000 | 0x08000000;
        if (renderLoopback)
            flags |= 0x00020000;
        var hr = client.Initialize(0, flags, 10_000_000, 0, format, IntPtr.Zero);
        Marshal.FreeCoTaskMem(format);
        if (hr < 0)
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

    private void ApplyGain(byte[] pcm)
    {
        if (Math.Abs(_gain - 1f) < 0.001f)
            return;
        for (var i = 0; i + 1 < pcm.Length; i += 2)
        {
            var sample = BitConverter.ToInt16(pcm, i) * _gain;
            var clipped = (short)Math.Clamp(sample, short.MinValue, short.MaxValue);
            pcm[i] = (byte)clipped;
            pcm[i + 1] = (byte)(clipped >> 8);
        }
    }

    private static IntPtr MakePcm16()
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
        Marshal.StructureToPtr(format, ptr, false);
        return ptr;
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
