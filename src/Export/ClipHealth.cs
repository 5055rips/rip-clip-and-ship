using System.Text;
using static System.FormattableString;

namespace RipClipShip.Export;

internal sealed record SavedHealth(Version Version, CaptureStats? Capture, int EncodedFrames,
    int SaveWaitMs, int MissingTailMs)
{
    internal static SavedHealth Window(FrameHealth timing, ClipSnapshot clip, double requested, double lag, int waitMs) =>
        new(new Version(StackInfo.Version), timing.Read(clip.LatestSeconds, clip.DurationSeconds, lag),
            clip.VideoFrames, waitMs, (int)(Math.Max(0, requested - clip.LatestSeconds) * 1000));

    internal static SavedHealth Obs() => new(new Version(StackInfo.Version), null, 0, 0, 0);

    public override string ToString() => $"Recorded with v{Version}" + Environment.NewLine +
        (Capture == null ? "OBS Game Capture | live counters unavailable" :
            Capture + Environment.NewLine +
            $"Encoded frames: {EncodedFrames} | save wait: {SaveWaitMs} ms | missing tail: {MissingTailMs} ms");
}

internal sealed record ShareHealth(bool Original, double Start, double End, long Bytes, long Cap,
    long PreparationMs, MediaHealth? Output, int? Attempts = null, string? ExportDetails = null)
{
    public override string ToString() => Original ? "Shared original unchanged" :
        Invariant($"Selection {Start:0.00}-{End:0.00}s | {Bytes / 1048576d:0.00}/{Cap / 1048576d:0.#} MB | preparation {PreparationMs} ms") +
        (Attempts is int count ? $" | compression attempts: {count}" : "") +
        (string.IsNullOrEmpty(ExportDetails) ? "" : Environment.NewLine + ExportDetails) +
        Environment.NewLine + (Output?.ToString() ?? "Export stream details unavailable");
}

internal static class ClipHealth
{
    internal static void Shared(DiscordPreparation job, string ffmpeg, string output, long bytes)
    {
        var request = job.Request;
        var ms = job.PreparationMs;
        var attempts = job.Attempts;
        var details = job.ExportDetails;
        _ = Task.Run(() =>
        {
            try
            {
                var source = LibraryClip.Read(request.Source);
                request.Verify();
                var media = request.Direct ? null : MediaHealth.Probe(ffmpeg, output);
                source.StoreHealth(".share", new ShareHealth(request.Direct, request.Start, request.End,
                    bytes, request.Cap, ms, media, attempts, details));
            }
            catch (Exception ex) { Debug.WriteLine(ex.GetType().Name); }
        });
    }

    internal static string Describe(LibraryClip clip, string ffmpeg, bool scan, CancellationToken token)
    {
        var report = new StringBuilder();
        var saved = clip.ReadHealth<SavedHealth>(".health");
        var export = clip.ReadHealth<ShareHealth>(".share");
        report.AppendLine(saved?.ToString() ?? "Capture counters unavailable for this file.");
        var media = MediaHealth.Probe(ffmpeg, clip.Path);
        report.AppendLine(media?.ToString() ?? "Stream details unavailable");
        if (scan)
        {
            var motion = MotionScan.Analyze(ffmpeg, clip.Path, media?.Start + media?.Duration, token);
            report.AppendLine(motion?.ToString() ?? "Could not analyze motion.");
        }
        if (export != null) report.AppendLine().AppendLine("Last Discord copy of this clip").AppendLine(export.ToString());
        if (LibraryClip.Read(clip.Path).Key != clip.Key)
            return "Clip changed during analysis. Refresh and try again.";
        return report.ToString().TrimEnd();
    }
}
