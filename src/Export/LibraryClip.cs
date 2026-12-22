using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace RipClipShip.Export;

internal sealed record ClipLabel(string Game, bool Death, bool Protected = false, bool Recorded = false);
internal sealed record ClipPreview(double Duration, byte[] Jpeg);

internal sealed record LibraryClip(string Path, long Bytes, DateTime Modified, string Key, ClipLabel Label)
{
    internal bool IsDiscordExport => Path.EndsWith("-discord.mp4", StringComparison.OrdinalIgnoreCase);
    internal bool Managed => Label.Recorded && !IsDiscordExport;
    internal const string Unknown = "Uncategorized";
    private static readonly SemaphoreSlim Slots = new(2);
    // Saving and opening a clip often happen together. Serialize cache misses for the same key.
    private static readonly SemaphoreSlim[] Gates = Enumerable.Range(0, 64).Select(_ => new SemaphoreSlim(1)).ToArray();
    private static readonly string Root = System.IO.Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "RipClipShip", "library-v1");

    internal static string GameName(string title, string folder, string process)
    {
        foreach (var game in InstalledGames.Titles.Reverse())
            if (title.Equals(game, StringComparison.OrdinalIgnoreCase) ||
                folder.Split('\\', '/').Contains(game, StringComparer.OrdinalIgnoreCase)) return game;
        return process.StartsWith("PathOfExile", StringComparison.OrdinalIgnoreCase) ||
            string.IsNullOrWhiteSpace(process) ? Unknown : process;
    }

    internal static string GameFor(uint pid)
    {
        try
        {
            using var game = Process.GetProcessById((int)pid);
            string folder = "";
            try { folder = game.MainModule?.FileName ?? ""; }
            catch (System.ComponentModel.Win32Exception) { }
            return GameName(game.MainWindowTitle, folder, game.ProcessName);
        }
        catch { return Unknown; }
    }

    internal static LibraryClip Read(string path)
    {
        var info = new FileInfo(path);
        var bytes = info.Exists ? info.Length : 0;
        var modified = info.LastWriteTimeUtc;
        var key = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(
            $"{info.FullName.ToUpperInvariant()}|{bytes}|{modified.Ticks}")));
        var label = new ClipLabel(Unknown, false);
        var file = System.IO.Path.Combine(Root, key + ".json");
        try
        {
            if (File.Exists(file) && JsonSerializer.Deserialize<ClipLabel>(File.ReadAllBytes(file)) is { Game.Length: > 0 } saved)
                label = saved;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { }
        return new(path, bytes, modified, key, label);
    }

    internal LibraryClip SetLabel(ClipLabel label)
    {
        Store(".json", JsonSerializer.SerializeToUtf8Bytes(label));
        return this with { Label = label };
    }

    internal static void Saved(string path, string game, bool death, string ffmpeg, double? duration = null, SavedHealth? health = null)
    {
        try
        {
            var clip = Read(path).SetLabel(new(game, death, Recorded: true));
            if (health != null) clip.StoreHealth(".health", health);
            _ = Warm(clip, ffmpeg, duration);
        }
        catch (Exception ex) { Debug.WriteLine(ex); }
    }

    private static async Task Warm(LibraryClip clip, string ffmpeg, double? duration)
    {
        try { await clip.Preview(ffmpeg, FfmpegLocator.ProbeBeside(ffmpeg), CancellationToken.None, duration); }
        catch (Exception ex) { Debug.WriteLine(ex); }
    }

    private string FileFor(string suffix) => System.IO.Path.Combine(Root, Key + suffix);

    private void Store(string suffix, byte[] data)
    {
        Directory.CreateDirectory(Root);
        var tmp = FileFor(Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            File.WriteAllBytes(tmp, data);
            File.Move(tmp, FileFor(suffix), true);
        }
        finally { File.Delete(tmp); }
    }

    internal void StoreHealth<T>(string suffix, T stats)
    {
        try { Store(suffix, JsonSerializer.SerializeToUtf8Bytes(stats)); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { }
    }

    internal T? ReadHealth<T>(string suffix) where T : class
    {
        try
        {
            var file = new FileInfo(FileFor(suffix));
            return file.Exists && file.Length <= 8192 ? JsonSerializer.Deserialize<T>(File.ReadAllBytes(file.FullName)) : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { return null; }
    }

    internal void ClearHealth()
    {
        foreach (var suffix in new[] { ".health", ".share" })
        {
            try { File.Delete(FileFor(suffix)); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }

    internal void ClearPreview()
    {
        try { File.Delete(FileFor(".preview")); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    internal async Task<ClipPreview> Preview(string ffmpeg, string? probe, CancellationToken token, double? knownDuration = null)
    {
        var hit = await Task.Run(() => Cached(), token).ConfigureAwait(false);
        if (hit != null) return hit;
        token.ThrowIfCancellationRequested();
        // Cache hits never queue behind FFmpeg. Cancel queued work when a card scrolls away.
        var gate = Gates[(uint)Key.GetHashCode() % Gates.Length];
        await gate.WaitAsync(token).ConfigureAwait(false);
        try { return await Generate(ffmpeg, probe, token, knownDuration).ConfigureAwait(false); }
        finally { gate.Release(); }
    }

    private async Task<ClipPreview> Generate(string ffmpeg, string? probe, CancellationToken token, double? knownDuration)
    {
        await Slots.WaitAsync(token).ConfigureAwait(false);
        try
        {
            return await Task.Run(() =>
            {
                if (Cached() is { } cached) return cached;
                var duration = knownDuration ?? AudioTracks.Inspect(ffmpeg, probe, Path).Duration;
                var jpeg = ClipExport.Frame(ffmpeg, Path, 480) ?? throw new IOException("No preview");
                try { Store(".preview", [.. BitConverter.GetBytes(duration), .. jpeg]); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
                return new ClipPreview(duration, jpeg);
            }, token).ConfigureAwait(false);
        }
        finally { Slots.Release(); }
    }

    private ClipPreview? Cached()
    {
        try
        {
            var file = FileFor(".preview");
            if (!File.Exists(file)) return null;
            var bytes = File.ReadAllBytes(file);
            if (bytes.Length > 12 && bytes[8] == 255 && bytes[9] == 216 &&
                bytes[^2] == 255 && bytes[^1] == 217 &&
                BitConverter.ToDouble(bytes) is > 0 and < 864000)
                return new(BitConverter.ToDouble(bytes), bytes[8..]);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        return null;
    }
}
