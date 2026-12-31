using System.Runtime.InteropServices;
using RipClipShip.Native;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DXGI;
using Vortice.Mathematics;
using Windows.Graphics.Capture;
using Windows.Graphics.DirectX;
using Windows.Graphics.DirectX.Direct3D11;

namespace RipClipShip.Capture;

// One game picture, converted on the GPU from full-range sRGB to BT.709 studio NV12.
// The picture is the game window, including while that window is minimized or covered.
// Failure to capture the game must never switch the source to the desktop.
public sealed partial class WindowCapture : IDisposable
{
    public const int JitterMilliseconds = 150;

    private readonly object _gate = new();
    private readonly int _outputWidth;
    private readonly int _outputHeight;
    private readonly int _fps;
    private byte[] _latest;
    private byte[] _scratch;
    private readonly VideoProcessorStream[] _streams = new VideoProcessorStream[1];
    private readonly Dictionary<IntPtr, ID3D11VideoProcessorInputView> _views = new();
    private ID3D11Device? _device;
    private ID3D11DeviceContext? _context;
    private ID3D11VideoDevice? _videoDevice;
    private ID3D11VideoContext? _videoContext;
    private ID3D11VideoProcessorEnumerator? _enumerator;
    private ID3D11VideoProcessor? _processor;
    private ID3D11Texture2D? _output;
    private ID3D11VideoProcessorOutputView? _outputView;
    private ID3D11Texture2D? _staging;
    private ID3D11Texture2D? _second;
    private ReadbackQueue? _readbacks;
    internal PipelineTiming.Stage Readback { get; } = new();
    internal ReadbackMetrics Transfers { get; } = new();
    private ID3D11DeviceContext3? _completionContext;
    private AutoResetEvent? _copyComplete;
    private IDirect3DDevice? _winrtDevice;
    private GraphicsCaptureItem? _item;
    private Direct3D11CaptureFramePool? _pool;
    private GraphicsCaptureSession? _session;
    private Direct3D11CaptureFrame? _pending;
    private Direct3D11CaptureFrame? _requested;
    private IntPtr _hwnd;
    private IDXGIOutput1? _displayOutput;
    private IDXGIOutputDuplication? _duplication;
    private ID3D11Texture2D? _screen;
    private Thread? _pump;
    private volatile bool _stop;
    private int _inputWidth;
    private int _inputHeight;
    private int _needsRestart;
    private uint _outputFrame;
    private bool _hasFrame;
    private string? _fault;

    public string? Fault => _fault;

    public bool UsesDisplay { get; private set; }

    public int Width => _outputWidth;
    public int Height => _outputHeight;
    public int FrameBytes => _outputWidth * _outputHeight * 3 / 2;
    public bool NeedsRestart => Volatile.Read(ref _needsRestart) != 0;

    private WindowCapture(int outputWidth, int outputHeight, int fps)
    {
        _outputWidth = outputWidth;
        _outputHeight = outputHeight;
        _fps = Math.Clamp(fps, 1, 240);
        // The direct encoder never needs CPU-sized NV12 surfaces.
        _latest = [];
        _scratch = [];
    }

    public static WindowCapture Start(IntPtr hwnd, int maxHeight, int fps = 60, string codec = "H.264")
    {
        if (hwnd == IntPtr.Zero)
            throw new InvalidOperationException("The game window is not open.");
        return StartWindow(hwnd, maxHeight, fps,
            Environment.GetEnvironmentVariable("RIPCLIPSHIP_ASYNC_READBACK") == "1", codec);
    }

