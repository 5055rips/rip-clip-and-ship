using System.Globalization;
using System.Text;
using System.Text.Json;

namespace RipClipShip.Capture;

internal static class ObsConfig
{
    public const string Profile = "RipClipShip";
    // The scene name cannot be "Game". OBS treats that name as the game-audio input.
    public const string Scene = "Capture";

    public static string ConfigRoot(string installRoot) => Path.Combine(installRoot, "config", "obs-studio");
    public static string ReplayFolder(string installRoot) => Path.Combine(installRoot, "replays");

    public static void Write(string installRoot, AppSettings settings, EncoderKind encoder, ObsTarget target,
        string? microphoneId, string? discordWindow)
    {
        var config = ConfigRoot(installRoot);
        var profile = Path.Combine(config, "basic", "profiles", Profile);
        var scenes = Path.Combine(config, "basic", "scenes");
        Directory.CreateDirectory(profile);
        Directory.CreateDirectory(scenes);
        Directory.CreateDirectory(ReplayFolder(installRoot));
        TryDelete(Path.Combine(config, ".sentinel"));

        var canvasW = Even(target.Width);
        var canvasH = Even(target.Height);
        if (!FrameSize.TryFit(canvasW, canvasH, settings.MaxHeight, out var outputW, out var outputH,
                FrameSize.EncoderLimit(settings.Codec)))
            throw new InvalidOperationException("Could not size the OBS capture.");
        var fps = settings.FrameRate >= 120 ? 120 : settings.FrameRate <= 30 ? 30 : 60;
        var tracks = 1;
        if (!string.IsNullOrWhiteSpace(microphoneId))
            tracks |= 2;
        if (!string.IsNullOrWhiteSpace(discordWindow))
            tracks |= 4;
        var encoderId = EncoderId(encoder, settings.Codec == "AV1");
        var bitrate = Math.Max(1000, settings.EffectiveMbps * 1000);
        var replayMb = Math.Max(512, (int)Math.Ceiling(settings.BufferSeconds * (settings.EffectiveMbps + 1) / 8d) + 64);

        File.WriteAllText(Path.Combine(config, "global.ini"), GlobalIni(), Utf8);
        File.WriteAllText(Path.Combine(config, "user.ini"), UserIni(), Utf8);
        File.WriteAllText(Path.Combine(profile, "basic.ini"),
            BasicIni(canvasW, canvasH, outputW, outputH, fps, tracks, encoderId, settings.BufferSeconds, replayMb, ReplayFolder(installRoot)), Utf8);
        File.WriteAllText(Path.Combine(profile, "recordEncoder.json"), EncoderJson(encoder, settings.Codec == "AV1", bitrate), Utf8);
        File.WriteAllText(Path.Combine(profile, "streamEncoder.json"), EncoderJson(encoder, settings.Codec == "AV1", bitrate), Utf8);
        File.WriteAllText(Path.Combine(scenes, Profile + ".json"),
            SceneJson(target, canvasW, canvasH, settings, microphoneId, discordWindow), Utf8);
        // obs-websocket leaves the server off until this file enables it.
        // Port and password are overridden on the command line for this launch.
        var websocket = Path.Combine(config, "plugin_config", "obs-websocket");
        Directory.CreateDirectory(websocket);
        File.WriteAllText(Path.Combine(websocket, "config.json"),
            """
            {
              "alerts_enabled": false,
              "auth_required": true,
              "first_load": false,
              "server_enabled": true,
              "server_password": "unused",
              "server_port": 4455
            }
            """, Utf8);
    }

    internal static string EncoderId(EncoderKind encoder, bool av1) => encoder switch
    {
        EncoderKind.Amf => av1 ? "av1_texture_amf" : "h264_texture_amf",
        EncoderKind.Qsv => av1 ? "obs_qsv11_av1" : "obs_qsv11_v2",
        _ => av1 ? "obs_nvenc_av1_tex" : "obs_nvenc_h264_tex",
    };

    private static string GlobalIni() =>
        """
        [General]
        FirstRun=false
        EnableAutoUpdates=false
        LastVersion=553648131
        MaxLogs=3

        [Basic]
        Profile=RipClipShip
        ProfileDir=RipClipShip
        SceneCollection=RipClipShip
        SceneCollectionFile=RipClipShip

        [BasicWindow]
        PreviewEnabled=false
        SysTrayEnabled=false
        SysTrayWhenStarted=false
        SysTrayMinimizeToTray=false
        WarnBeforeStartingStream=false

        [Video]
        AutoRemux=false
        WarnBeforeStoppingStream=false
        WarnBeforeStoppingRecord=false
        """;

    private static string UserIni() =>
        """
        [General]
        FirstRun=false

        [Basic]
        Profile=RipClipShip
        ProfileDir=RipClipShip
        SceneCollection=RipClipShip
        SceneCollectionFile=RipClipShip

        [BasicWindow]
        PreviewEnabled=false
        SysTrayEnabled=false
        SysTrayWhenStarted=false
        SysTrayMinimizeToTray=false
        """;

