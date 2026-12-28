using System.Text.Json;

namespace RipClipShip;

public sealed class AppSettings
{
    // Windows 11 also reports version 10.0, starting at build 22000.
    internal static bool IsWindows10(Version version) =>
        version is { Major: 10, Minor: 0, Build: >= 10240 and < 22000 };

    public bool ReducedPreview { get; set; }
    public bool AutoOpenEditor { get; set; } = true;
    public bool StartMinimized { get; set; }
    public bool UseObs { get; set; } = IsWindows10(Environment.OSVersion.Version);
    public int ReplayGraceSeconds { get; set; } = 30;
    public int BufferSeconds { get; set; } = 300;
    public string Resolution { get; set; } = "1080p";
    public string Quality { get; set; } = "Medium";
    public string Codec { get; set; } = "H.264";
    public int RecordMbps { get; set; } = 12;
    public int FrameRate { get; set; } = 60;
    public int MaxHeight { get; set; } = 1080;
    public int GameVolume { get; set; } = 100;
    public int MonitorIndex { get; set; } = 0;
    public bool SaveDiscordExports { get; set; }
    public int DiscordMegabytes { get; set; } = 20;
    public string Hotkey { get; set; } = "Ctrl+Alt+F9";
    public CleanupRules Cleanup { get; set; } = new();
    public string SaveFolder { get; set; } = "";
    public List<string> WatchedProcesses { get; set; } =
    [
        "PathOfExile.exe",
        "PathOfExile_x64.exe",
        "PathOfExileSteam.exe",
        "PathOfExile_x64Steam.exe",
    ];
    public bool Microphone { get; set; }
    public string MicrophoneDevice { get; set; } = "";
    public int MicrophoneVolume { get; set; } = 100;
    public bool MicrophoneMuted { get; set; }
    public bool RecordDiscord { get; set; }
    public int DiscordVolume { get; set; } = 100;
    public bool DiscordMuted { get; set; }
    public bool AutoClipOnDeath { get; set; } = true;
    public List<string> ClientLogs { get; set; } =
    [
        @"C:\Program Files (x86)\Grinding Gear Games\Path of Exile 2\logs\Client.txt",
    ];
    public List<string> KnownInstalls { get; set; } = [];
    public int DeathPostRollSeconds { get; set; } = 10;
    public UpdateReminder? Reminder { get; set; }
    public string IgnoredUpdate { get; set; } = "";
    public string LastUpdateCheckUtc { get; set; } = "";

    public long DiscordBytes => (long)DiscordMegabytes * 1024 * 1024;

    public int EffectiveMbps
    {
        get
        {
            var mbps = Bitrate.PresetMbps(Quality, Resolution);
            if (Codec == "AV1")
                mbps = Bitrate.Av1Mbps(mbps);
            if (FrameRate >= 120)
                mbps = Math.Min(80, mbps * 13 / 10);
            return mbps;
        }
    }

    public long RecordBitsPerSecond => (long)EffectiveMbps * 1_000_000;

    internal AppSettings ForEncoder(bool av1Available)
    {
        if (Codec != "AV1" || av1Available) return this;
        var runtime = (AppSettings)MemberwiseClone();
        runtime.Codec = "H.264";
        return runtime;
    }

    public bool SameRecordingAs(AppSettings other) =>
        UseObs == other.UseObs &&
        BufferSeconds == other.BufferSeconds && MaxHeight == other.MaxHeight &&
        FrameRate == other.FrameRate && Codec == other.Codec && Quality == other.Quality &&
        GameVolume == other.GameVolume && Microphone == other.Microphone &&
        MicrophoneMuted == other.MicrophoneMuted && MicrophoneDevice == other.MicrophoneDevice &&
        MicrophoneVolume == other.MicrophoneVolume && RecordDiscord == other.RecordDiscord &&
        DiscordMuted == other.DiscordMuted && DiscordVolume == other.DiscordVolume;
}

public static class SettingsStore
{
    public static string DirectoryPath =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "RipClipShip");

    public static string FilePath => Path.Combine(DirectoryPath, "settings.json");

    private static readonly SettingsFiles Files = new(DirectoryPath);
    public static bool Exists() => File.Exists(FilePath);
    public static AppSettings Load() => Files.Load(out _);
    internal static AppSettings Load(out SettingsState state) => Files.Load(out state);
    public static void Save(AppSettings settings) => Files.Save(settings);
    internal static void SaveBackground(AppSettings settings) => Files.Save(settings, preferences: false);
    internal static void BackupForUpdate() => Files.BackupForUpdate();

    public static void Normalize(AppSettings settings)
    {
        if (settings.Cleanup is not { Valid: true }) settings.Cleanup = new();
        settings.BufferSeconds = Math.Clamp(settings.BufferSeconds, 30, 300);
        settings.ReplayGraceSeconds = Math.Clamp(settings.ReplayGraceSeconds, 0, settings.BufferSeconds);
        settings.Resolution = settings.Resolution switch
        {
            "720p" or "1440p" or "2160p" or "Native" => settings.Resolution,
            "2K" => "1440p",
            "4K" => "2160p",
            _ => "1080p",
        };
        settings.Quality = settings.Quality switch
        {
            "Low" or "High" => settings.Quality,
            _ => "Medium",
        };
        settings.Codec = settings.Codec == "AV1" ? "AV1" : "H.264";
        settings.RecordMbps = Math.Clamp(settings.RecordMbps, 2, 80);
        settings.FrameRate = settings.FrameRate switch
        {
            >= 90 => 120,
            >= 45 => 60,
            _ => 30,
        };
        settings.MaxHeight = settings.Resolution switch
        {
            "720p" => 720,
            "1440p" => 1440,
            "2160p" => 2160,
            "Native" => 0,
            _ => 1080,
        };
        settings.GameVolume = Math.Clamp(settings.GameVolume, 0, 200);
        settings.MicrophoneVolume = Math.Clamp(settings.MicrophoneVolume, 0, 200);
        settings.DiscordVolume = Math.Clamp(settings.DiscordVolume, 0, 200);
        settings.MicrophoneDevice = settings.MicrophoneDevice?.Trim() ?? "";
        settings.MonitorIndex = Math.Max(0, settings.MonitorIndex);
        settings.DiscordMegabytes = Math.Clamp(settings.DiscordMegabytes, 1, 1024);
        settings.DeathPostRollSeconds = Math.Clamp(settings.DeathPostRollSeconds, 0, 15);
        if (string.IsNullOrWhiteSpace(settings.Hotkey))
            settings.Hotkey = "Ctrl+Alt+F9";
        if (string.IsNullOrWhiteSpace(settings.SaveFolder))
        {
            settings.SaveFolder = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.MyVideos),
                "Rips");
        }

        settings.WatchedProcesses = CleanList(settings.WatchedProcesses);
        settings.ClientLogs = CleanList(settings.ClientLogs);
        settings.KnownInstalls = CleanList(settings.KnownInstalls);
        settings.IgnoredUpdate = settings.IgnoredUpdate?.Trim() ?? "";
        settings.LastUpdateCheckUtc = settings.LastUpdateCheckUtc?.Trim() ?? "";
    }

    private static List<string> CleanList(List<string>? values)
    {
        if (values == null || values.Count == 0)
            return [];
        return values
            .Where(v => !string.IsNullOrWhiteSpace(v))
            .Select(v => v.Trim())
            .Where(v => v.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
    }
}
