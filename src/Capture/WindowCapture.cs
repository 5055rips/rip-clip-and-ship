using System.Runtime.InteropServices;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DXGI;
using Windows.Graphics.Capture;
using Windows.Graphics.DirectX;
using Windows.Graphics.DirectX.Direct3D11;

namespace RipClipShip.Capture;

// Windows Graphics Capture of one game window. Frames are converted on the GPU
// from full-range sRGB to BT.709 studio NV12, which is what a normal player expands.
public sealed class WindowCapture : IDisposable
{
    public const int JitterMilliseconds = 150;

    private readonly object _gate = new();
    private readonly int _outputWidth;
    private readonly int _outputHeight;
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
    private int _inputWidth;
    private int _inputHeight;
    private int _needsRestart;
    private uint _outputFrame;
    private bool _hasFrame;
    private bool _disposed;
    private string? _fault;

    public string? Fault => _fault;

    public int Width => _outputWidth;
    public int Height => _outputHeight;
    public int FrameBytes => _outputWidth * _outputHeight * 3 / 2;
    public bool NeedsRestart => Volatile.Read(ref _needsRestart) != 0;

    private WindowCapture(int outputWidth, int outputHeight)
    {
        _outputWidth = outputWidth;
        _outputHeight = outputHeight;
        _latest = new byte[FrameBytes];
        _scratch = new byte[FrameBytes];
        FillStudioBlack(_latest, outputWidth, outputHeight);
    }

    public static WindowCapture Start(IntPtr hwnd, int maxHeight)
    {
        if (hwnd == IntPtr.Zero)
            throw new InvalidOperationException("The game window is not open.");
        var item = CreateItem(hwnd);
        var size = item.Size;
        if (size.Width < 64 || size.Height < 64)
            throw new InvalidOperationException("The game window is too small to record.");
        if (!FrameSize.TryFit(size.Width, size.Height, maxHeight, out var width, out var height))
            throw new InvalidOperationException("Could not size the capture.");

        var capture = new WindowCapture(width, height);
        try
        {
            capture.Open(item, size.Width, size.Height);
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

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        Volatile.Write(ref _needsRestart, 1);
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

        foreach (var view in _views.Values)
            view.Dispose();
        _views.Clear();
        _outputView?.Dispose();
        _output?.Dispose();
        _staging?.Dispose();
        _processor?.Dispose();
        _enumerator?.Dispose();
        _videoContext?.Dispose();
        _videoDevice?.Dispose();
        _context?.Dispose();
        _device?.Dispose();
    }

    private void Open(GraphicsCaptureItem item, int inputWidth, int inputHeight)
    {
        _item = item;
        _inputWidth = inputWidth;
        _inputHeight = inputHeight;
        FeatureLevel[] levels = [FeatureLevel.Level_11_1, FeatureLevel.Level_11_0];
        D3D11.D3D11CreateDevice(
            IntPtr.Zero,
            DriverType.Hardware,
            DeviceCreationFlags.BgraSupport | DeviceCreationFlags.VideoSupport,
            levels,
            out _device,
            out _context).CheckError();
        using (var multithread = _device.QueryInterface<ID3D11Multithread>())
            multithread.SetMultithreadProtected(true);

        _videoDevice = _device.QueryInterface<ID3D11VideoDevice>();
        _videoContext = _context.QueryInterface<ID3D11VideoContext>();
        BuildProcessor(inputWidth, inputHeight);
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

    private void BuildProcessor(int inputWidth, int inputHeight)
    {
        var content = new VideoProcessorContentDescription
        {
            InputFrameFormat = VideoFrameFormat.Progressive,
            InputFrameRate = new Rational(60, 1),
            InputWidth = (uint)inputWidth,
            InputHeight = (uint)inputHeight,
            OutputFrameRate = new Rational(60, 1),
            OutputWidth = (uint)_outputWidth,
            OutputHeight = (uint)_outputHeight,
            Usage = VideoUsage.PlaybackNormal,
        };
        _videoDevice!.CreateVideoProcessorEnumerator(ref content, out _enumerator).CheckError();
        _videoDevice.CreateVideoProcessor(_enumerator, 0, out _processor).CheckError();
        using var context1 = _videoContext!.QueryInterface<ID3D11VideoContext1>();
        context1.VideoProcessorSetStreamColorSpace1(_processor, 0, ColorSpaceType.RgbFullG22NoneP709);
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
            Blit(texture);
        }
        catch (Exception ex)
        {
            // Keep the last good picture. One bad frame is not a reason to tear the recording down.
            _fault = ex.ToString();
        }
    }

    private void Blit(ID3D11Texture2D texture)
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

        lock (_gate)
        {
            Buffer.BlockCopy(_scratch, 0, _latest, 0, _scratch.Length);
            _hasFrame = true;
        }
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

    private static GraphicsCaptureItem CreateItem(IntPtr hwnd)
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
            hr = factory.CreateForWindow(hwnd, ref itemId, out var itemPtr);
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

    private static void TryHideBorder(GraphicsCaptureSession session)
    {
        try
        {
            session.GetType().GetProperty("IsBorderRequired")?.SetValue(session, false);
        }
        catch
        {
            // Older Windows always draws the capture border.
        }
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