    private static string BasicIni(int canvasW, int canvasH, int outputW, int outputH, int fps, int tracks,
        string encoderId, int bufferSeconds, int replayMb, string replayFolder)
    {
        var path = replayFolder.Replace('\\', '/');
        return $"""
            [General]
            Name={Profile}

            [Output]
            Mode=Advanced
            FilenameFormatting=%CCYY-%MM-%DD %hh-%mm-%ss
            DelayEnable=false
            Reconnect=false

            [AdvOut]
            ApplyServiceSettings=true
            UseRescale=false
            TrackIndex=1
            RecType=Standard
            RecFilePath={path}
            RecFormat2=hybrid_mp4
            RecTracks={tracks}
            RecEncoder={encoderId}
            RecAudioEncoder=ffmpeg_aac
            RecSplitFile=false
            RecRB=true
            RecRBTime={bufferSeconds}
            RecRBSize={replayMb}
            RecRBPrefix=Replay
            FFOutputToFile=true

            [Audio]
            SampleRate=48000
            ChannelSetup=Stereo
            MeterDecayRate=23.53
            PeakMeterType=0

            [Video]
            BaseCX={canvasW}
            BaseCY={canvasH}
            OutputCX={outputW}
            OutputCY={outputH}
            FPSType=0
            FPSCommon={fps}
            FPSInt={fps}
            FPSNum={fps}
            FPSDen=1
            ScaleType=bicubic
            ColorFormat=NV12
            ColorSpace=709
            ColorRange=Partial

            [Panels]
            CookieId=RipClipShip

            [SimpleOutput]
            FilePath={path}
            RecFormat2=hybrid_mp4
            VBitrate={Math.Max(1000, bufferSeconds)}
            ABitrate=160
            """;
    }

    private static string EncoderJson(EncoderKind encoder, bool av1, int bitrate)
    {
        if (encoder == EncoderKind.Qsv)
            return JsonSerializer.Serialize(new { rate_control = "CBR", bitrate, target_usage = "TU4", profile = av1 ? "main" : "high" });
        if (encoder == EncoderKind.Amf)
            return JsonSerializer.Serialize(new { rate_control = "CBR", bitrate, preset = "quality", profile = av1 ? "main" : "high" });
        return JsonSerializer.Serialize(new { rate_control = "CBR", bitrate, preset = "p5", profile = av1 ? "main" : "high", lookahead = false, psycho_aq = true });
    }

    private static string SceneJson(ObsTarget target, int canvasW, int canvasH, AppSettings settings,
        string? microphoneId, string? discordWindow)
    {
        var gameId = Guid.NewGuid().ToString();
        var windowId = Guid.NewGuid().ToString();
        var sceneId = Guid.NewGuid().ToString();
        var audioId = Guid.NewGuid().ToString();
        var micSourceId = Guid.NewGuid().ToString();
        var discordSourceId = Guid.NewGuid().ToString();
        var audioItems = new List<(string Name, string Id)> { ("Game", audioId) };
        if (!string.IsNullOrWhiteSpace(microphoneId))
            audioItems.Add(("Microphone", micSourceId));
        if (!string.IsNullOrWhiteSpace(discordWindow))
            audioItems.Add(("Discord", discordSourceId));
        var sources = new List<object>
        {
            // Audio sources only stay active while they are in the scene.
            SceneSource(sceneId, canvasW, canvasH, gameId, windowId, audioItems),
            Input("Game Capture", gameId, "game_capture", new Dictionary<string, object?>
            {
                ["capture_mode"] = "window",
                ["window"] = target.Window,
                ["priority"] = 2,
                ["capture_cursor"] = true,
                ["anti_cheat_hook"] = true,
                ["capture_audio"] = false,
                ["allow_transparency"] = false,
            }, 0, 1),
            // Used only when Game Capture attaches and never sends a picture.
            Input("Window Capture", windowId, "window_capture", new Dictionary<string, object?>
            {
                ["window"] = target.Window,
                ["method"] = 2,
                ["priority"] = 2,
                ["cursor"] = true,
                ["client_area"] = true,
            }, 0, 1),
            Input("Game", audioId, "wasapi_process_output_capture", new Dictionary<string, object?>
            {
                ["window"] = target.Window,
                ["priority"] = 2,
            }, 1, settings.GameVolume / 100d),
        };
        var next = 3;
        if (!string.IsNullOrWhiteSpace(microphoneId))
        {
            sources.Add(Input("Microphone", micSourceId, "wasapi_input_capture", new Dictionary<string, object?>
            {
                ["device_id"] = microphoneId,
            }, 2, settings.MicrophoneVolume / 100d));
            next++;
        }
        if (!string.IsNullOrWhiteSpace(discordWindow))
        {
            sources.Add(Input("Discord", discordSourceId, "wasapi_process_output_capture", new Dictionary<string, object?>
            {
                ["window"] = discordWindow,
                ["priority"] = 2,
            }, 4, settings.DiscordVolume / 100d));
        }

        var root = new Dictionary<string, object?>
        {
            ["name"] = Profile,
            ["current_scene"] = Scene,
            ["current_program_scene"] = Scene,
            ["scene_order"] = new[] { new { name = Scene } },
            ["sources"] = sources,
            ["groups"] = Array.Empty<object>(),
            ["quick_transitions"] = Array.Empty<object>(),
            ["transitions"] = Array.Empty<object>(),
            ["saved_projectors"] = Array.Empty<object>(),
            ["preview_locked"] = true,
            ["scaling_enabled"] = false,
            ["modules"] = new Dictionary<string, object?>(),
        };
        _ = next;
        return JsonSerializer.Serialize(root);
    }

