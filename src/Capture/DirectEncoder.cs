using FFmpeg.AutoGen;
using System.Runtime.InteropServices;
using D3D = Vortice.Direct3D11;
using static FFmpeg.AutoGen.ffmpeg;
namespace RipClipShip.Capture;

// Direct D3D11 NVENC. The capture device owns the input textures. Only packets leave VRAM.
internal unsafe sealed class DirectEncoder : IDisposable
{
    private AVBufferRef* device;
    private AVBufferRef* pool;
    private AVCodecContext* codec;
    private AVPacket* packet;
    private long nextKey;
    internal bool Av1 { get; }
    internal byte[] Header { get; } = [];
    static void Check(int code) { if (code < 0) throw new InvalidOperationException("FFmpeg " + code); }
    public DirectEncoder(D3D.ID3D11Device gpu, int w, int h, int fps, int bits, string directory, bool av1 = false)
    {
        Av1 = av1;
        RootPath = directory;
        if ((avcodec_version() >> 16) != 62 || (avutil_version() >> 16) != 60) throw new NotSupportedException("Requires FFmpeg 8.");
        try
        {
            device = av_hwdevice_ctx_alloc(AVHWDeviceType.AV_HWDEVICE_TYPE_D3D11VA);
            if (device == null) throw new InvalidOperationException("device");
            var dev = (AVHWDeviceContext*)device->data;
            // The FFmpeg device context releases its own COM reference on shutdown.
            Marshal.AddRef(gpu.NativePointer);
            ((AVD3D11VADeviceContext*)dev->hwctx)->device = (FFmpeg.AutoGen.ID3D11Device*)gpu.NativePointer;
            Check(av_hwdevice_ctx_init(device));
            pool = av_hwframe_ctx_alloc(device);
            if (pool == null) throw new InvalidOperationException("pool");
            var ctx = (AVHWFramesContext*)pool->data;
            ctx->format = AVPixelFormat.AV_PIX_FMT_D3D11;
            ctx->sw_format = AVPixelFormat.AV_PIX_FMT_NV12;
            ctx->width = w; ctx->height = h;
            Check(av_hwframe_ctx_init(pool));
            var enc = avcodec_find_encoder_by_name(av1 ? "av1_nvenc" : "h264_nvenc");
            if (enc == null) throw new InvalidOperationException("NVENC");
            codec = avcodec_alloc_context3(enc);
            if (codec == null) throw new OutOfMemoryException();
            codec->width = w; codec->height = h;
            codec->time_base = new AVRational { num = 1, den = 1000000 };
            codec->framerate = new AVRational { num = fps, den = 1 };
            codec->hw_frames_ctx = av_buffer_ref(pool);
            if (codec->hw_frames_ctx == null) throw new OutOfMemoryException();
            codec->pix_fmt = ctx->format;
            codec->color_range = AVColorRange.AVCOL_RANGE_MPEG;
            codec->colorspace = AVColorSpace.AVCOL_SPC_BT709;
            codec->color_primaries = AVColorPrimaries.AVCOL_PRI_BT709;
            codec->color_trc = AVColorTransferCharacteristic.AVCOL_TRC_BT709;
            codec->bit_rate = codec->rc_max_rate = codec->rc_buffer_size = bits;
            codec->gop_size = fps; codec->max_b_frames = 0;
            foreach (var (key, val) in new[] { ("preset", av1 ? "p5" : "p4"), ("tune", av1 ? "hq" : "ll"), ("rc", "cbr"), ("delay", "0"), ("forced-idr", "1") })
                Check(av_opt_set(codec->priv_data, key, val, 0));
            if (av1)
            {
                // The fragmented MP4 muxer needs sequence metadata before its first fragment.
                codec->flags |= AV_CODEC_FLAG_GLOBAL_HEADER;
                Check(av_opt_set(codec->priv_data, "spatial-aq", "1", 0));
                Check(av_opt_set(codec->priv_data, "temporal-aq", "1", 0));
            }
            else Check(av_opt_set(codec->priv_data, "profile", "high", 0));
            Check(avcodec_open2(codec, enc, null));
            if (av1)
            {
                if (codec->extradata_size <= 0 || codec->extradata == null)
                    throw new InvalidOperationException("Missing AV1 sequence header.");
                Header = new ReadOnlySpan<byte>(codec->extradata, codec->extradata_size).ToArray();
            }
            packet = av_packet_alloc();
            if (packet == null) throw new OutOfMemoryException();
        }
        catch { Dispose(); throw; }
    }
    public nint Copy(D3D.ID3D11DeviceContext context, D3D.ID3D11Texture2D source)
    {
        var frame = av_frame_alloc();
        if (frame == null) throw new OutOfMemoryException();
        try
        {
            Check(av_hwframe_get_buffer(pool, frame, 0));
            if (frame->data[1] != null) throw new InvalidOperationException("Unexpected array texture");
            var ptr = (nint)frame->data[0];
            if (ptr == 0) throw new InvalidOperationException("No texture");
            Marshal.AddRef(ptr);
            using var tex = new D3D.ID3D11Texture2D(ptr);
            context.CopyResource(tex, source);
            return (nint)frame;
        }
        catch { av_frame_free(&frame); throw; }
    }
    public static void Release(nint ptr) { var f = (AVFrame*)ptr; av_frame_free(&f); }
    public void Send(nint ptr, long pts, NutMux mux, Stream output, PipelineTiming? timing = null, double budget = 0)
    {
        var f = (AVFrame*)ptr;
        f->pts = pts;
        var key = pts >= nextKey;
        if (key) nextKey = (pts / 1000000 + 1) * 1000000;
        f->pict_type = key ? AVPictureType.AV_PICTURE_TYPE_I : AVPictureType.AV_PICTURE_TYPE_NONE;
        var started = Stopwatch.GetTimestamp();
        double pipeMs = 0;
        Check(avcodec_send_frame(codec, f));
        while (true)
        {
            var rc = avcodec_receive_packet(codec, packet);
            if (rc == AVERROR(EAGAIN)) break;
            Check(rc);
            var writeAt = Stopwatch.GetTimestamp();
            try { mux.WritePacket(output, new ReadOnlySpan<byte>(packet->data, packet->size), packet->pts, (packet->flags & 1) != 0); }
            finally { av_packet_unref(packet); }
            var elapsed = Stopwatch.GetElapsedTime(writeAt).TotalMilliseconds;
            pipeMs += elapsed;
            timing?.Pipe.Add(elapsed, budget);
        }
        timing?.Encode.Add(Stopwatch.GetElapsedTime(started).TotalMilliseconds - pipeMs, budget);
    }
    public void Dispose()
    {
        var p = packet; packet = null; av_packet_free(&p);
        var c = codec; codec = null; avcodec_free_context(&c);
        var a = pool; pool = null; av_buffer_unref(&a);
        var b = device; device = null; av_buffer_unref(&b);
    }
}
