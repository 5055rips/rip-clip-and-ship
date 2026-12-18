<p align="center">
  <img src="docs/banner.webp" alt="Rip Clip &amp; Ship">
</p>

<h1 align="center">Rip Clip &amp; Ship</h1>

<p align="center">Save the last few minutes of gameplay, trim the highlight, and paste it straight into Discord. No watermarks, no accounts, and no extra bloat.</p>

## Why use it

Rip Clip &amp; Ship keeps a rolling buffer while you play. Hit a hotkey to save a clip, trim down to the good part, and copy the file to your clipboard so you can paste it into Discord.

- **No watermarks or accounts**
- **Automatic death clips for Path of Exile**, from new deaths in the game log after launch
- **Discord exports** that keep the original quality under your limit and compress larger clips to fit
- **Separate audio tracks** for game audio, your microphone, and Discord
- **Capture that stays outside the game**, with no injection, drivers, overlays, or memory reading

## Recording and settings

<table>
<tr>
<td valign="top">

Recording keeps going while the game is open, even if you minimize it or switch to another window. It records the game window, or the whole monitor when the game is fullscreen. Press `Ctrl+Alt+F9` to save a clip and open the editor. You can change that hotkey in Settings.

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
  <img src="docs/clips.png" alt="Clips saved in this session" width="860">
</p>

Saved clips show up in this list, with a thumbnail, the time, and the length. Open a clip to trim it, or delete it.

<p align="center">
  <img src="docs/editor.png" alt="The editor, with a piece of the clip selected" width="860">
</p>

Open a clip to play it back, then drag the ends of the timeline to keep the part you want. The start, length, and end of the selection are shown under the timeline.

If you recorded more than one audio track, you can leave any of them out of the copy. Game audio, your microphone, and Discord can each be saved separately.

## Discord

Pick a size that Discord will accept. 20 MB is the Discord free limit (no Nitro), 50 MB is Nitro Basic, and 100 MB is a level 3 boosted server. You can enter a different size if you need to.

If the trimmed clip is already under that size, it keeps the original quality. If it is larger, it is compressed to fit.

Copy for Discord puts the file on your clipboard. Go to the channel you want to share the video in and paste it in (Ctrl+V).

## Path of Exile death clips

When you play Path of Exile, the app watches the game log and saves a clip when you die. It reads lines written after the app starts. A death looks like one of these:

```
[INFO Client 101948] : Name has been slain.
[INFO Client 101948] : Name has committed suicide.
```

Chat messages are ignored, and the login "You have died N times." line does not trigger a clip.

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

- Video: 1080p, 60 fps, Medium quality (about 435 MB of RAM for the replay buffer)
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
2. Extract it and run `RipClipShip.exe`.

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
