using System.IO;
using RipClipShip.Capture;
using Xunit;

namespace RipClipShip.Tests;

public class ObsCaptureTests
{
    [Theory]
    [InlineData(10, 0, 19045, true)]
    [InlineData(10, 0, 22000, false)]
    [InlineData(6, 2, 9200, false)]
    public void Windows10BuildsAreDetected(int major, int minor, int build, bool expected) =>
        Assert.Equal(expected, AppSettings.IsWindows10(new Version(major, minor, build)));

    [Fact]
    public void WindowStringsEscapeObsSeparators()
    {
        Assert.Equal("Path of Exile:PoEWindowClass:PathOfExile_x64.exe",
            ObsWindow.Encode("Path of Exile", "PoEWindowClass", "PathOfExile_x64.exe"));
        Assert.Equal("A#3AB#22C:Class:Game.exe", ObsWindow.Encode("A:B#C", "Class", "Game.exe"));
    }

    [Fact]
    public void PortableConfigCapturesOnlyTheGame()
    {
        var root = Directory.CreateTempSubdirectory("ripclipship-obs-config-").FullName;
        try
        {
            var settings = new AppSettings { UseObs = true, BufferSeconds = 120, MaxHeight = 1080, FrameRate = 60 };
            var target = new ObsTarget("Path of Exile:PoEWindowClass:PathOfExile_x64.exe", "PathOfExile_x64.exe", 42, 1920, 1080);
            ObsConfig.Write(root, settings, EncoderKind.Nvenc, target, null, null);

            var scene = File.ReadAllText(Path.Combine(root, "config", "obs-studio", "basic", "scenes", "RipClipShip.json"));
            var profile = File.ReadAllText(Path.Combine(root, "config", "obs-studio", "basic", "profiles", "RipClipShip", "basic.ini"));
            Assert.Contains("game_capture", scene);
            Assert.Contains("window_capture", scene);
            Assert.Contains("\"method\":2", scene);
            Assert.Contains("wasapi_process_output_capture", scene);
            Assert.Contains("\"name\":\"Capture\"", scene);
            Assert.Contains("\"name\":\"Game\"", scene);
            Assert.Contains("\"id_counter\":3", scene);
            Assert.Contains("PathOfExile_x64.exe", scene);
            var userIni = File.ReadAllText(Path.Combine(root, "config", "obs-studio", "user.ini"));
            Assert.Contains("SysTrayEnabled=false", userIni);
            var globalIni = File.ReadAllText(Path.Combine(root, "config", "obs-studio", "global.ini"));
            Assert.Contains("AutoRemux=false", globalIni);
            Assert.DoesNotContain("monitor_capture", scene);
            Assert.DoesNotContain("wasapi_output_capture", scene);
            Assert.Contains("RecRB=true", profile);
            Assert.Contains("RecRBTime=120", profile);
            Assert.Contains("obs_nvenc_h264_tex", profile);
            Assert.Contains("RecTracks=1", profile);
            var websocket = File.ReadAllText(Path.Combine(root, "config", "obs-studio", "plugin_config", "obs-websocket", "config.json"));
            Assert.Contains("\"server_enabled\": true", websocket);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void MissingUseObsKeepsExistingJsonReadable()
    {
        var settings = System.Text.Json.JsonSerializer.Deserialize<AppSettings>("{\"BufferSeconds\":90}")!;
        Assert.Equal(90, settings.BufferSeconds);
        Assert.Equal(AppSettings.IsWindows10(Environment.OSVersion.Version), settings.UseObs);
        var other = new AppSettings { UseObs = !settings.UseObs };
        Assert.False(settings.SameRecordingAs(other));
    }
}
