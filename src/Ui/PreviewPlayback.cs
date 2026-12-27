using System.Buffers;

namespace RipClipShip.Ui;

// One instance per seek. All blocking decoder and audio calls run off the UI
// thread. The frame callback must consume the pixels before returning.
internal sealed class PreviewPlayback(string ffmpeg, string file, ClipMetadata info, EncoderKind gpu, int[] selected, bool reduced = false, PreviewSession? session = null, bool detail = false)
{
    private volatile int[] _selected = selected;
    private volatile PreviewAudio? _audio;

    internal void Select(int[] tracks)
    {
        _selected = tracks;
        _audio?.Select(tracks);
    }

    internal void Run(double start, double end, bool still, Action<byte[], double> present, CancellationToken token)
    {
        var (width, height) = PreviewDecoder.Size(info, still, reduced, detail);
        var bytes = width * height * 4;
        var frame = ArrayPool<byte>.Shared.Rent(bytes);
        PreviewDecoder? video = null;
        using var decoding = CancellationTokenSource.CreateLinkedTokenSource(token);
        decoding.CancelAfter(TimeSpan.FromSeconds(10));
        try
        {
            using var audio = !still && info.Tracks is { Count: > 0 } tracks
                ? new PreviewAudio(ffmpeg, file, tracks.Count, _selected, start, end - start, decoding.Token)
                : null;
            _audio = audio;
            audio?.Select(_selected);
            bool Read(double time, bool seek)
            {
                var pixels = frame.AsSpan(0, bytes);
                if (video != null) return video.Read(pixels) == bytes;
                if (session?.Read(time, seek, reduced, pixels, decoding.Token, still, detail) == true) return true;
                // Resume at the requested timestamp if the native decoder stopped working.
                decoding.Token.ThrowIfCancellationRequested();
                video = FirstFrame(time, still, pixels, decoding.Token);
                return true;
            }
            Read(start, true);
            decoding.CancelAfter(Timeout.Infinite);
            decoding.Token.ThrowIfCancellationRequested();
            present(frame, start);
            if (still)
                return;

            token.ThrowIfCancellationRequested();
            audio?.Play();
            var clock = Stopwatch.StartNew();
            double Position() => audio?.Position ?? clock.Elapsed.TotalSeconds;
            void WaitUntil(double due)
            {
                while (Position() < due)
                {
                    var remaining = due - Position();
                    if (clock.Elapsed.TotalSeconds > due + 5)
                        throw new IOException("The audio device is not advancing. Check your output device.");
                    token.WaitHandle.WaitOne(Math.Clamp((int)(remaining * 1000), 1, 30));
                    token.ThrowIfCancellationRequested();
                }
            }

            var length = end - start;
            for (var index = 1; ; index++)
            {
                var due = (double)index / PreviewDecoder.Fps;
                if (due >= length || !Read(start + due, false))
                    break;
                WaitUntil(due);
                // Drop late pictures instead of letting video drift behind sound.
                if (Position() - due < 1d / PreviewDecoder.Fps)
                    present(frame, start + due);
            }
            WaitUntil(length);
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested && decoding.IsCancellationRequested)
        {
            throw new IOException("The preview took too long to open. Press Play to retry.");
        }
        finally
        {
            video?.Dispose();
            _audio = null;
            ArrayPool<byte>.Shared.Return(frame);
        }
    }

    private PreviewDecoder FirstFrame(double start, bool still, Span<byte> frame, CancellationToken token)
    {
        var decoder = still ? EncoderKind.None : gpu;
        while (true)
        {
            var video = new PreviewDecoder(ffmpeg, PreviewDecoder.Video(file, info, decoder, start, still, reduced, detail), token);
            try
            {
                if (video.Read(frame) != frame.Length)
                    throw new FfmpegException("No video frame was available at this position.");
                return video;
            }
            catch (FfmpegException) when (decoder != EncoderKind.None)
            {
                video.Dispose();
                // A GPU that can encode H.264 may not support AV1 decoding.
                decoder = EncoderKind.None;
            }
            catch
            {
                video.Dispose();
                throw;
            }
        }
    }
}
