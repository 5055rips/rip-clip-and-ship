using FFmpeg.AutoGen;
using static FFmpeg.AutoGen.ffmpeg;

namespace RipClipShip.Ui;

// One owner per selected file. Access and teardown are serialized by the editor's preview slot.
internal sealed class PreviewSession(string executable, string file, ClipMetadata info, bool preferHardware = true) : IDisposable
{
    private NativePreview? _reader;
    // Eight exact drag targets per clip, at most 8 * 640 * 360 * 4 bytes.
    // Never substitute a nearby timestamp or a scrub bitmap for a detailed still.
    private readonly (double Time, byte[]? Pixels)[] _recent = new (double, byte[]?)[8];
    private int _next;
    internal int CacheHits { get; private set; }
    internal int CachedBytes => _recent.Sum(entry => entry.Pixels?.Length ?? 0);
    private bool _disabled;
    private bool _hardware = preferHardware;
    internal int Opens { get; private set; }
    internal string? Failure { get; private set; }

    internal bool Read(double time, bool seek, bool reduced, Span<byte> pixels, CancellationToken token, bool still = false, bool detail = false)
    {
        token.ThrowIfCancellationRequested();
        // Preserve D3D11 playback on other GPUs. Use a persistent software reader for scrubbing.
        if (_disabled || (!still && !_hardware)) return false;
        try
        {
            // Keep the same decoder and decoded source frame across drag and release.
            var size = PreviewDecoder.Size(info, reduced: !still && reduced);
            var target = PreviewDecoder.Size(info, still, reduced, detail);
            if (_reader == null || _reader.Size != size)
            {
                Dispose();
                _reader = new NativePreview(Path.GetDirectoryName(executable)!, file, info, size, _hardware);
                Opens++;
                seek = true;
            }
            bool cache = still && seek && !detail;
            int bytes = target.Width * target.Height * 4;
            if (cache)
            {
                foreach (var entry in _recent)
                {
                    if (entry.Time != time || entry.Pixels?.Length != bytes) continue;
                    entry.Pixels.AsSpan().CopyTo(pixels);
                    CacheHits++;
                    return true;
                }
            }
            _reader.Read(time, seek, pixels, token, target);
            if (cache)
            {
                token.ThrowIfCancellationRequested();
                var buffer = _recent[_next].Pixels ?? new byte[bytes];
                pixels[..bytes].CopyTo(buffer);
                _recent[_next] = (time, buffer);
                _next = (_next + 1) % _recent.Length;
            }
            return true;
        }
        catch (OperationCanceledException) { _reader?.Invalidate(); throw; }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            if (_hardware && ex is not FileNotFoundException and not DllNotFoundException)
            {
                Dispose();
                _hardware = false;
                Debug.WriteLine($"Hardware preview unavailable: {ex.Message}");
                return Read(time, true, reduced, pixels, token, still, detail);
            }
            Failure = ex.Message;
            Debug.WriteLine($"Using process preview: {Failure}");
            _disabled = true;
            Dispose();
            return false;
        }
    }

    public void Dispose()
    {
        Array.Clear(_recent);
        _next = 0;
        _reader?.Dispose();
        _reader = null;
    }
}

internal unsafe sealed class NativePreview : IDisposable
{
    private AVFormatContext* _input;
    private AVCodecContext* _codec;
    private AVFrame* _frame;
    private AVFrame* _output;
    private AVPacket* _packet;
    private SwsContext* _scale;
    private (int Width, int Height, int Format) _inputShape;
    private int _stream;
    private long _origin;
    private double _ticks;
    private double _position = double.NegativeInfinity;
    private bool _draining;
    private double _lastTarget = double.NaN;
    internal (int Width, int Height) Size { get; }

    private static void Check(int code)
    {
        if (code < 0) throw new IOException($"Preview decoder error {code}");
    }

    internal NativePreview(string directory, string file, ClipMetadata info, (int Width, int Height) size, bool hardware)
    {
        Size = size;
        if (!File.Exists(Path.Combine(directory, "avformat-62.dll")) || !File.Exists(file))
            throw new FileNotFoundException("Native preview files unavailable.");
        RootPath = directory;
        if (avformat_version() >> 16 != 62 || avcodec_version() >> 16 != 62 ||
            avutil_version() >> 16 != 60 || swscale_version() >> 16 != 9)
            throw new NotSupportedException("Preview requires FFmpeg 8.");
        try
        {
            AVFormatContext* input = null;
            Check(avformat_open_input(&input, file, null, null));
            _input = input;
            Check(avformat_find_stream_info(input, null));
            _stream = av_find_best_stream(input, AVMediaType.AVMEDIA_TYPE_VIDEO, -1, -1, null, 0);
            Check(_stream);
            var stream = input->streams[_stream];
            _ticks = (double)stream->time_base.den / stream->time_base.num;
            _origin = stream->start_time == AV_NOPTS_VALUE ? 0 : stream->start_time;
            var decoder = hardware
                ? avcodec_find_decoder_by_name(info.IsAv1 ? "av1_cuvid" : "h264_cuvid")
                : avcodec_find_decoder(stream->codecpar->codec_id);
            if (decoder == null || decoder->id != stream->codecpar->codec_id)
                throw new NotSupportedException("No matching preview decoder.");
            _codec = avcodec_alloc_context3(decoder);
            if (_codec == null) throw new OutOfMemoryException();
            Check(avcodec_parameters_to_context(_codec, stream->codecpar));
            _codec->pkt_timebase = stream->time_base;
            if (hardware)
                Check(av_opt_set(_codec->priv_data, "resize", $"{size.Width}x{size.Height}", 0));
            else
                _codec->thread_count = Math.Min(2, Environment.ProcessorCount);
            Check(avcodec_open2(_codec, decoder, null));
            _packet = av_packet_alloc();
            _frame = av_frame_alloc();
            _output = av_frame_alloc();
            if (_packet == null || _frame == null || _output == null) throw new OutOfMemoryException();
        }
        catch { Dispose(); throw; }
    }

