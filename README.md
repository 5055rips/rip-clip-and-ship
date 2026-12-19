<p align="center">
  <img src="docs/banner.webp" alt="Rip Clip &amp; Ship">
</p>

<h1 align="center">Rip Clip &amp; Ship</h1>

<p align="center">Save the last few minutes of gameplay, trim the highlight, and paste it straight into Discord. No watermarks, no accounts, and no extra bloat.</p>

## Why use it

Rip Clip &amp; Ship keeps a rolling buffer while you play. Hit a hotkey to save a clip, trim down to the good part, and copy the file to your clipboard so you can paste it into Discord.

- **No watermarks or accounts**
- **Automatic death clips for Path of Exile**, from new deaths in the game log after launch
- **Discord exports** that reuse compatible video for full clips under your limit and compress larger clips to fit
- **Separate audio tracks** for game audio, your microphone, and Discord
- **Capture that stays outside the game**, with no injection, drivers, overlays, or memory reading

## Recording and settings

<table>
<tr>
<td valign="top">

Recording captures only the game window, even in fullscreen. It stays attached when you switch away or minimize the game. If the game stops drawing, the last picture holds until new frames arrive. If Windows can't capture a game, try borderless windowed mode. The recorder won't switch to your desktop.

Press `Ctrl+Alt+F9` to save a clip. The editor opens when you leave the game. You can change the hotkey in Settings.

Video settings are easy to set to your preference, with an estimate of file size and RAM usage shown below. Clip length is how long a saved clip can be, and 5 minutes is the usual choice.

You can also choose the save folder, the Discord size limit, and the volume. Microphone and Discord audio are off until you turn them on. Discord is recorded as everyone in the call together.

</td>
<td valign="top" width="340">

<img src="docs/settings.png" alt="Settings, with the picture choices" width="320">

</td>
</tr>
</table>

## Preview and trimming

<p align="center">
  <img src="docs/clip-list.png" alt="Clips saved in this session" width="860">
</p>

Saved clips show up in this list, with a thumbnail, the time, and the length. Open a clip to trim it, or delete it.

<p align="center">
  <img src="docs/editor-view.png" alt="The editor, with a piece of the clip selected" width="860">
</p>

Open a clip to play it back, then drag the ends of the timeline to keep the part you want. The start, length, and end of the selection are shown under the timeline.

Use the audio checkboxes to hear the mix you'll share on Discord. Clear them all for a silent copy. Your original keeps its separate tracks. The editor creates previews on demand and caches up to six finished previews (2 GB total).

## Discord

Choose a size that your Discord account and channel accept. Use a preset or enter a custom limit.

A full clip that fits and matches the selected codec keeps its original video. Precise trims and codec changes require re-encoding. Tight limits may reduce resolution or frame rate. If the copy still won't fit, shorten the selection or raise the limit.

Copy for Discord puts the file on your clipboard. Go to the channel you want to share the video in and paste it in (Ctrl+V).

## Path of Exile death clips

When you play Path of Exile, the app watches the game log and saves a clip when you die. It reads lines written after the app starts. A death looks like one of these:

```
[INFO Client 101948] : Name has been slain.
[INFO Client 101948] : Name has committed suicide.
```

All other lines are ignored.

## Updates

<table>
<tr>
<td valign="top" width="360">

<img src="docs/update.png" alt="An update ready to install" width="340">

</td>
<td valign="top">

- Checks for updates roughly every six hours.
- Shows the release notes first, and downloads or installs only after you choose Download and install. Later skips that version.

</td>
</tr>
</table>

## What it does not do

- Does not inject into games, install drivers, or draw in-game overlays.
- Does not read game memory.
- Does not upload your clips or settings.
- Does not split Discord audio by individual speaker.

## Defaults

- Video: 1080p, 60 fps, Medium quality (about 435 MB of encoded media for five minutes, plus container, capture and playback buffers)
- Hotkey: Ctrl+Alt+F9
- Discord limit: 20 MB
- Optional tracks: Mic and Discord audio off until enabled
- Auto-clip: Path of Exile death detection enabled

## Requirements

- Windows 10 22H2 or Windows 11
- GPU with hardware encoding support (NVIDIA, AMD, or Intel)
- .NET 8 SDK (only if building from source)

## Install

1. Download [RipClipShip-win-x64.zip](https://github.com/5055rips/rip-clip-and-ship/releases) from Releases.
2. Extract it into its own empty folder and run `RipClipShip.exe`. If upgrading from an older version in a shared folder, exit the tray app and extract the new ZIP into a separate folder. Older updaters can remove unrelated files.

- Clips: `Videos\Rips`
- Settings: `%AppData%\RipClipShip`

The app isn't code-signed, so Windows SmartScreen may warn you on first launch.

## Verify the download

Each release includes `SHA256SUMS.txt` with the SHA-256 of `RipClipShip-win-x64.zip`. Verify it in PowerShell:

```powershell
Get-FileHash .\RipClipShip-win-x64.zip -Algorithm SHA256
```

## Build from source

Requires the .NET 8 SDK:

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

## Tech stack

- C# / WPF on .NET 8
- FFmpeg
- Hardware video encoding (NVIDIA, AMD, Intel)

## License and security

- App: [MIT License](LICENSE). See [SECURITY.md](SECURITY.md) and use the repository's [private advisory form](https://github.com/5055rips/rip-clip-and-ship/security/advisories/new) to report security issues.
- FFmpeg: Separate binary under LGPL-2.1-or-later; downloaded and verified on first launch if not bundled. See [THIRD_PARTY.md](THIRD_PARTY.md).
