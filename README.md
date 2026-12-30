<p align="center">
  <img src="docs/poe-hardcore-banner.webp" alt="Rip Clip &amp; Ship">
</p>

<h1 align="center">You ripped? Let's see it.</h1>

<p align="center">
  Rip Clip &amp; Ship saves the moments before and after you die in Path of Exile 1 &amp; 2.<br>
  Trim the replay, choose whose voices to include, and paste the clip into Discord.
</p>

<p align="center">Free and open source for Windows. No account required. No watermarks.</p>

<p align="center">
  <strong><a href="https://github.com/5055rips/rip-clip-and-ship/releases/latest/download/RipClipShip-win-x64.zip">Download for Windows (x64)</a></strong>
  &nbsp; | &nbsp; <a href="#getting-started">Getting started</a>
  &nbsp; | &nbsp; <a href="https://github.com/5055rips/rip-clip-and-ship/releases/latest">Release notes</a>
</p>

## Catch the moment you missed

**Died too fast to see what happened?** While you're recording, **Death Autoclip** watches the Path of Exile game log for a death message. It saves the lead-up and, by default, ten seconds afterward. Open the replay to see which hit landed and what was happening just before it.

**Want to share a boss kill?** Press <kbd>Ctrl</kbd> + <kbd>Alt</kbd> + <kbd>F9</kbd> or your custom hotkey to save a replay. By default, you can save up to the last five minutes of gameplay. The hotkey also works in other games you add to **Games & Autoclips**.

**Closed the game too soon?** Leave Rip Clip & Ship running and press your usual clip hotkey within 30 seconds. Change **Settings > Recording > Keep replay after game closes** to choose a shorter or longer window up to your replay length, or select **Off**. Starting another game replaces the replay. Window Capture retains the buffer in memory. If you're using OBS Game Capture, it will write a temporary replay file to disk when the game closes. Rip Clip & Ship removes the file when the replay expires or another game starts.

<p align="center">
  <a href="docs/settings.png"><img src="docs/settings.png" alt="Recording settings with a five-minute replay buffer and 30 seconds to save after closing the game" width="860"></a>
</p>

**Prefer to edit later?** In **Settings → General**, turn off **Open the clip editor automatically**. Hotkey and death clips still save. Choose **Clips** in the tray menu when you're ready.

**Updates** are checked silently on launch and every six hours. Only a manual check or review can show an update notification or dialog. An orange dot on the tray icon means a release is available. Choose **Review update** to see the version and decide whether to install it. **Later** hides that release for 24 hours.

**Editing on a busy GPU?** In Settings > General, enable **Use a lower-resolution preview** to cap the editor at 960 x 540. This does not change recordings or exports. On compatible NVIDIA systems the editor keeps a video decoder open across seeks. If unavailable, it uses the existing FFmpeg preview.

## From gameplay to Discord

<p align="center">
  <a href="docs/discord-editor.png"><img src="docs/discord-editor.png" alt="An 18-second cut with game and microphone audio selected, Discord audio excluded and a 20 MB upload limit" width="860"></a>
</p>

1. **Trim the replay.** Drag the trim handles to scrub through the video in real time. Step through one frame at a time, check the start and end timestamps, then play the selection.
2. **Pick the audio.** If you enabled separate microphone and Discord tracks before recording, you can keep your own reaction and leave the call out. Everyone else in the call shares one track.
3. **Fit the upload limit.** Click the file size in the editor to change your Discord upload limit. The editor updates its quality estimate as you trim. If the picture looks too soft, try a shorter cut at the same limit. Click **Copy for Discord** to compress the clip if needed, then paste it into chat with <kbd>Ctrl</kbd> + <kbd>V</kbd>.

Your clips stay on your PC until you share them. Editing leaves the original intact. By default, the copy made for sharing is temporary.

## Find the right replay

Open **Clips** from the sidebar or the tray menu. Switching to settings pauses playback and keeps your edit in the same window. Filter by game or clip type, then move your pointer across a thumbnail to preview the replay. Click the thumbnail to edit it.

<p align="center">
  <a href="docs/clip-list.png"><img src="docs/clip-list.png" alt="Clips showing six Path of Exile 2 replays with game and clip type filters, sorting and Select clips" width="860"></a>
</p>

Right-click a clip to rename it, open its file location, or protect it from cleanup. To manage several replays at once, choose **Select clips**. When sorted by date, check a date to select all matching clips from that day. Choose **Protect** to keep them or **Delete** to review what goes to the Recycle Bin.

<details>
<summary><strong>Keep favorites and clear out older recordings</strong></summary>

In **Storage & Sharing**, you can set a space limit, an age limit, or both. Automatic cleanup is off by default. New rules take effect after 24 hours. Use **Review cleanup** to see which recordings qualify.

When you exceed the space limit, the oldest eligible recordings move to the Windows Recycle Bin first. The age rule can also recycle recordings while you're under the space limit. Cleanup skips protected clips and the latest recording. It only manages recordings the app can verify, so older files and Discord exports can appear in the library without counting toward the limit.