    // Explicit display diagnostic only. No HWND or route from game capture.
    public static WindowCapture StartDisplay(IntPtr monitor, int maxHeight, int fps = 60)
    {
        if (monitor == IntPtr.Zero)
            throw new InvalidOperationException("The game's monitor is not available.");
        if (!TryBindOutput(monitor, out var output, out var adapter))
            throw new InvalidOperationException("The game's monitor is not available.");
        try
        {
            var bounds = output.Description.DesktopCoordinates;
            var width = (bounds.Right - bounds.Left) & ~1;
            var height = (bounds.Bottom - bounds.Top) & ~1;
            if (!FrameSize.TryFit(width, height, maxHeight, out var outWidth, out var outHeight))
                throw new InvalidOperationException("Could not size the capture.");
            var capture = new WindowCapture(outWidth, outHeight, fps);
            var owned = output;
            output = null!;
            try
            {
                capture.OpenDisplay(adapter, owned, width, height);
                return capture;
            }
            catch
            {
                capture.Dispose();
                throw;
            }
        }
        finally
        {
            output?.Dispose();
            adapter.Dispose();
        }
    }

    internal static WindowCapture StartWindow(IntPtr hwnd, int maxHeight, int fps, bool pipeline, string codec = "H.264")
    {
        var item = CreateItem(hwnd);
        var size = item.Size;
        if (size.Width < 64 || size.Height < 64)
            throw new InvalidOperationException("The game window is not ready.");
        if (!FrameSize.TryFit(size.Width, size.Height, maxHeight, out var width, out var height, FrameSize.EncoderLimit(codec)))
            throw new InvalidOperationException("Could not size the capture.");

        var capture = new WindowCapture(width, height, fps);
        try
        {
            capture.Open(item, size.Width, size.Height, hwnd, pipeline);
            return capture;
        }
        catch
        {
            capture.Dispose();
            throw;
        }
    }

    public bool CopyInto(byte[] dest)
    {
        lock (_gate)
        {
            RequestPicture();
            if (!_hasFrame || dest.Length < _latest.Length)
                return false;
            Buffer.BlockCopy(_latest, 0, dest, 0, _latest.Length);
            return true;
        }
    }

    // Single feed: trade a retired delay slot for the completed frame. The
    // producer never writes to a slot while the mux/pipe still owns it.
    internal bool TryTakeFrame(ref byte[] slot, out bool requested)
    {
        lock (_gate)
        {
            requested = RequestPicture();
            if (!_hasFrame)
                return false;
            (_latest, slot) = (slot, _latest);
            _hasFrame = false;
            return true;
        }
    }

    private bool RequestPicture()
    {
        if (_pending == null || _requested != null || _stop || NeedsRestart)
            return false;
        // Select on the clock edge. A later callback must not replace this
        // sample just because the readback thread hasn't woken up yet.
        _requested = _pending;
        _pending = null;
        Monitor.Pulse(_gate);
        return true;
    }

    public static void FillStudioBlack(byte[] nv12, int width, int height)
    {
        var ySize = width * height;
        Array.Fill(nv12, (byte)16, 0, ySize);
        Array.Fill(nv12, (byte)128, ySize, ySize / 2);
    }

