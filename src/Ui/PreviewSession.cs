using FFmpeg.AutoGen;
using static FFmpeg.AutoGen.ffmpeg;

namespace RipClipShip.Ui;

// One owner per selected file. Access and teardown are serialized by the editor's preview slot.
internal sealed class PreviewSession(string executable, string file, ClipMetadata info) : IDisposable
{
    private NativePreview? _reader;
    private bool _disabled;
    internal int Opens { get; private set; }
    internal string? Failure { get; private set; }

    internal bool Read(double time, bool seek, bool reduced, Span<byte> pixels, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (_disabled) return false;
        try
        {
            var size = PreviewDecoder.Size(info, reduced: reduced);
            if (_reader == null || _reader.Size != size)
            {
                Dispose();
                _reader = new NativePreview(Path.GetDirectoryName(executable)!, file, info, size);
                Opens++;
                seek = true;
            }
            _reader.Read(time, seek, pixels, token);
            return true;
        }
        catch (OperationCanceledException) { _reader?.Invalidate(); throw; }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Failure = ex.Message;
            Debug.WriteLine($"Using process preview: {Failure}");
            _disabled = true;
            Dispose();
            return false;
        }
    }

    public void Dispose()
    {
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
    private int _stream;
    private long _origin;
    private double _ticks;
    private double _position = double.NegativeInfinity;
    private bool _draining;
    internal (int Width, int Height) Size { get; }

    private static void Check(int code)
    {
        if (code < 0) throw new IOException($"Preview decoder error {code}");
    }

    internal NativePreview(string directory, string file, ClipMetadata info, (int Width, int Height) size)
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
            var decoder = avcodec_find_decoder_by_name(info.IsAv1 ? "av1_cuvid" : "h264_cuvid");
            if (decoder == null || decoder->id != stream->codecpar->codec_id)
                throw new NotSupportedException("No matching hardware decoder.");
            _codec = avcodec_alloc_context3(decoder);
            if (_codec == null) throw new OutOfMemoryException();
            Check(avcodec_parameters_to_context(_codec, stream->codecpar));
            _codec->pkt_timebase = stream->time_base;
            Check(av_opt_set(_codec->priv_data, "resize", $"{size.Width}x{size.Height}", 0));
            Check(avcodec_open2(_codec, decoder, null));
            _packet = av_packet_alloc();
            _frame = av_frame_alloc();
            _output = av_frame_alloc();
            if (_packet == null || _frame == null || _output == null) throw new OutOfMemoryException();
            _output->format = (int)AVPixelFormat.AV_PIX_FMT_BGRA;
            _output->width = size.Width;
            _output->height = size.Height;
            Check(av_frame_get_buffer(_output, 32));
        }
        catch { Dispose(); throw; }
    }

    internal void Invalidate() => _position = double.NegativeInfinity;

    internal void Read(double time, bool seek, Span<byte> pixels, CancellationToken token)
    {
        // Short forward jumps can reuse decoded reference frames. Reverse jumps need a keyframe.
        if (seek && (time < _position || time - _position > 0.5 || _draining))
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
        if (_frame->width != Size.Width || _frame->height != Size.Height ||
            _frame->format != (int)AVPixelFormat.AV_PIX_FMT_NV12)
            throw new NotSupportedException("Unsupported hardware preview format.");
        if (_scale == null)
        {
            _scale = sws_getContext(Size.Width, Size.Height, AVPixelFormat.AV_PIX_FMT_NV12,
                Size.Width, Size.Height, AVPixelFormat.AV_PIX_FMT_BGRA, 1, null, null, null);
            if (_scale == null) throw new IOException("Cannot create preview scaler.");
            var bt709 = *(int_array4*)sws_getCoefficients(SWS_CS_ITU709);
            Check(sws_setColorspaceDetails(_scale, in bt709, _frame->color_range == AVColorRange.AVCOL_RANGE_JPEG ? 1 : 0,
                in bt709, 1, 0, 65536, 65536));
        }
        Check(sws_scale_frame(_scale, _output, _frame));
        int stride = Size.Width * 4;
        for (int y = 0; y < Size.Height; y++)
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
