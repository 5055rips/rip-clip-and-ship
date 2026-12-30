namespace RipClipShip.Export;

internal readonly record struct FileStamp(long Bytes, long Modified)
{
    internal static FileStamp Read(string path)
    {
        var file = new FileInfo(path);
        return new(file.Length, file.LastWriteTimeUtc.Ticks);
    }
}

internal sealed record DiscordRequest(string Source, FileStamp Stamp, double Duration, double Start, double End,
    string Codec, long Cap, long Piece, string? Audio, bool PlainMp4, bool CanDecodeOnGpu = false, int SideCrop = 0)
{
    internal bool Whole => Start == 0 && End == Duration;
    internal bool Direct => SideCrop == 0 && Whole && PlainMp4 && Stamp.Bytes > 0 && Stamp.Bytes <= Cap;
    internal int[]? Tracks => Audio?.Split(',', StringSplitOptions.RemoveEmptyEntries).Select(int.Parse).ToArray();

    internal static bool Unchanged(ClipMetadata info, string codec, int[]? tracks) =>
        info.PlainMp4 && (codec == "AV1" ? info.IsAv1 : codec == "H.264" && info.VideoCodec == "h264") &&
        info.Tracks != null && tracks != null && info.Tracks.Count == tracks.Length &&
        (tracks.Length == 0 || tracks is [0]);

    internal void Verify()
    {
        if (FileStamp.Read(Source) != Stamp)
            throw new IOException("The recording changed. Reopen the clip before copying.");
    }
}

// One job per editor selection. Only a click may publish the staged file.
// All methods except Render run on the editor dispatcher.
internal sealed class DiscordPreparation(DiscordRequest request, string ffmpeg, EncoderKind encoder,
    string folder, bool temporary = false) : IDisposable
{
    internal bool Started => _work != null;
    internal bool Preparing => _work is { IsCompleted: false };
    internal string ExportDetails { get; private set; } = "Video copied without re-encoding";
    internal long PreparationMs { get; private set; }
    private int _progress;
    internal int Attempts => Volatile.Read(ref _progress) / 100;
    internal void Report(int attempt, int percent) => Volatile.Write(ref _progress, attempt * 100 + percent);

    internal string Status(TimeSpan elapsed)
    {
        var value = Volatile.Read(ref _progress);
        var stage = value switch
        {
            < 100 => "Preparing your Discord clip…",
            < 200 => $"Compressing for Discord… {value % 100}%",
            _ => $"Adjusting to fit the upload limit… {value % 100}% (attempt {value / 100})"
        };
        return $"{stage}  ·  {(int)elapsed.TotalMinutes}:{elapsed.Seconds:00} elapsed";
    }
    internal DiscordRequest Request => request;
    private readonly CancellationTokenSource _stop = new();
    private readonly string _stage = Path.Combine(folder, $".rip-{Guid.NewGuid():N}.part");
    private Task<FileStamp>? _work;
    private string? _published;
    private FileStamp _publishedStamp;
    private bool _disposed;

    internal bool Reusable
    {
        get
        {
            if (_disposed || _work is { IsFaulted: true } or { IsCanceled: true }) return false;
            if (_published == null) return true;
            try { return FileStamp.Read(_published) == _publishedStamp; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
        }
    }

    internal Task<FileStamp> Prepare() => _work ??= Render(_stop.Token);

    private async Task<FileStamp> Render(CancellationToken token)
    {
        request.Verify();
        if (request.Direct) return request.Stamp;
        await Slot.WaitAsync(token);
        try
        {
            token.ThrowIfCancellationRequested();
            ExportingPath = request.Source;
            return await Task.Run(() =>
            {
                var clock = Stopwatch.StartNew();
                string path;
                try
                {
                    path = ClipExport.Fit(ffmpeg, encoder, request.Source, _stage, request.Cap,
                        request.End - request.Start, request.Tracks, request.Start, request.End,
                        request.Codec, request.Piece, request.Duration, token, Report, request.CanDecodeOnGpu,
                        details => ExportDetails = details, request.SideCrop);
                }
                catch (FfmpegException ex) when (Attempts > 0 && !token.IsCancellationRequested)
                {
                    throw new FfmpegException($"{ExportDetails}. {ex.Message}");
                }
                token.ThrowIfCancellationRequested();
                request.Verify();
                PreparationMs = clock.ElapsedMilliseconds;
                return FileStamp.Read(path);
            }, token);
        }
        finally
        {
            ExportingPath = null;
            Slot.Release();
        }
    }

    private static readonly SemaphoreSlim Slot = new(1);
    internal static string? ExportingPath { get; private set; }

    internal async Task<string> Publish()
    {
        var result = await Prepare();
        if (_disposed) throw new OperationCanceledException();
        request.Verify();
        if (result.Bytes <= 0 || result.Bytes > request.Cap) throw new IOException("Check the upload limit.");
        if (request.Direct) return request.Source;
        if (_published != null)
        {
            if (!Reusable) throw new IOException("The exported file changed.");
            if (temporary)
            {
                File.SetLastWriteTimeUtc(_published, DateTime.UtcNow);
                _publishedStamp = FileStamp.Read(_published);
            }
            return _published;
        }
        if (FileStamp.Read(_stage) != result) throw new IOException("The prepared copy changed. Please retry.");
        var dest = DiscordCopies.Destination(folder, request.Source, temporary);
        _published = ClipExport.PublishExport(_stage, dest);
        _publishedStamp = FileStamp.Read(_published);
        return _published;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _stop.Cancel();
        if (_work != null && _published == null && !request.Direct)
            _ = _work.ContinueWith(task =>
            {
                _ = task.Exception;
                try { File.Delete(_stage); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            }, TaskScheduler.Default);
        _stop.Dispose();
    }
}