    private static Dictionary<string, object?> SceneSource(string uuid, int width, int height, string gameId, string windowId,
        IReadOnlyList<(string Name, string Id)> audio)
    {
        var items = new List<object>
        {
            SceneItem("Window Capture", windowId, width, height, 1, visible: false),
            SceneItem("Game Capture", gameId, width, height, 2, visible: true),
        };
        var id = 3;
        foreach (var source in audio)
            items.Add(SceneItem(source.Name, source.Id, width, height, id++, visible: true));

        return new()
        {
        ["prev_ver"] = 536870914,
        ["name"] = Scene,
        ["uuid"] = uuid,
        ["id"] = "scene",
        ["versioned_id"] = "scene",
        ["settings"] = new Dictionary<string, object?>
        {
            ["id_counter"] = id - 1,
            ["custom_size"] = false,
            ["items"] = items,
        },
        ["mixers"] = 0,
        ["sync"] = 0,
        ["flags"] = 0,
        ["volume"] = 1.0,
        ["balance"] = 0.5,
        ["enabled"] = true,
        ["muted"] = false,
        ["push-to-mute"] = false,
        ["push-to-mute-delay"] = 0,
        ["push-to-talk"] = false,
        ["push-to-talk-delay"] = 0,
        ["hotkeys"] = new Dictionary<string, object?>(),
        ["deinterlace_mode"] = 0,
        ["deinterlace_field_order"] = 0,
        ["monitoring_type"] = 0,
        ["private_settings"] = new Dictionary<string, object?>(),
        };
    }

    private static Dictionary<string, object?> SceneItem(string name, string sourceId, int width, int height, int id, bool visible) => new()
    {
        ["name"] = name,
        ["source_uuid"] = sourceId,
        ["visible"] = visible,
        ["locked"] = true,
        ["rot"] = 0.0,
        ["pos"] = new { x = 0.0, y = 0.0 },
        ["scale"] = new { x = 1.0, y = 1.0 },
        ["align"] = 5,
        ["bounds_type"] = 2,
        ["bounds_align"] = 0,
        ["bounds"] = new { x = (double)width, y = (double)height },
        ["crop_left"] = 0,
        ["crop_top"] = 0,
        ["crop_right"] = 0,
        ["crop_bottom"] = 0,
        ["id"] = id,
        ["group_item_backup"] = false,
        ["scale_filter"] = "disable",
        ["blend_method"] = "default",
        ["blend_type"] = "normal",
        ["show_transition"] = new { duration = 0 },
        ["hide_transition"] = new { duration = 0 },
        ["private_settings"] = new Dictionary<string, object?>(),
    };

    private static Dictionary<string, object?> Input(string name, string uuid, string id, Dictionary<string, object?> settings, int mixers, double volume) => new()
    {
        ["prev_ver"] = 536870914,
        ["name"] = name,
        ["uuid"] = uuid,
        ["id"] = id,
        ["versioned_id"] = id,
        ["settings"] = settings,
        ["mixers"] = mixers,
        ["sync"] = 0,
        ["flags"] = 0,
        ["volume"] = Math.Clamp(volume, 0, 2),
        ["balance"] = 0.5,
        ["enabled"] = true,
        ["muted"] = volume <= 0,
        ["push-to-mute"] = false,
        ["push-to-mute-delay"] = 0,
        ["push-to-talk"] = false,
        ["push-to-talk-delay"] = 0,
        ["hotkeys"] = new Dictionary<string, object?>(),
        ["deinterlace_mode"] = 0,
        ["deinterlace_field_order"] = 0,
        ["monitoring_type"] = 0,
        ["private_settings"] = new Dictionary<string, object?>(),
    };

    private static int Even(int value) => Math.Max(2, value & ~1);

    private static readonly Encoding Utf8 = new UTF8Encoding(false);

    private static void TryDelete(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}