Want to keep a copy when you trim or compress a clip? Turn on **Save a copy of edited clips**.

</details>

## Getting started

You'll need **Windows 10 22H2 or Windows 11** and an NVIDIA, AMD, or Intel GPU with hardware video encoding.

1. [Download the Windows ZIP](https://github.com/5055rips/rip-clip-and-ship/releases/latest/download/RipClipShip-win-x64.zip), extract it into its own folder and run `RipClipShip.exe`.
2. Choose your games during setup. To add another later, open **Settings → Games & Autoclips → Add game** and select its `.exe` file.
3. Launch the game. Once capture starts, play for a few seconds and press your save hotkey (default `Ctrl+Alt+F9`). Open **Clips** to check the replay. The default save folder is `Videos\Rips`.

<details>
<summary><strong>Recording tips and troubleshooting</strong></summary>

- **Missing death clips?** Check **Games & Autoclips → Death Autoclip**. Under **Game log**, add the active game's `Client.txt` if it's missing. Only new log entries with a recognized English death message trigger a replay.
- **Missing voices?** Enable the tracks you want under **Audio** before recording. Both microphone and Discord recording are off by default. Open Discord before capture starts.
- **Missing game footage?** Check the game's executable under **Games & Autoclips**. Try borderless windowed mode if fullscreen capture fails. A minimized game may stop rendering new frames.
- **Yellow border?** On Windows 11, open **Recording → Open screenshot border settings**, allow desktop apps to turn off the border and restart Rip Clip & Ship. On Windows 10, go to **Recording → OBS Game Capture** and follow the prompt to install portable OBS Studio. Save your settings afterward.
- **OBS Game Capture didn't start?** The app can fall back to Window Capture, which may show a yellow border. Use **General → Copy diagnostics** to check the active capture method.

</details>

<details>
<summary><strong>Verify the download</strong></summary>

The app isn't code-signed, so Windows SmartScreen may warn you on first launch. Run the following PowerShell command and compare the result with `SHA256SUMS.txt` on the [same release](https://github.com/5055rips/rip-clip-and-ship/releases).

```powershell
Get-FileHash .\RipClipShip-win-x64.zip -Algorithm SHA256
```

</details>

<details>
<summary><strong>Build from source</strong></summary>

Rip Clip & Ship uses C#, WPF and FFmpeg. To build on Windows, install the .NET 8 SDK and run these commands.

```powershell
dotnet test tests/RipClipShip.Tests/RipClipShip.Tests.csproj -c Release
dotnet build src/RipClipShip.csproj -c Release
```

The framework-dependent build lands at `src/bin/Release/net8.0-windows/RipClipShip.exe`.

Set `RIPCLIPSHIP_TEST_FFMPEG` to the pinned `ffmpeg.exe` beside `ffprobe.exe` on a Windows NVENC host to run the optional hardware and preview playback tests. To skip the visible capture test, add `--filter 'FullyQualifiedName!~WindowColorTests'` to `dotnet test`.

These commands reproduce the self-contained build used by the [release workflow](.github/workflows/release.yml).

```powershell
./tools/fetch-ffmpeg.ps1
dotnet publish src/RipClipShip.csproj -c Release -r win-x64 --self-contained true -o publish -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -p:DebugType=none -p:DebugSymbols=false
```

`tools/fetch-ffmpeg.ps1` downloads and verifies FFmpeg. If the `ffmpeg` folder isn't next to `RipClipShip.exe` on first launch, the app fetches it then. Local builds may have different zip hashes than GitHub releases because archive timestamps differ.

</details>

## Release versioning

Rip Clip & Ship follows [Semantic Versioning](https://semver.org/). During initial development we use the following convention for `0.x.y` releases.

- **Patch** releases such as `0.3.1` cover fixes and small improvements that preserve existing behavior.
- **Minor** releases such as `0.4.0` add features or substantial improvements. Reset the patch number to zero and call out any breaking changes or migration steps in the release notes.
- **1.0.0** marks the first stable release. From that point, incompatible public API changes require a major version bump.

Use the same version in the project file, release notes and Git tag (for example, `0.3.0` and `v0.3.0`). Mark release candidates such as `v0.3.0-rc.1` as prereleases on GitHub.

## License and security

- The app uses the [MIT License](LICENSE). See [SECURITY.md](.github/SECURITY.md) and use the repository's [private advisory form](https://github.com/5055rips/rip-clip-and-ship/security/advisories/new) to report security issues.
- FFmpeg is a separate binary licensed under LGPL-2.1-or-later. See [THIRD_PARTY.md](docs/THIRD_PARTY.md).
- OBS Game Capture optionally downloads OBS Studio, licensed under GPL-2.0-or-later. See [THIRD_PARTY.md](docs/THIRD_PARTY.md).