    internal void Invalidate()
    {
        _lastTarget = double.NaN;
        _position = double.NegativeInfinity;
    }

    internal void Read(double time, bool seek, Span<byte> pixels, CancellationToken token, (int Width, int Height) target)
    {
        // Short forward jumps can reuse decoded reference frames. Reverse jumps need a keyframe.
        if (seek && time != _lastTarget && (time < _position || time - _position > 0.5 || _draining))
        {
            Check(av_seek_frame(_input, _stream, _origin + (long)Math.Floor(time * _ticks), AVSEEK_FLAG_BACKWARD));
            avcodec_flush_buffers(_codec);
            _position = double.NegativeInfinity;
            _draining = false;
        }
        while (_position + 0.000001 < time)
        {
            token.ThrowIfCancellationRequested();
            int rc = avcodec_receive_frame(_codec, _frame);
            if (rc == AVERROR(EAGAIN))
            {
                if (_draining) throw new EndOfStreamException();
                SendPacket(token);
                continue;
            }
            Check(rc);
            if (_frame->best_effort_timestamp == AV_NOPTS_VALUE) throw new IOException("Missing timestamp.");
            _position = (_frame->best_effort_timestamp - _origin) / _ticks;
        }
        token.ThrowIfCancellationRequested();
        // An off-grid request can precede the decoded timestamp. Reuse that frame for refinement.
        _lastTarget = time;
        if (_output->width != target.Width || _output->height != target.Height)
        {
            if (_scale != null) { sws_freeContext(_scale); _scale = null; }
            av_frame_unref(_output);
            _output->format = (int)AVPixelFormat.AV_PIX_FMT_BGRA;
            _output->width = target.Width;
            _output->height = target.Height;
            Check(av_frame_get_buffer(_output, 32));
        }
        var shape = (_frame->width, _frame->height, _frame->format);
        if (_scale == null || _inputShape != shape)
        {
            if (_scale != null) sws_freeContext(_scale);
            _inputShape = shape;
            _scale = sws_getContext(_frame->width, _frame->height, (AVPixelFormat)_frame->format,
                target.Width, target.Height, AVPixelFormat.AV_PIX_FMT_BGRA, 1, null, null, null);
            if (_scale == null) throw new IOException("Cannot create preview scaler.");
            var bt709 = *(int_array4*)sws_getCoefficients(SWS_CS_ITU709);
            Check(sws_setColorspaceDetails(_scale, in bt709, _frame->color_range == AVColorRange.AVCOL_RANGE_JPEG ? 1 : 0,
                in bt709, 1, 0, 65536, 65536));
        }
        Check(sws_scale_frame(_scale, _output, _frame));
        int stride = target.Width * 4;
        for (int y = 0; y < target.Height; y++)
            new ReadOnlySpan<byte>(_output->data[0] + y * _output->linesize[0], stride).CopyTo(pixels.Slice(y * stride, stride));
    }

    private void SendPacket(CancellationToken token)
    {
        while (true)
        {
            token.ThrowIfCancellationRequested();
            var rc = av_read_frame(_input, _packet);
            if (rc == AVERROR_EOF)
            {
                _draining = true;
                Check(avcodec_send_packet(_codec, null));
                return;
            }
            Check(rc);
            try
            {
                if (_packet->stream_index != _stream) continue;
                Check(avcodec_send_packet(_codec, _packet));
                return;
            }
            finally { av_packet_unref(_packet); }
        }
    }

    public void Dispose()
    {
        if (_scale != null) { sws_freeContext(_scale); _scale = null; }
        fixed (AVFrame** p = &_frame) av_frame_free(p);
        fixed (AVFrame** p = &_output) av_frame_free(p);
        fixed (AVPacket** p = &_packet) av_packet_free(p);
        fixed (AVCodecContext** p = &_codec) avcodec_free_context(p);
        fixed (AVFormatContext** p = &_input) avformat_close_input(p);
    }
}
