using System.Security.Cryptography;
using System.Globalization;
using System.Text.RegularExpressions;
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
    // Keep compressed previews only. File identity changes when a clip is replaced.
    private static readonly LinkedList<(string Key, ClipPreview Preview)> Recent = new();
    private const int MaxPreviewBytes = 4 * 1024 * 1024;
    private static int _previewBytes;

    private ClipPreview? InMemory(bool remove = false)
    {
        lock (Recent)
        {
            for (var node = Recent.First; node != null; node = node.Next)
            {
                if (node.Value.Key != Key) continue;
                Recent.Remove(node);
                if (remove) _previewBytes -= node.Value.Preview.Jpeg.Length;
                else Recent.AddFirst(node);
                return node.Value.Preview;
            }
            return null;
        }
    }

    private ClipPreview Remember(ClipPreview preview)
    {
        if (preview.Jpeg.Length > MaxPreviewBytes) return preview;
        lock (Recent)
        {
            if (InMemory() is { } hit) return hit;
            Recent.AddFirst((Key, preview));
            _previewBytes += preview.Jpeg.Length;
            while (Recent.Count > 64 || _previewBytes > MaxPreviewBytes)
            {
                _previewBytes -= Recent.Last!.Value.Preview.Jpeg.Length;
                Recent.RemoveLast();
            }
        }
        return preview;
    }

    private static readonly SemaphoreSlim Slots = new(2);
    // Saving and opening a clip often happen together. Serialize cache misses for the same key.
    private static readonly SemaphoreSlim[] Gates = Enumerable.Range(0, 64).Select(_ => new SemaphoreSlim(1)).ToArray();
    internal static string Root { get; set; } = System.IO.Path.Combine(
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

    internal LibraryClip Rename(string input)
    {
        var name = input.Trim();
        if (name.EndsWith(".mp4", StringComparison.OrdinalIgnoreCase)) name = name[..^4].Trim();
        if (name.Length == 0 || name.EndsWith('.') || name.IndexOfAny(System.IO.Path.GetInvalidFileNameChars()) >= 0 ||
            name.StartsWith(".rip-", StringComparison.OrdinalIgnoreCase) ||
            Regex.IsMatch(name, @"^(CON|PRN|AUX|NUL|COM[1-9]|LPT[1-9])(\.|$)", RegexOptions.IgnoreCase))
            throw new IOException("Choose a valid Windows file name without folders.");
        if (IsDiscordExport && !name.EndsWith("-discord", StringComparison.OrdinalIgnoreCase)) name += "-discord";
        if (!IsDiscordExport && name.EndsWith("-discord", StringComparison.OrdinalIgnoreCase))
            throw new IOException("The -discord ending is reserved for exported clips.");
        var dest = System.IO.Path.Combine(System.IO.Path.GetDirectoryName(Path)!, name + ".mp4");
        var current = Read(Path);
        if (current.Key != Key || !File.Exists(Path)) throw new IOException("This file changed. Reopen Clips and try again.");
        if (dest == Path) return current;
        if (File.Exists(dest) && !dest.Equals(Path, StringComparison.OrdinalIgnoreCase))
            throw new IOException("A clip with that name already exists. Choose another name.");
        File.Move(Path, dest);
        try
        {
            var next = Read(dest);
            if (next.Key == Key) return next;
            foreach (var suffix in new[] { ".health", ".share" })
                if (File.Exists(FileFor(suffix))) next.Store(suffix, File.ReadAllBytes(FileFor(suffix)));
            next = next.SetLabel(current.Label);
            ClearPreview();
            ClearHealth();
            try { File.Delete(FileFor(".json")); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            return next;
        }
        catch
        {
            File.Move(dest, Path);
            throw;
        }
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
            var clip = Read(path);
            try { clip = clip.SetLabel(new(game, death, Recorded: true)); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Debug.WriteLine(ex); }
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
        InMemory(remove: true);
        try { File.Delete(FileFor(".preview")); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    internal async Task<ClipPreview> Preview(string ffmpeg, string? probe, CancellationToken token, double? knownDuration = null)
    {
        token.ThrowIfCancellationRequested();
        if (InMemory() is { } recent) return recent;
        var hit = await Task.Run(Cached, token).ConfigureAwait(false);
        if (hit != null) return hit;
        token.ThrowIfCancellationRequested();
        // Cache hits never queue behind FFmpeg. Cancel queued work when a card scrolls away.
        var gate = Gates[(uint)Key.GetHashCode() % Gates.Length];
        await gate.WaitAsync(token).ConfigureAwait(false);
        try { return InMemory() ?? await Generate(ffmpeg, probe, token, knownDuration).ConfigureAwait(false); }
        finally { gate.Release(); }
    }

    private async Task<ClipPreview> Generate(string ffmpeg, string? probe, CancellationToken token, double? knownDuration)
    {
        await Slots.WaitAsync(token).ConfigureAwait(false);
        try
        {
            return await Task.Run(() =>
            {
                if (InMemory() is { } cached) return cached;
                var (duration, jpeg) = ReadPoster(ffmpeg, probe, knownDuration, token);
                var result = Remember(new ClipPreview(duration, jpeg));
                try { Store(".preview", [.. BitConverter.GetBytes(duration), .. jpeg]); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
                return result;
            }, token).ConfigureAwait(false);
        }
        finally { Slots.Release(); }
    }

    // Never queue hover requests behind the thumbnail grid.
    internal async Task<byte[]?> HoverFrame(string ffmpeg, double duration, int segment, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (duration <= 0 || Slots.CurrentCount < 2 || !Slots.Wait(0)) return null;
        try
        {
            var time = (duration * (segment + 0.5) / 12).ToString("0.00", CultureInfo.InvariantCulture);
            return await Task.Run(() => ReadPoster(ffmpeg, null, duration, token, time).Jpeg, token).ConfigureAwait(false);
        }
        finally { Slots.Release(); }
    }

    private (double Duration, byte[] Jpeg) ReadPoster(string ffmpeg, string? probe, double? duration, CancellationToken token, string? hover = null)
    {
        // Read duration and picture together. Prefer the first keyframe at or after
        // one second to avoid decoding a whole GOP. Short clips fall back to frame zero.
        foreach (var offset in hover != null ? new[] { hover } : duration is <= 1 ? new[] { "0" } : new[] { "1", "0" })
        {
            token.ThrowIfCancellationRequested();
            using var process = FfmpegRun.Start(ffmpeg, [
                "-hide_banner", "-nostdin", "-nostats", "-loglevel", duration > 0 ? "error" : "info",
                .. (hover == null ? Array.Empty<string>() : new[] { "-noaccurate_seek" }),
                "-threads:v", "1", "-skip_frame", offset == "0" ? "default" : "nokey", "-ss", offset, "-i", Path, "-map", "0:v:0", "-an",
                "-frames:v", "1", "-filter_threads", "1", "-vf", @"scale=min(480\,iw):-2:flags=fast_bilinear",
                "-threads:v", "1", "-q:v", "2", "-f", "image2pipe", "-c:v", "mjpeg", "pipe:1"
            ], redirectStdout: true);
            using var registration = hover == null ? default : token.Register(() =>
            {
                try { if (!process.HasExited) process.Kill(); }
                catch (Exception ex) { System.Diagnostics.Debug.WriteLine(ex); }
            });
            var errors = process.StandardError.ReadToEndAsync();
            using var output = new MemoryStream();
            process.StandardOutput.BaseStream.CopyTo(output);
            process.WaitForExit();
            var summary = errors.GetAwaiter().GetResult();
            if (duration is not > 0)
            {
                var value = Regex.Match(summary, @"Duration:\s*(\d+:\d+:[\d.]+)").Groups[1].Value;
                if (TimeSpan.TryParse(value, CultureInfo.InvariantCulture, out var time) && time > TimeSpan.Zero)
                    duration = time.TotalSeconds;
            }
            if (process.ExitCode != 0 || output.Length == 0) continue;
            if (duration is not > 0) duration = AudioTracks.Inspect(ffmpeg, probe, Path).Duration;
            return (duration.Value, output.ToArray());
        }
        throw new IOException("No preview");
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
                return Remember(new(BitConverter.ToDouble(bytes), bytes[8..]));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        return null;
    }
}
