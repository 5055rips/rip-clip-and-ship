using System.Runtime.InteropServices;
using NAudio.Wave;

namespace RipClipShip.Ui;

// WaveOut pulls a small block on its own playback thread. Changing the mix
// takes effect at the next block without seeking either decoder.
internal sealed class PreviewAudio : IWaveProvider, IDisposable
{
    private readonly PreviewDecoder _decoder;
    private readonly int _tracks;
    private readonly WaveOutEvent _output = new() { DesiredLatency = 90, NumberOfBuffers = 3 };
    private readonly TaskCompletionSource _stopped = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private volatile int[] _selected;
    private byte[] _pcm = [];
    private bool _started;
    public WaveFormat WaveFormat { get; } = new(48000, 16, 2);

    internal PreviewAudio(string ffmpeg, string file, int tracks, int[] selected, double start, double length, CancellationToken token)
    {
        _tracks = tracks;
        _selected = selected;
        _decoder = new PreviewDecoder(ffmpeg, PreviewDecoder.Audio(file, tracks, start, length), token);
        _output.PlaybackStopped += (_, e) =>
        {
            if (e.Exception != null)
                _stopped.TrySetException(e.Exception);
            else
                _stopped.TrySetResult();
        };
    }

    internal void Select(int[] selected) => _selected = selected;

    internal void Play()
    {
        _output.Init(this);
        _output.Play();
        _started = true;
    }

    internal double Position
    {
        get
        {
            if (_stopped.Task.IsCompleted)
            {
                _stopped.Task.GetAwaiter().GetResult();
                throw new IOException("The audio device stopped. Check your output device and press Play again.");
            }
            return (double)_output.GetPosition() / WaveFormat.AverageBytesPerSecond;
        }
    }

    public int Read(byte[] buffer, int offset, int count)
    {
        var bytes = count * _tracks;
        if (_pcm.Length < bytes)
            _pcm = new byte[bytes];
        var read = _decoder.Read(_pcm.AsSpan(0, bytes));
        var output = buffer.AsSpan(offset, count);
        var written = read / (4 * _tracks) * 4;
        Mix(MemoryMarshal.Cast<byte, short>(_pcm), MemoryMarshal.Cast<byte, short>(output[..written]), _tracks, _selected);
        // Keep the audio clock running through the last partial buffer. Video
        // owns the end of the selection and stops output at the trim point.
        output[written..].Clear();
        return count;
    }

    internal static void Mix(ReadOnlySpan<short> input, Span<short> output, int tracks, int[] selected)
    {
        for (int i = 0; i < output.Length; i += 2)
        {
            int left = 0, right = 0;
            foreach (var track in selected)
            {
                var at = i * tracks + track * 2;
                left += input[at];
                right += input[at + 1];
            }
            output[i] = (short)Math.Clamp(left, short.MinValue, short.MaxValue);
            output[i + 1] = (short)Math.Clamp(right, short.MinValue, short.MaxValue);
        }
    }

    public void Dispose()
    {
        if (_started)
        {
            _output.Stop();
            // Don't close the PCM pipe while WaveOut is still reading it.
            try { _stopped.Task.GetAwaiter().GetResult(); }
            catch (Exception) { /* Playback errors are reported by Position. */ }
        }
        try { _output.Dispose(); }
        catch (SEHException ex)
        {
            // Some drivers fail in waveOutClose after playback has stopped.
            // Do not mask the playback result or leave the PCM process running.
            Debug.WriteLine($"WaveOut close failed: {ex.Message}");
        }
        finally { _decoder.Dispose(); }
    }
}