    public static bool IsStudioBlack(byte[] nv12, int width, int height)
    {
        var ySize = width * height;
        if (width < 2 || height < 2 || nv12.Length < ySize)
            return false;
        var xStep = Math.Max(1, width / 8);
        var yStep = Math.Max(1, height / 6);
        for (var y = yStep / 2; y < height; y += yStep)
        {
            var row = y * width;
            for (var x = xStep / 2; x < width; x += xStep)
            {
                if (nv12[row + x] > 20)
                    return false;
            }
        }

        return true;
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_stop)
                return;
            _stop = true;
            Volatile.Write(ref _needsRestart, 1);
            Monitor.Pulse(_gate);
        }

        if (_pump is { IsAlive: true } pump && !pump.Join(2000))
        {
            // A driver may still be inside Map. Don't dispose live D3D objects
            // underneath it or hold up the UI during device recovery.
            ThreadPool.QueueUserWorkItem(_ =>
            {
                pump.Join();
                ReleaseResources();
            });
            return;
        }
        ReleaseResources();
    }

    private void ReleaseResources()
    {
        Close(_requested);
        _requested = null;
        Close(_pending);
        _pending = null;
        try
        {
            if (_item != null)
                _item.Closed -= OnClosed;
            if (_pool != null)
                _pool.FrameArrived -= OnFrame;
        }
        catch
        {
            // The window can already be gone.
        }

        Close(_session);
        Close(_pool);
        Close(_winrtDevice);
        _item = null;
        ReleaseViews();
        _outputView?.Dispose();
        _output?.Dispose();
        _staging?.Dispose();
        _second?.Dispose();
        _completionContext?.Dispose();
        _copyComplete?.Dispose();
        _screen?.Dispose();
        try
        {
            _duplication?.Dispose();
        }
        catch
        {
            // Already released with the device.
        }

        _displayOutput?.Dispose();
        _processor?.Dispose();
        _enumerator?.Dispose();
        _videoContext?.Dispose();
        _videoDevice?.Dispose();
        _context?.Dispose();
        _device?.Dispose();
    }

    private static void Close(IDisposable? resource)
    {
        try { resource?.Dispose(); }
        catch { /* The window or graphics device can already be gone. */ }
    }

    private void Open(GraphicsCaptureItem item, int inputWidth, int inputHeight, IntPtr hwnd, bool pipeline)
    {
        _hwnd = hwnd;
        _item = item;
        _inputWidth = inputWidth;
        _inputHeight = inputHeight;
        CreateDevice(IntPtr.Zero, DriverType.Hardware);
        BuildProcessor(inputWidth, inputHeight, ColorSpaceType.RgbFullG22NoneP709);
        if (pipeline && _completionContext != null)
        {
            try
            {
                _second = CreateNv12(_outputWidth, _outputHeight, BindFlags.None, ResourceUsage.Staging, CpuAccessFlags.Read);
                _readbacks = new ReadbackQueue();
                Transfers.Mode = "dual";
            }
            catch (Exception ex)
            {
                _second?.Dispose();
                _second = null;
                Debug.WriteLine(ex.Message);
            }
        }
        if (pipeline && _readbacks == null) Transfers.Mode = "single (fallback)";
        _winrtDevice = WrapDevice(_device!);

        _pool = Direct3D11CaptureFramePool.CreateFreeThreaded(
            _winrtDevice,
            DirectXPixelFormat.B8G8R8A8UIntNormalized,
            3,
            item.Size);
        _pool.FrameArrived += OnFrame;
        _session = _pool.CreateCaptureSession(item);
        _session.IsCursorCaptureEnabled = false;
        // Apply immediately when already allowed, but never wait to start recording.
        _ = CaptureBorder.TryHideAsync(CaptureBorder.Permission, HideBorder);
        item.Closed += OnClosed;
        _session.StartCapture();
        _pump = new Thread(PumpWindow) { IsBackground = true, Name = "RipClipShip window" };
        _pump.Start();
    }

    private void OnClosed(GraphicsCaptureItem sender, object args) => Volatile.Write(ref _needsRestart, 1);

    private void OpenDisplay(IDXGIAdapter1 adapter, IDXGIOutput1 output, int width, int height)
    {
        UsesDisplay = true;
        _inputWidth = width;
        _inputHeight = height;
        _displayOutput = output;
        CreateDevice(adapter.NativePointer, DriverType.Unknown);
        if (!TryDuplicate())
            throw new InvalidOperationException(_fault ?? "Couldn't capture that fullscreen game.");
        var mode = _duplication!.Description.ModeDescription;
        if (mode.Width != (uint)width || mode.Height != (uint)height)
            throw new InvalidOperationException("The monitor size changed.");
        if (mode.Format is not (Format.B8G8R8A8_UNorm or Format.B8G8R8A8_UNorm_SRgb))
            throw new InvalidOperationException("The monitor format is not supported.");
        BuildProcessor(width, height, ColorSpaceType.RgbFullG22NoneP709);
        _screen = CreateColor(width, height, mode.Format);
        _stop = false;
        _pump = new Thread(Pump) { IsBackground = true, Name = "RipClipShip display" };
        _pump.Start();
    }

    private void CreateDevice(IntPtr adapter, DriverType driver)
    {
        FeatureLevel[] levels = [FeatureLevel.Level_11_1, FeatureLevel.Level_11_0];
        D3D11.D3D11CreateDevice(
            adapter,
            driver,
            DeviceCreationFlags.BgraSupport | DeviceCreationFlags.VideoSupport,
            levels,
            out _device,
            out _context).CheckError();
        using var multithread = _device.QueryInterface<ID3D11Multithread>();
        multithread.SetMultithreadProtected(true);
        _videoDevice = _device.QueryInterface<ID3D11VideoDevice>();
        _videoContext = _context.QueryInterface<ID3D11VideoContext>();
        _completionContext = _context.QueryInterfaceOrNull<ID3D11DeviceContext3>();
        if (_completionContext != null)
            _copyComplete = new AutoResetEvent(false);
    }

    private bool TryDuplicate()
    {
        try
        {
            _duplication?.Dispose();
            _duplication = _displayOutput!.DuplicateOutput(_device!);
            return _duplication != null;
        }
        catch (Exception ex)
        {
            _fault = ex.Message;
            _duplication = null;
            return false;
        }
    }

    private void Pump()
    {
        while (!_stop && !NeedsRestart)
        {
            if (_duplication == null)
            {
                if (!TryDuplicate() || _stop)
                {
                    Thread.Sleep(200);
                    continue;
                }

                var mode = _duplication!.Description.ModeDescription;
                if (mode.Width != (uint)_inputWidth || mode.Height != (uint)_inputHeight)
                {
                    Volatile.Write(ref _needsRestart, 1);
                    return;
                }
            }

            GrabFrame();
        }
    }

    private void GrabFrame()
    {
        IDXGIResource? resource = null;
        var held = false;
        try
        {
            var result = _duplication!.AcquireNextFrame(100, out var info, out resource);
            if (result.Code == Vortice.DXGI.ResultCode.WaitTimeout.Code)
                return;
            if (result.Code == Vortice.DXGI.ResultCode.AccessLost.Code)
            {
                _duplication.Dispose();
                _duplication = null;
                return;
            }

            if (result.Failure)
            {
                _fault = result.ToString();
                Thread.Sleep(100);
                return;
            }

            held = true;
            if (info.AccumulatedFrames == 0 || resource == null || _screen == null)
                return;
            using var texture = resource.QueryInterface<ID3D11Texture2D>();
            var desc = texture.Description;
            if (desc.Width != (uint)_inputWidth || desc.Height != (uint)_inputHeight || desc.Format != _screen.Description.Format)
            {
                Volatile.Write(ref _needsRestart, 1);
                return;
            }

            _context!.CopyResource(_screen, texture);
            Draw(_screen, keepBlank: true);
        }
        catch (Exception ex)
        {
            _fault = ex.Message;
        }
        finally
        {
            resource?.Dispose();
            if (held)
            {
                try
                {
                    _duplication?.ReleaseFrame();
                }
                catch
                {
                    _duplication?.Dispose();
                    _duplication = null;
                }
            }
        }
    }

    private void BuildProcessor(int inputWidth, int inputHeight, ColorSpaceType inputColor)
    {
        var content = new VideoProcessorContentDescription
        {
            InputFrameFormat = VideoFrameFormat.Progressive,
            InputFrameRate = new Rational((uint)_fps, 1),
            InputWidth = (uint)inputWidth,
            InputHeight = (uint)inputHeight,
            OutputFrameRate = new Rational((uint)_fps, 1),
            OutputWidth = (uint)_outputWidth,
            OutputHeight = (uint)_outputHeight,
            Usage = VideoUsage.PlaybackNormal,
        };
        _videoDevice!.CreateVideoProcessorEnumerator(ref content, out _enumerator).CheckError();
        _videoDevice.CreateVideoProcessor(_enumerator, 0, out _processor).CheckError();
        using var context1 = _videoContext!.QueryInterface<ID3D11VideoContext1>();
        context1.VideoProcessorSetStreamColorSpace1(_processor, 0, inputColor);
        context1.VideoProcessorSetOutputColorSpace1(_processor, ColorSpaceType.YcbcrStudioG22LeftP709);
        _videoContext.VideoProcessorSetStreamFrameFormat(_processor, 0, VideoFrameFormat.Progressive);

        _output = CreateNv12(_outputWidth, _outputHeight, BindFlags.RenderTarget, ResourceUsage.Default, CpuAccessFlags.None);
        var outputDesc = new VideoProcessorOutputViewDescription
        {
            ViewDimension = VideoProcessorOutputViewDimension.Texture2D,
            Texture2D = new Texture2DVideoProcessorOutputView { MipSlice = 0 },
        };
        _videoDevice.CreateVideoProcessorOutputView(_output, _enumerator, outputDesc, out _outputView).CheckError();
        _staging = CreateNv12(_outputWidth, _outputHeight, BindFlags.None, ResourceUsage.Staging, CpuAccessFlags.Read);
    }

    private ID3D11Texture2D CreateNv12(int width, int height, BindFlags bind, ResourceUsage usage, CpuAccessFlags cpu)
    {
        var desc = new Texture2DDescription
        {
            Width = (uint)width,
            Height = (uint)height,
            MipLevels = 1,
            ArraySize = 1,
            Format = Format.NV12,
            SampleDescription = new SampleDescription(1, 0),
            Usage = usage,
            BindFlags = bind,
            CPUAccessFlags = cpu,
        };
        return _device!.CreateTexture2D(desc);
    }

    private ID3D11Texture2D CreateColor(int width, int height, Format format)
    {
        var desc = new Texture2DDescription
        {
            Width = (uint)width,
            Height = (uint)height,
            MipLevels = 1,
            ArraySize = 1,
            Format = format,
            SampleDescription = new SampleDescription(1, 0),
            Usage = ResourceUsage.Default,
            BindFlags = BindFlags.RenderTarget,
            CPUAccessFlags = CpuAccessFlags.None,
        };
        return _device!.CreateTexture2D(desc);
    }

    private static bool TryBindOutput(IntPtr monitor, out IDXGIOutput1 output, out IDXGIAdapter1 adapter)
    {
        output = null!;
        adapter = null!;
        using var factory = DXGI.CreateDXGIFactory1<IDXGIFactory1>();
        for (uint i = 0; factory.EnumAdapters1(i, out var candidate).Success; i++)
        {
            IDXGIOutput1? found = null;
            for (uint j = 0; candidate.EnumOutputs(j, out var raw).Success; j++)
            {
                if (found == null && raw.Description.Monitor == monitor)
                    found = raw.QueryInterface<IDXGIOutput1>();
                raw.Dispose();
            }

            if (found != null)
            {
                output = found;
                adapter = candidate;
                return true;
            }

            candidate.Dispose();
        }

        return false;
    }

    private void OnFrame(Direct3D11CaptureFramePool sender, object args)
    {
        try
        {
            lock (_gate)
            {
                if (_stop || NeedsRestart)
                    return;
                var frame = sender.TryGetNextFrame();
                if (frame == null)
                    return;
                // Lease just the newest surface. Superseded frames go straight
                // back to WGC without a GPU conversion, map or CPU readback.
                var old = _pending;
                _pending = frame;
                if (_directWaiting) Monitor.PulseAll(_gate);
                old?.Dispose();
            }
        }
        catch (Exception ex)
        {
            _fault = ex.Message;
        }
    }

    // The feed clock selects each sample. Only this pump submits and maps GPU
    // copies, keeping waits off both the clock and the WGC callback thread.
    private void PumpWindow()
    {
        while (!_stop)
        {
            if (_readbacks is { Pending: > 0 } queue && RetireOrOverlap(queue))
                continue;
            Direct3D11CaptureFrame frame;
            lock (_gate)
            {
                while (!_stop && _requested == null)
                    Monitor.Wait(_gate);
                if (_stop)
                    return;
                frame = _requested!;
                _requested = null;
            }

            try
            {
                using var lease = frame;
                var size = frame.ContentSize;
                if (size.Width < 64 || size.Height < 64)
                    continue;
                if (size.Width != _inputWidth || size.Height != _inputHeight)
                {
                    if (User32.IsIconic(_hwnd))
                        continue;
                    _fault = "size " + size.Width + "x" + size.Height + " expected " + _inputWidth + "x" + _inputHeight;
                    Volatile.Write(ref _needsRestart, 1);
                    return;
                }

                using var texture = OpenTexture(frame.Surface);
                Draw(texture, keepBlank: WindowInFront() && !User32.IsIconic(_hwnd));
            }
            catch (Exception ex)
            {
                // A bad frame must not replace the last good picture.
                _fault = ex.Message;
            }
        }
    }

    // A driver can deliver a completion event long after a surface is readable.
    // Ask D3D directly. On a busy texture, let the next clock request interrupt
    // one short sleep. Then Map normally rather than spinning or losing a sample.
    private bool RetireOrOverlap(ReadbackQueue queue)
    {
        var target = queue.Head == 0 ? _staging! : _second!;
        var start = Stopwatch.GetTimestamp();
        try
        {
            if (!queue.Fallback && !queue.Full)
            {
                var result = _context!.Map(target, 0, MapMode.Read, Vortice.Direct3D11.MapFlags.DoNotWait, out MappedSubresource mapped);
                if (result.Success)
                {
                    ConsumeMapped(target, mapped, queue.KeepBlank);
                    queue.Retire(false);
                    return true;
                }
                if (result.Code == Vortice.DXGI.ResultCode.WasStillDrawing.Code)
                {
                    lock (_gate)
                    {
                        if (!_stop && _requested == null) Monitor.Wait(_gate, 1);
                        if (!_stop && _requested != null) return false;
                    }
                }
                else queue.Drain();
            }
            ReadPixels(target, queue.KeepBlank);
        }
        catch (Exception ex)
        {
            _fault = ex.Message;
            queue.Drain();
        }
        finally { Readback.Add(Stopwatch.GetElapsedTime(start).TotalMilliseconds, 1000d / _fps); }
        var stalled = Stopwatch.GetElapsedTime(start).TotalMilliseconds >= 2000d / _fps;
        if (stalled) Transfers.Timeout();
        queue.Retire(stalled);
        if (queue.Fallback && queue.Pending == 0)
        {
            _readbacks = null;
            _second?.Dispose();
            _second = null;
            Transfers.Mode = "single (fallback)";
        }
        return true;
    }

    private void ConvertTexture(ID3D11Texture2D texture)
    {
        var view = ViewFor(texture);
        _streams[0] = new VideoProcessorStream
        {
            Enable = true,
            InputSurface = view,
        };
        _videoContext!.VideoProcessorBlt(_processor, _outputView, _outputFrame++, 1, _streams);
    }

    private void Draw(ID3D11Texture2D texture, bool keepBlank)
    {
        var drawAt = Stopwatch.GetTimestamp();
        ConvertTexture(texture);
        var queue = _readbacks;
        var slot = queue?.Next ?? 0;
        var target = slot == 0 ? _staging! : _second!;
        _context!.CopyResource(target, _output);
        if (queue != null)
        {
            _context.Flush();
            queue.Submitted(keepBlank);
            if (queue.Full) Transfers.Overlap();
            return;
        }
        // Let the capture thread sleep while the GPU finishes the copy. Map
        // remains authoritative even on timeout or on an older D3D runtime.
        if (_completionContext != null && _copyComplete != null)
        {
            _completionContext.Flush1(ContextType.All, _copyComplete.SafeWaitHandle.DangerousGetHandle());
            if (!_copyComplete.WaitOne(8))
            {
                Transfers.Timeout();
                _completionContext.Dispose();
                _completionContext = null;
            }
        }
        ReadPixels(target, keepBlank);
        Readback.Add(Stopwatch.GetElapsedTime(drawAt).TotalMilliseconds, 1000d / _fps);
    }

    private void ReadPixels(ID3D11Texture2D target, bool keepBlank)
    {
        _context!.Map(target, 0, MapMode.Read, Vortice.Direct3D11.MapFlags.None, out MappedSubresource mapped).CheckError();
        ConsumeMapped(target, mapped, keepBlank);
    }

    private void ConsumeMapped(ID3D11Texture2D target, MappedSubresource mapped, bool keepBlank)
    {
        try
        {
            if (mapped.DataPointer == IntPtr.Zero || mapped.RowPitch < _outputWidth)
                throw new InvalidOperationException("The GPU did not return a complete capture surface.");
            if (_scratch.Length == 0) _scratch = GC.AllocateUninitializedArray<byte>(FrameBytes);
            Pack(mapped.DataPointer, (int)mapped.RowPitch, _scratch, _outputWidth, _outputHeight);
        }
        finally
        {
            _context!.Unmap(target, 0);
        }

        // While the game is covered, a blank must not replace the last real picture.
        // A dark scene while it is in front is still a frame, and dropping it lets the sound run ahead.
        if (!keepBlank && IsStudioBlack(_scratch, _outputWidth, _outputHeight))
            return;
        lock (_gate)
        {
            (_latest, _scratch) = (_scratch, _latest);
            _hasFrame = true;
        }
    }

    private ID3D11VideoProcessorInputView ViewFor(ID3D11Texture2D texture)
    {
        var key = texture.NativePointer;
        if (_views.TryGetValue(key, out var existing))
            return existing;
        // A driver can replace the surfaces behind a three-frame pool.
        if (_views.Count >= 3)
            ReleaseViews();
        var desc = new VideoProcessorInputViewDescription
        {
            FourCC = 0,
            ViewDimension = VideoProcessorInputViewDimension.Texture2D,
            Texture2D = new Texture2DVideoProcessorInputView { MipSlice = 0, ArraySlice = 0 },
        };
        _videoDevice!.CreateVideoProcessorInputView(texture, _enumerator, desc, out var view).CheckError();
        _views.Add(key, view);
        return view;
    }

    private static void Pack(IntPtr source, int pitch, byte[] dest, int width, int height)
    {
        if (pitch == width)
        {
            Marshal.Copy(source, dest, 0, dest.Length);
            return;
        }

        // NV12's Y and interleaved UV planes share the same row pitch.
        for (var row = 0; row < height + height / 2; row++)
            Marshal.Copy(IntPtr.Add(source, row * pitch), dest, row * width, width);
    }

    private static readonly Guid SurfaceAccess = new("A9B3D012-3DF2-4EE3-B8D1-8695F457D3C1");
    private static readonly Guid TextureInterface = new("6f15aaf2-d208-4e89-9ab4-489535d34f9c");
    private IntPtr _interfaceMethod;
    private GetInterfaceFn? _getInterface;

    private ID3D11Texture2D OpenTexture(IDirect3DSurface surface)
    {
        var native = ((WinRT.IWinRTObject)surface).NativeObject.ThisPtr;
        var accessId = SurfaceAccess;
        var hr = Marshal.QueryInterface(native, ref accessId, out var accessPtr);
        if (hr < 0)
            Marshal.ThrowExceptionForHR(hr);
        try
        {
            var textureId = TextureInterface;
            hr = ReadTexture(accessPtr, ref textureId, out var texturePtr);
            if (hr < 0)
                Marshal.ThrowExceptionForHR(hr);
            return new ID3D11Texture2D(texturePtr);
        }
        finally
        {
            Marshal.Release(accessPtr);
        }
    }

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int GetInterfaceFn(IntPtr self, ref Guid iid, out IntPtr result);

    private int ReadTexture(IntPtr access, ref Guid textureId, out IntPtr texture)
    {
        var vtable = Marshal.ReadIntPtr(access);
        var method = Marshal.ReadIntPtr(vtable, 3 * IntPtr.Size);
        // Only the capture pump calls this. Refresh if a replacement surface uses a different implementation.
        if (_getInterface == null || method != _interfaceMethod)
        {
            _getInterface = Marshal.GetDelegateForFunctionPointer<GetInterfaceFn>(method);
            _interfaceMethod = method;
        }
        return _getInterface(access, ref textureId, out texture);
    }

    private static IDirect3DDevice WrapDevice(ID3D11Device device)
    {
        using var dxgi = device.QueryInterface<IDXGIDevice>();
        var hr = CreateDirect3D11DeviceFromDXGIDevice(dxgi.NativePointer, out var pointer);
        if (hr < 0)
            Marshal.ThrowExceptionForHR(hr);
        try
        {
            return WinRT.MarshalInterface<IDirect3DDevice>.FromAbi(pointer);
        }
        finally
        {
            Marshal.Release(pointer);
        }
    }

    private bool WindowInFront()
    {
        if (_hwnd == IntPtr.Zero)
            return true;
        var foreground = User32.GetForegroundWindow();
        if (foreground == IntPtr.Zero)
            return false;
        if (foreground == _hwnd)
            return true;
        User32.GetWindowThreadProcessId(_hwnd, out var gamePid);
        User32.GetWindowThreadProcessId(foreground, out var foregroundPid);
        return gamePid != 0 && gamePid == foregroundPid;
    }

    private void ReleaseViews()
    {
        foreach (var view in _views.Values)
            view.Dispose();
        _views.Clear();
    }

    private static GraphicsCaptureItem CreateItem(IntPtr handle)
    {
        var name = "Windows.Graphics.Capture.GraphicsCaptureItem";
        var hr = WindowsCreateString(name, name.Length, out var className);
        if (hr < 0)
            Marshal.ThrowExceptionForHR(hr);
        var factoryId = typeof(IGraphicsCaptureItemInterop).GUID;
        try
        {
            hr = RoGetActivationFactory(className, ref factoryId, out var factoryPtr);
            if (hr < 0)
                Marshal.ThrowExceptionForHR(hr);
            var factory = (IGraphicsCaptureItemInterop)Marshal.GetObjectForIUnknown(factoryPtr);
            Marshal.Release(factoryPtr);
            var itemId = new Guid("79C3F95B-31F7-4EC2-A464-632EF5D30760");
            hr = factory.CreateForWindow(handle, ref itemId, out var itemPtr);
            if (hr < 0)
                throw new InvalidOperationException("Couldn't capture that game window.");
            try
            {
                return GraphicsCaptureItem.FromAbi(itemPtr);
            }
            finally
            {
                Marshal.Release(itemPtr);
            }
        }
        finally
        {
            WindowsDeleteString(className);
        }
    }

    private void HideBorder()
    {
        lock (_gate)
        {
            if (!_stop && _session != null && OperatingSystem.IsWindowsVersionAtLeast(10, 0, 20348))
                _session.IsBorderRequired = false;
        }
    }

    [ComImport]
    [Guid("3628E81B-3CAC-4C60-B7F4-23CE0E0C3356")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IGraphicsCaptureItemInterop
    {
        [PreserveSig]
        int CreateForWindow(IntPtr window, ref Guid iid, out IntPtr item);
    }

    [DllImport("d3d11.dll", ExactSpelling = true)]
    private static extern int CreateDirect3D11DeviceFromDXGIDevice(IntPtr dxgiDevice, out IntPtr graphicsDevice);

    [DllImport("combase.dll", ExactSpelling = true)]
    private static extern int RoGetActivationFactory(IntPtr activatableClassId, ref Guid iid, out IntPtr factory);

    [DllImport("combase.dll", ExactSpelling = true)]
    private static extern int WindowsCreateString([MarshalAs(UnmanagedType.LPWStr)] string source, int length, out IntPtr hstring);

    [DllImport("combase.dll", ExactSpelling = true)]
    private static extern int WindowsDeleteString(IntPtr hstring);
}
