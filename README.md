<p align="center">
  <img src="docs/poe-hardcore-banner.webp" alt="Rip Clip &amp; Ship">
</p>

<h1 align="center">You ripped? Let's see it.</h1>

<p align="center">
  Rip Clip &amp; Ship automatically saves your deaths in Path of Exile 1 &amp; 2.<br>
  Trim the replay and paste it straight into Discord.
</p>

<p align="center">Free and open source for Windows. No account required and no watermarks on your clips.</p>

<p align="center">
  <strong><a href="https://github.com/5055rips/rip-clip-and-ship/releases/latest/download/RipClipShip-win-x64.zip">Download for Windows (x64)</a></strong>
  &nbsp; | &nbsp; <a href="#getting-started">Getting started</a>
  &nbsp; | &nbsp; <a href="https://github.com/5055rips/rip-clip-and-ship/releases/latest">Release notes</a>
</p>

<p align="center">
  <img src="docs/discord-editor.png" alt="A 24-second Path of Exile clip with Discord audio muted. The editor estimates high quality at 1920 × 804 and up to 60 fps with a 20 MB upload limit." width="860">
</p>

## From gameplay to Discord

**Rip:** Press <kbd>Ctrl</kbd> + <kbd>Alt</kbd> + <kbd>F9</kbd> to save up to the last five minutes of gameplay. The editor opens automatically when you Alt+Tab to another window, minimize the game, or exit.

**Clip:** Drag the ends of the timeline to pick the part you want to keep. Choose which audio tracks to include and play it back.

**Ship:** Set your upload limit and click **Copy for Discord**. Paste the clip into chat with <kbd>Ctrl</kbd> + <kbd>V</kbd>. You still have the original if you want to make another cut.

### Automatic death clips for Path of Exile

When you die in Path of Exile, Rip Clip & Ship saves a replay so you can go back and see what killed you. By default, the clip ends ten seconds after you die. You can change that in Settings. This works for both Path of Exile 1 and 2.

### Manage your clips

In **Choose a clip**, filter by game or sort by date or file size. **Death Autoclip** marks replays saved automatically when you died. Right-click an older clip and choose **Assign game** to organize it.

Click **Select clips** to see the combined size of your selection. **Select all** applies to the current game tab. Choose **Delete selected** and confirm to move the clips to the Windows Recycle Bin.

<p align="center">
  <a href="docs/clip-management.png"><img src="docs/clip-management.png" alt="Three of six clips selected across Path of Exile and Path of Exile 2, totaling 326 MB. Two have the Death Autoclip badge." width="860"></a>
</p>

## Choose what you share

<a href="docs/settings.png"><img align="right" src="docs/settings.png" alt="Recording settings for resolution, frame rate, quality, codec and replay length" width="36%"></a>

If you recorded a boss fight while chatting with friends, you can leave the call out of the clip and keep the game audio. Your mic and Discord each get a separate track if you enable them in Settings. Both are off by default.

The recorder captures **only the game window**, even when you switch to another app. Your clips stay on your PC until you share them. Window Capture does not inject code into games, read game memory, or add an overlay. Optional Game Capture uses a private copy of OBS Studio, which hooks the game to record it.

The default is **1080p at 60 fps**. Depending on your GPU, you can record at up to 4K and 120 fps using H.264 or AV1. You can compare estimated memory use and file sizes in Settings.

For Discord, pick a file size preset or enter your own limit. The app compresses larger clips for you. If the full recording already fits and matches your chosen codec, the video keeps its original quality.

<br clear="right">

## Getting started

You'll need **Windows 10 22H2 or Windows 11** and an NVIDIA, AMD, or Intel GPU with hardware video encoding.

1. [Download the Windows ZIP](https://github.com/5055rips/rip-clip-and-ship/releases/latest/download/RipClipShip-win-x64.zip) and extract it into its own empty folder.
2. Run `RipClipShip.exe` and choose the games you want to record. If a game isn't listed, enter its executable name, such as `Game.exe`.
3. Launch your game and press `Ctrl+Alt+F9` to save your first clip. You'll find it in `Videos\Rips` by default.

<details>
<summary><strong>Recording tips and troubleshooting</strong></summary>

- **Missing game footage?** Check that the game's executable is listed in Settings. Try borderless windowed mode if fullscreen capture doesn't work. If a minimized game stops rendering, the last frame stays on screen until the game resumes.
- **Yellow border around the game?** On Windows 11, go to **Settings > Advanced > Open screenshot border settings** in Rip Clip & Ship. Allow desktop apps to turn off the screenshot border, then restart Rip Clip & Ship. On Windows 10, choose **Game Capture**, install portable OBS from Settings, and save. Window Capture stays active until that install finishes. Another app recording the same window can still require the border.
- **Black Game Capture clip?** Check the active capture method in Settings. If OBS cannot start Game Capture within 12 seconds, the recorder tries Window Capture instead. Use **Copy diagnostics** to share the capture status without sending full logs.
- **Missing Discord audio?** Open Discord before recording starts. Everyone in the call shares one track, separate from your microphone.
- **Missing death clips?** Open Advanced in Settings and check the path to Path of Exile's `Client.txt`. Only new log entries trigger clips.
- **Want a different hotkey or save folder?** Change either in Settings. The app stores your preferences in `%AppData%\RipClipShip`.

</details>

<details>
<summary><strong>Verify the download</strong></summary>

The app isn't code-signed, so Windows SmartScreen may warn you on first launch. Compare the hash from this PowerShell command with `SHA256SUMS.txt` on the [same release](https://github.com/5055rips/rip-clip-and-ship/releases):

```powershell
Get-FileHash .\RipClipShip-win-x64.zip -Algorithm SHA256
```

</details>

<details>
<summary><strong>Build from source</strong></summary>

Rip Clip & Ship uses C#, WPF and FFmpeg. To build on Windows, install the .NET 8 SDK and run:

```powershell
dotnet test tests/RipClipShip.Tests/RipClipShip.Tests.csproj -c Release
dotnet build src/RipClipShip.csproj -c Release
```

The framework-dependent build lands at `src/bin/Release/net8.0-windows/RipClipShip.exe`.

Set `RIPCLIPSHIP_TEST_FFMPEG` to the pinned `ffmpeg.exe` beside `ffprobe.exe` on a Windows NVENC host to run the optional hardware and preview playback tests. To skip the visible capture test, add `--filter 'FullyQualifiedName!~WindowColorTests'` to `dotnet test`.

To match the self-contained archive produced by [`.github/workflows/release.yml`](.github/workflows/release.yml):

```powershell
./tools/fetch-ffmpeg.ps1
dotnet publish src/RipClipShip.csproj -c Release -r win-x64 --self-contained true -o publish -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -p:DebugType=none -p:DebugSymbols=false
```

`tools/fetch-ffmpeg.ps1` downloads and verifies FFmpeg. If the `ffmpeg` folder isn't next to `RipClipShip.exe` on first launch, the app fetches it then. Local builds may have different zip hashes than GitHub releases because archive timestamps differ.

</details>

## License and security

- App: [MIT License](LICENSE). See [SECURITY.md](SECURITY.md) and use the repository's [private advisory form](https://github.com/5055rips/rip-clip-and-ship/security/advisories/new) to report security issues.
- FFmpeg: Separate binary under LGPL-2.1-or-later; downloaded and verified on first launch if not bundled. See [THIRD_PARTY.md](THIRD_PARTY.md).
- OBS Studio: Optional Game Capture download under GPL-2.0-or-later. See [THIRD_PARTY.md](THIRD_PARTY.md).
