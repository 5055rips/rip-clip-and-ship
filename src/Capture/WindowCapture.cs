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
// The desktop is used only when the window capture itself is black and nothing else is drawn on top of the game.
public sealed class WindowCapture : IDisposable
{
    public const int JitterMilliseconds = 150;

    private readonly object _gate = new();
    private readonly object _draw = new();
    private readonly int _outputWidth;
    private readonly int _outputHeight;
    private readonly int _fps;
    private readonly byte[] _latest;
    private readonly byte[] _scratch;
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
    private IDirect3DDevice? _winrtDevice;
    private GraphicsCaptureItem? _item;
    private Direct3D11CaptureFramePool? _pool;
    private GraphicsCaptureSession? _session;
    private GraphicsCaptureItem? _monitorItem;
    private Direct3D11CaptureFramePool? _monitorPool;
    private GraphicsCaptureSession? _monitorSession;
    private ID3D11Texture2D? _crop;
    private IntPtr _hwnd;
    private int _monitorStarting;
    private int _monitorFailed;
    private int _monitorStop;
    private long _frontSince;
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
    private bool _disposed;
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
        _latest = new byte[FrameBytes];
        _scratch = new byte[FrameBytes];
        FillStudioBlack(_latest, outputWidth, outputHeight);
    }

    public static WindowCapture Start(IntPtr hwnd, int maxHeight, int fps = 60)
    {
        if (hwnd == IntPtr.Zero)
            throw new InvalidOperationException("The game window is not open.");
        try
        {
            return StartWindow(hwnd, maxHeight, fps);
        }
        catch (Exception windowError)
        {
            if (!TryFullscreenMonitor(hwnd, out var monitor))
                throw;
            try
            {
                return StartDisplay(monitor, maxHeight, hwnd, fps);
            }
            catch
            {
                throw new InvalidOperationException(windowError.Message);
            }
        }
    }

    public static WindowCapture StartDisplay(IntPtr monitor, int maxHeight, IntPtr hwnd = default, int fps = 60)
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
                capture.OpenDisplay(adapter, owned, width, height, hwnd);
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

    private static WindowCapture StartWindow(IntPtr hwnd, int maxHeight, int fps)
    {
        var item = CreateItem(hwnd);
        var size = item.Size;
        if (size.Width < 64 || size.Height < 64)
            throw new InvalidOperationException("The game window is not ready.");
        if (!FrameSize.TryFit(size.Width, size.Height, maxHeight, out var width, out var height))
            throw new InvalidOperationException("Could not size the capture.");

        var capture = new WindowCapture(width, height, fps);
        try
        {
            capture.Open(item, size.Width, size.Height, hwnd);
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
            if (!_hasFrame || dest.Length < _latest.Length)
                return false;
            Buffer.BlockCopy(_latest, 0, dest, 0, _latest.Length);
            return true;
        }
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
        if (_disposed)
            return;
        _disposed = true;
        _stop = true;
        Volatile.Write(ref _needsRestart, 1);
        try
        {
            _pump?.Join(2000);
        }
        catch
        {
            // The grab thread already left.
        }

        StopMonitor();
        try
        {
            if (_pool != null)
                _pool.FrameArrived -= OnFrame;
            _session?.Dispose();
            _pool?.Dispose();
            _item = null;
            _winrtDevice = null;
        }
        catch
        {
            // The window can already be gone.
        }

        ReleaseViews();
        _outputView?.Dispose();
        _output?.Dispose();
        _staging?.Dispose();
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

    private void Open(GraphicsCaptureItem item, int inputWidth, int inputHeight, IntPtr hwnd)
    {
        _hwnd = hwnd;
        _item = item;
        _inputWidth = inputWidth;
        _inputHeight = inputHeight;
        CreateDevice(IntPtr.Zero, DriverType.Hardware);
        BuildProcessor(inputWidth, inputHeight, ColorSpaceType.RgbFullG22NoneP709);
        _winrtDevice = WrapDevice(_device);

        _pool = Direct3D11CaptureFramePool.CreateFreeThreaded(
            _winrtDevice,
            DirectXPixelFormat.B8G8R8A8UIntNormalized,
            3,
            item.Size);
        _pool.FrameArrived += OnFrame;
        _session = _pool.CreateCaptureSession(item);
        _session.IsCursorCaptureEnabled = false;
        TryHideBorder(_session);
        item.Closed += (_, _) => Volatile.Write(ref _needsRestart, 1);
        _session.StartCapture();
    }

    private void OpenDisplay(IDXGIAdapter1 adapter, IDXGIOutput1 output, int width, int height, IntPtr hwnd)
    {
        _hwnd = hwnd;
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
            {
                NoteFocus();
                return;
            }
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
            {
                NoteFocus();
                return;
            }
            using var texture = resource.QueryInterface<ID3D11Texture2D>();
            var desc = texture.Description;
            if (desc.Width != (uint)_inputWidth || desc.Height != (uint)_inputHeight || desc.Format != _screen.Description.Format)
            {
                Volatile.Write(ref _needsRestart, 1);
                return;
            }

            _context!.CopyResource(_screen, texture);
            // Desktop duplication includes the Start menu and anything else in front. Keep the last game frame instead.
            if (!WindowInFront())
            {
                NoteFocus();
                return;
            }

            HoldIfAway(Blit(_screen, keepBlank: true));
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

    private static bool TryFullscreenMonitor(IntPtr hwnd, out IntPtr monitor)
    {
        monitor = IntPtr.Zero;
        var nearest = User32.MonitorFromWindow(hwnd, User32.MonitorDefaultToNearest);
        if (nearest == IntPtr.Zero)
            return false;
        var info = new User32.MonitorInfo { Size = Marshal.SizeOf<User32.MonitorInfo>() };
        if (!User32.GetMonitorInfo(nearest, ref info))
            return false;
        if (!User32.GetClientRect(hwnd, out var rect))
            return false;
        var width = rect.Right - rect.Left;
        var height = rect.Bottom - rect.Top;
        var monitorWidth = info.Monitor.Right - info.Monitor.Left;
        var monitorHeight = info.Monitor.Bottom - info.Monitor.Top;
        if (!WindowGrab.FillsMonitor(width, height, monitorWidth, monitorHeight))
            return false;
        monitor = nearest;
        return true;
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
        if (_disposed || NeedsRestart)
            return;
        try
        {
            using var frame = sender.TryGetNextFrame();
            if (frame == null)
                return;
            var size = frame.ContentSize;
            if (size.Width < 64 || size.Height < 64)
                return;
            if (size.Width != _inputWidth || size.Height != _inputHeight)
            {
                _fault = "size " + size.Width + "x" + size.Height + " expected " + _inputWidth + "x" + _inputHeight;
                Volatile.Write(ref _needsRestart, 1);
                return;
            }

            using var texture = OpenTexture(frame.Surface);
            // Keep the game window's picture while it is covered or unfocused. A blank is not a frame of another window.
            HoldIfAway(Blit(texture, keepBlank: WindowInFront()));
        }
        catch (Exception ex)
        {
            // Keep the last good picture. One bad frame is not a reason to tear the recording down.
            _fault = ex.ToString();
        }
    }

    private bool Blit(ID3D11Texture2D texture, bool keepBlank)
    {
        lock (_draw)
            return Draw(texture, keepBlank);
    }

    private bool Draw(ID3D11Texture2D texture, bool keepBlank)
    {
        var view = ViewFor(texture);
        var stream = new VideoProcessorStream
        {
            Enable = true,
            InputSurface = view,
        };
        _videoContext!.VideoProcessorBlt(_processor, _outputView, _outputFrame++, 1, [stream]);
        _context!.CopyResource(_staging, _output);
        _context.Map(_staging, 0, MapMode.Read, Vortice.Direct3D11.MapFlags.None, out MappedSubresource mapped);
        try
        {
            Pack(mapped.DataPointer, (int)mapped.RowPitch, _scratch, _outputWidth, _outputHeight);
        }
        finally
        {
            _context.Unmap(_staging, 0);
        }

        // While the game is covered, a blank must not replace the last real picture.
        // A dark scene while it is in front is still a frame, and dropping it lets the sound run ahead.
        if (!keepBlank && IsStudioBlack(_scratch, _outputWidth, _outputHeight))
            return false;
        lock (_gate)
        {
            Buffer.BlockCopy(_scratch, 0, _latest, 0, _scratch.Length);
            _hasFrame = true;
        }

        return true;
    }

    private ID3D11VideoProcessorInputView ViewFor(ID3D11Texture2D texture)
    {
        var key = texture.NativePointer;
        if (_views.TryGetValue(key, out var existing))
            return existing;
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
        var offset = 0;
        for (var row = 0; row < height; row++)
        {
            Marshal.Copy(IntPtr.Add(source, row * pitch), dest, offset, width);
            offset += width;
        }

        var uv = IntPtr.Add(source, pitch * height);
        var uvRows = height / 2;
        for (var row = 0; row < uvRows; row++)
        {
            Marshal.Copy(IntPtr.Add(uv, row * pitch), dest, offset, width);
            offset += width;
        }
    }

    private static ID3D11Texture2D OpenTexture(IDirect3DSurface surface)
    {
        var native = ((WinRT.IWinRTObject)surface).NativeObject.ThisPtr;
        var accessId = new Guid("A9B3D012-3DF2-4EE3-B8D1-8695F457D3C1");
        var hr = Marshal.QueryInterface(native, ref accessId, out var accessPtr);
        if (hr < 0)
            Marshal.ThrowExceptionForHR(hr);
        try
        {
            var textureId = new Guid("6f15aaf2-d208-4e89-9ab4-489535d34f9c");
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

    private static int ReadTexture(IntPtr access, ref Guid textureId, out IntPtr texture)
    {
        var vtable = Marshal.ReadIntPtr(access);
        var method = Marshal.ReadIntPtr(vtable, 3 * IntPtr.Size);
        return Marshal.GetDelegateForFunctionPointer<GetInterfaceFn>(method)(access, ref textureId, out texture);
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

    private void HoldIfAway(bool kept)
    {
        // A covered or minimized game stays on the window capture. The monitor would record whatever is in front.
        if (!kept && _hwnd != IntPtr.Zero && !User32.IsIconic(_hwnd) && !AnotherWindowCoversGame())
            RequestMonitor();
        NoteFocus();
    }

    private void NoteFocus()
    {
        if (!WindowInFront())
        {
            _frontSince = 0;
            return;
        }

        var now = Stopwatch.GetTimestamp();
        if (_frontSince == 0)
            _frontSince = now;
        if (now - _frontSince < Stopwatch.Frequency / 2)
            return;
        Interlocked.Exchange(ref _monitorFailed, 0);
        if (_monitorSession != null)
            RequestMonitorStop();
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

    private bool AnotherWindowCoversGame()
    {
        if (_hwnd == IntPtr.Zero || !User32.TryExtendedFrame(_hwnd, out var game))
            return false;
        User32.GetWindowThreadProcessId(_hwnd, out var gamePid);
        var covered = false;
        User32.EnumWindows((hwnd, _) =>
        {
            if (hwnd == _hwnd)
                return false;
            if (Covers(hwnd, gamePid, game))
                covered = true;
            return true;
        }, IntPtr.Zero);
        return covered;
    }

    private static bool Covers(IntPtr hwnd, uint gamePid, User32.Rect game)
    {
        if (hwnd == IntPtr.Zero || !User32.IsWindowVisible(hwnd) || User32.IsIconic(hwnd) || User32.IsCloaked(hwnd))
            return false;
        User32.GetWindowThreadProcessId(hwnd, out var pid);
        if (pid == 0 || pid == gamePid)
            return false;
        if (!User32.TryWindowRect(hwnd, out var rect))
            return false;
        return WindowGrab.Overlaps(
            game.Left,
            game.Top,
            game.Right - game.Left,
            game.Bottom - game.Top,
            rect.Left,
            rect.Top,
            rect.Right - rect.Left,
            rect.Bottom - rect.Top);
    }

    private void RequestMonitor()
    {
        if (_monitorFailed != 0 || _monitorStop != 0 || _device == null || _monitorSession != null)
            return;
        if (Interlocked.CompareExchange(ref _monitorStarting, 1, 0) != 0)
            return;
        ThreadPool.QueueUserWorkItem(_ =>
        {
            try
            {
                StartMonitor();
            }
            catch (Exception ex)
            {
                if (!_disposed)
                {
                    _fault = ex.Message;
                    Interlocked.Exchange(ref _monitorFailed, 1);
                }
            }
            finally
            {
                Interlocked.Exchange(ref _monitorStarting, 0);
            }
        });
    }

    private void StartMonitor()
    {
        if (_disposed || _device == null || _hwnd == IntPtr.Zero || WindowInFront())
            return;
        var monitor = User32.MonitorFromWindow(_hwnd, User32.MonitorDefaultToNearest);
        if (monitor == IntPtr.Zero)
            throw new InvalidOperationException("The game's monitor is not available.");
        _winrtDevice ??= WrapDevice(_device);
        var item = CreateItem(monitor, forMonitor: true);
        var size = item.Size;
        if (size.Width < 64 || size.Height < 64)
            throw new InvalidOperationException("The game's monitor is not available.");
        var pool = Direct3D11CaptureFramePool.CreateFreeThreaded(
            _winrtDevice,
            DirectXPixelFormat.B8G8R8A8UIntNormalized,
            2,
            item.Size);
        GraphicsCaptureSession? session = null;
        ID3D11Texture2D? crop = null;
        try
        {
            session = pool.CreateCaptureSession(item);
            session.IsCursorCaptureEnabled = false;
            TryHideBorder(session);
            crop = CreateColor(_inputWidth, _inputHeight, Format.B8G8R8A8_UNorm);
            lock (_draw)
            {
                if (_disposed || _monitorSession != null)
                {
                    crop.Dispose();
                    session.Dispose();
                    pool.Dispose();
                    return;
                }

                _monitorItem = item;
                _crop = crop;
                _monitorPool = pool;
                _monitorSession = session;
                pool.FrameArrived += OnMonitorFrame;
            }

            session.StartCapture();
        }
        catch
        {
            lock (_draw)
            {
                if (ReferenceEquals(_monitorPool, pool))
                {
                    pool.FrameArrived -= OnMonitorFrame;
                    _monitorSession = null;
                    _monitorPool = null;
                    _monitorItem = null;
                    _crop = null;
                }
            }

            crop?.Dispose();
            session?.Dispose();
            pool.Dispose();
            throw;
        }
    }

    private void OnMonitorFrame(Direct3D11CaptureFramePool sender, object args)
    {
        if (_disposed || NeedsRestart)
            return;
        try
        {
            using var frame = sender.TryGetNextFrame();
            if (frame == null)
                return;
            if (WindowInFront())
            {
                NoteFocus();
                return;
            }

            var size = frame.ContentSize;
            if (size.Width < 64 || size.Height < 64)
                return;
            if (User32.IsIconic(_hwnd) || !User32.IsWindowVisible(_hwnd) || AnotherWindowCoversGame())
                return;
            using var texture = OpenTexture(frame.Surface);
            lock (_draw)
            {
                if (_disposed || _monitorSession == null || WindowInFront())
                    return;
                if (size.Width == _inputWidth && size.Height == _inputHeight)
                {
                    Draw(texture, keepBlank: false);
                    return;
                }

                if (_crop == null || !TryGameBox(size.Width, size.Height, out var box))
                    return;
                _context!.CopySubresourceRegion(_crop, 0, 0, 0, 0, texture, 0, box);
                Draw(_crop, keepBlank: false);
            }
        }
        catch (Exception ex)
        {
            _fault = ex.Message;
        }
    }

    private bool TryGameBox(int frameWidth, int frameHeight, out Box box)
    {
        box = default;
        if (!User32.TryExtendedFrame(_hwnd, out var frame))
            return false;
        var monitor = User32.MonitorFromWindow(_hwnd, User32.MonitorDefaultToNearest);
        if (monitor == IntPtr.Zero)
            return false;
        var info = new User32.MonitorInfo { Size = Marshal.SizeOf<User32.MonitorInfo>() };
        if (!User32.GetMonitorInfo(monitor, ref info))
            return false;
        var monitorWidth = info.Monitor.Right - info.Monitor.Left;
        var monitorHeight = info.Monitor.Bottom - info.Monitor.Top;
        if (!WindowGrab.TryRegion(
                frame.Left,
                frame.Top,
                frame.Right - frame.Left,
                frame.Bottom - frame.Top,
                info.Monitor.Left,
                info.Monitor.Top,
                monitorWidth,
                monitorHeight,
                out var region))
            return false;
        var x = region.OffsetX;
        var y = region.OffsetY;
        var width = region.Width;
        var height = region.Height;
        if ((monitorWidth != frameWidth || monitorHeight != frameHeight) && monitorWidth > 1 && monitorHeight > 1)
        {
            x = (int)((long)x * frameWidth / monitorWidth);
            y = (int)((long)y * frameHeight / monitorHeight);
            width = (int)((long)width * frameWidth / monitorWidth);
            height = (int)((long)height * frameHeight / monitorHeight);
        }

        if (Math.Abs(width - _inputWidth) > 8 || Math.Abs(height - _inputHeight) > 8)
            return false;
        width = _inputWidth;
        height = _inputHeight;
        if (x + width > frameWidth)
            x = frameWidth - width;
        if (y + height > frameHeight)
            y = frameHeight - height;
        if (x < 0 || y < 0)
            return false;
        box = new Box(x, y, 0, x + width, y + height, 1);
        return true;
    }

    private void RequestMonitorStop()
    {
        if (_monitorSession == null)
            return;
        if (Interlocked.CompareExchange(ref _monitorStop, 1, 0) != 0)
            return;
        ThreadPool.QueueUserWorkItem(_ =>
        {
            try
            {
                StopMonitor();
            }
            catch (Exception ex)
            {
                _fault = ex.Message;
            }
            finally
            {
                Interlocked.Exchange(ref _monitorStop, 0);
            }
        });
    }

    private void StopMonitor()
    {
        Direct3D11CaptureFramePool? pool;
        GraphicsCaptureSession? session;
        ID3D11Texture2D? crop;
        lock (_draw)
        {
            pool = _monitorPool;
            session = _monitorSession;
            crop = _crop;
            if (pool != null)
                pool.FrameArrived -= OnMonitorFrame;
            _monitorPool = null;
            _monitorSession = null;
            _monitorItem = null;
            _crop = null;
            ReleaseViews();
        }

        try
        {
            session?.Dispose();
            pool?.Dispose();
        }
        catch
        {
            // The monitor can already be gone.
        }

        crop?.Dispose();
    }

    private void ReleaseViews()
    {
        foreach (var view in _views.Values)
            view.Dispose();
        _views.Clear();
    }

    private static GraphicsCaptureItem CreateItem(IntPtr handle, bool forMonitor = false)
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
            IntPtr itemPtr;
            hr = forMonitor
                ? factory.CreateForMonitor(handle, ref itemId, out itemPtr)
                : factory.CreateForWindow(handle, ref itemId, out itemPtr);
            if (hr < 0)
                throw new InvalidOperationException(forMonitor
                    ? "The game's monitor is not available."
                    : "Couldn't capture that game window.");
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

    private static void TryHideBorder(GraphicsCaptureSession session)
    {
        var unknown = IntPtr.Zero;
        var session3 = IntPtr.Zero;
        try
        {
            unknown = Marshal.GetIUnknownForObject(session);
            var iid = typeof(IGraphicsCaptureSession3).GUID;
            if (Marshal.QueryInterface(unknown, in iid, out session3) != 0 || session3 == IntPtr.Zero)
                return;
            var border = (IGraphicsCaptureSession3)Marshal.GetObjectForIUnknown(session3);
            border.put_IsBorderRequired(0);
        }
        catch
        {
            // Windows 10 always draws the capture border.
        }
        finally
        {
            if (session3 != IntPtr.Zero)
                Marshal.Release(session3);
            if (unknown != IntPtr.Zero)
                Marshal.Release(unknown);
        }
    }

    [ComImport]
    [Guid("F2CDD966-22AE-5EA1-9596-3A289344C3BE")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IGraphicsCaptureSession3
    {
        void GetIids(out uint iidCount, out IntPtr iids);
        void GetRuntimeClassName(out IntPtr className);
        void GetTrustLevel(out int trustLevel);
        void get_IsBorderRequired(out byte value);
        void put_IsBorderRequired(byte value);
    }

    [ComImport]
    [Guid("3628E81B-3CAC-4C60-B7F4-23CE0E0C3356")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IGraphicsCaptureItemInterop
    {
        [PreserveSig]
        int CreateForWindow(IntPtr window, ref Guid iid, out IntPtr item);

        [PreserveSig]
        int CreateForMonitor(IntPtr monitor, ref Guid iid, out IntPtr item);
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
