using System.Text;
using System.Text.Json;

namespace RipClipShip;

internal enum SettingsState { New, Loaded, Restored, Invalid }

internal sealed class SettingsFiles(string directory)
{
    private readonly object _gate = new();
    private readonly string _main = Path.Combine(directory, "settings.json");
    private readonly string _backup = Path.Combine(directory, "settings.backup.json");
    private static readonly JsonSerializerOptions Options = new() { WriteIndented = true };

    // Missing files and damaged JSON are recoverable. Access and I/O failures
    // must reach the caller so a transient read error cannot trigger a reset.
    private static AppSettings? Read(string path, out string? json)
    {
        json = null;
        try { json = File.ReadAllText(path); }
        catch (FileNotFoundException) { return null; }
        catch (DirectoryNotFoundException) { return null; }
        try
        {
            using var document = JsonDocument.Parse(json);
            if (document.RootElement.ValueKind != JsonValueKind.Object ||
                !document.RootElement.EnumerateObject().Any(p => p.Value.ValueKind != JsonValueKind.Null &&
                    typeof(AppSettings).GetProperty(p.Name)?.CanWrite == true)) return null;
            var settings = document.RootElement.Deserialize<AppSettings>();
            if (settings != null) SettingsStore.Normalize(settings);
            return settings;
        }
        catch (JsonException) { return null; }
    }

    internal AppSettings Load(out SettingsState state)
    {
        lock (_gate)
        {
            var current = Read(_main, out var json);
            if (current != null)
            {
                // Also protect settings left by an older installer on first launch.
                if (Read(_backup, out _) == null) Write(_backup, json!);
                state = SettingsState.Loaded;
                return current;
            }
            var fallback = Read(_backup, out var saved);
            if (fallback != null)
            {
                Write(_main, saved!);
                state = SettingsState.Restored;
                return fallback;
            }
            state = json == null && saved == null ? SettingsState.New : SettingsState.Invalid;
            var fresh = new AppSettings();
            SettingsStore.Normalize(fresh);
            return fresh;
        }
    }

    internal void BackupForUpdate()
    {
        lock (_gate)
        {
            if (Read(_main, out var json) == null)
                throw new IOException("Cannot back up settings. Restart the app to recover your settings before updating.");
            if (Read(_backup, out var old) == null || old != json) Write(_backup, json!);
        }
    }

    internal void Save(AppSettings settings, bool preferences = true)
    {
        lock (_gate)
        {
            SettingsStore.Normalize(settings);
            var json = JsonSerializer.Serialize(settings, Options);
            if (!preferences && Read(_main, out _) == null)
                throw new IOException("Settings changed or are unreadable. Restart the app to recover them.");
            Write(_main, json);
            // Automatic update checks only change status. They must not rotate
            // the backup or replace the pre-upgrade copy on first launch.
            if (preferences)
            {
                try { Write(_backup, json); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                { Debug.WriteLine(ex); }
            }
        }
    }

    private void Write(string path, string json)
    {
        Directory.CreateDirectory(directory);
        var tmp = Path.Combine(directory, "settings.tmp");
        var stream = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None);
        try
        {
            using (stream)
            {
                stream.Write(Encoding.UTF8.GetBytes(json));
                stream.Flush(flushToDisk: true);
            }
            File.Move(tmp, path, overwrite: true);
        }
        finally { File.Delete(tmp); }
    }
}
