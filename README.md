<p align="center">
  <img src="docs/banner.webp" alt="Rip Clip &amp; Ship">
</p>

<h1 align="center">You ripped? Let's see it.</h1>

<p align="center">
  Rip Clip &amp; Ship automatically saves your Hardcore deaths in Path of Exile.<br>
  Trim the replay and paste it straight into Discord.
</p>

<p align="center">Free and open source for Windows. No account or watermark.</p>

<p align="center">
  <strong><a href="https://github.com/5055rips/rip-clip-and-ship/releases/latest/download/RipClipShip-win-x64.zip">Download for Windows (x64)</a></strong>
  &nbsp; | &nbsp; <a href="#getting-started">Getting started</a>
  &nbsp; | &nbsp; <a href="https://github.com/5055rips/rip-clip-and-ship/releases/latest">Release notes</a>
</p>

<p align="center">
  <img src="docs/editor-view.png" alt="An eight-second gameplay highlight selected in the editor, with game and microphone audio and a 20 MB Discord limit" width="860">
</p>

## From gameplay to Discord

**Rip:** Press <kbd>Ctrl</kbd> + <kbd>Alt</kbd> + <kbd>F9</kbd> to save up to the last five minutes of gameplay. The editor waits until you switch out of the game.

**Clip:** Drag the ends of the timeline to pick the part you want to keep. Choose which audio tracks to include and play it back.

**Ship:** Set your upload limit and click **Copy for Discord**. Paste the clip into chat with <kbd>Ctrl</kbd> + <kbd>V</kbd>. You still have the original if you want to make another cut.

<p align="center">
  <img src="docs/clip-list.png" alt="Three saved Path of Exile clips with gameplay thumbnails, capture times and durations" width="860">
</p>

### Automatic death clips for Path of Exile

When you die in Path of Exile, Rip Clip & Ship saves a replay so you can go back and see what killed you. By default, the clip ends ten seconds after you die. You can change that in Settings.

## Choose what you share

<a href="docs/settings.png"><img align="right" src="docs/settings.png" alt="Recording settings for resolution, frame rate, quality, codec and replay length" width="36%"></a>

If you recorded a boss fight while chatting with friends, you can **leave the call out of the clip** and keep the game audio. Your mic and Discord each get a separate track if you enable them in Settings. Both are off by default.

The recorder captures **only the game window**, even when you switch to another app. Your clips stay on your PC until you share them. Rip Clip & Ship doesn't inject code into games, read game memory, or add an overlay.

The default is **1080p at 60 fps**. Depending on your GPU, you can record at up to 4K and 120 fps using H.264 or AV1. You can compare estimated memory use and file sizes in Settings.

For Discord, pick a file size preset or enter your own limit. The app compresses larger clips for you. If the full recording already fits and matches your chosen codec, the video keeps its original quality.

<br clear="right">

## Getting started

You'll need **Windows 10 22H2 or Windows 11** and an NVIDIA, AMD, or Intel GPU with hardware video encoding.

1. [Download the Windows ZIP](https://github.com/5055rips/rip-clip-and-ship/releases/latest/download/RipClipShip-win-x64.zip) and extract it into its own empty folder.
2. Run `RipClipShip.exe` and choose the games you want to record. If a game isn't listed, enter its executable name, such as `Game.exe`.
3. Launch your game and press `Ctrl+Alt+F9` to save your first clip. You'll find it in `Videos\Rips` by default.

> [!WARNING]
> **Upgrading from v0.1.20 or earlier?** If the app shares a folder with other files, skip the in-app update. Older updaters can delete unrelated files. Exit the app from the system tray and extract the new ZIP into a separate, empty folder.

<details>
<summary><strong>Recording tips and troubleshooting</strong></summary>

- **Missing game footage?** Check that the game's executable is listed in Settings. Try borderless windowed mode if fullscreen capture doesn't work. If a minimized game stops rendering, the last frame stays on screen until the game resumes.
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
