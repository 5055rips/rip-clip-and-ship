<p align="center">
  <img src="docs/banner.webp" alt="Rip Clip &amp; Ship">
</p>

<h1 align="center">Rip Clip &amp; Ship</h1>

<p align="center">Clip the last few minutes of a game, trim the video, and paste it into Discord.</p>

## Why

Rip Clip &amp; Ship keeps the last few minutes of gameplay while you play. Press a hotkey to save a clip, trim the part you want, and paste a file into Discord. Clips are saved without a watermark, and there is no account to create.

## Settings

<table>
<tr>
<td valign="top">

Video settings are easy to set to your preference, with an estimate of file size and RAM usage shown below. Clip length is how long a saved clip can be, and 5 minutes is the usual choice.

Recording stays on while the game is open, even if you minimize it or switch to another window. It records the game window, or the whole monitor when the game is fullscreen. Press your hotkey to save the clip and open the editor. The default shortcut is Ctrl+Alt+F9.

You can also choose the save folder, the Discord size limit, the hotkey, and the volume. Microphone and Discord audio are optional. Discord is recorded as everyone in the call together.

</td>
<td valign="top" width="340">

<img src="docs/settings.png" alt="Settings, with the picture choices" width="320">

</td>
</tr>
</table>

## Preview and editing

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

## Updates

<table>
<tr>
<td valign="top" width="360">

<img src="docs/update.png" alt="An update ready to install" width="340">

</td>
<td valign="top">

When a new version is available, the app shows the release notes and lets you install it or choose Later.

The app also checks for updates about every six hours, and it downloads an update only after you accept it.

</td>
</tr>
</table>

## Requirements

- Windows 10 22H2 or Windows 11
- A graphics card with hardware video encoding from NVIDIA, AMD, or Intel
- The .NET 8 SDK, if you want to build from source

The download already includes what it needs to run, so you do not need to install .NET.

## Install

Download [RipClipShip-win-x64.zip](https://github.com/5055rips/rip-clip-and-ship/releases), unzip it, and run `RipClipShip.exe`.

Clips are saved to `Videos\Rips`. Settings are stored in `%AppData%\RipClipShip`.

## Check the download

Each release lists the SHA-256 of `RipClipShip-win-x64.zip`. The same line is in `SHA256SUMS.txt` on that release.

```
Get-FileHash .\RipClipShip-win-x64.zip -Algorithm SHA256
```

The hash should match `SHA256SUMS.txt`.

The app is not code-signed, so Windows may warn you the first time you run it.

## Open source

The source is in this repository, under the [MIT license](LICENSE). To report a security problem, use the [private advisory form](https://github.com/5055rips/rip-clip-and-ship/security/advisories/new). Details are in [SECURITY.md](SECURITY.md).

FFmpeg is included as a separate program under the LGPL-2.1-or-later license. See [THIRD_PARTY.md](THIRD_PARTY.md). The first launch downloads FFmpeg and checks it before using it.

## Tech stack

- C# and WPF on .NET 8
- FFmpeg
- Hardware encoding on NVIDIA, AMD, or Intel graphics
- Game audio, with optional microphone and Discord tracks

## What this does not do

- It stays outside the game. It does not inject into the game, install a driver, or draw an overlay.
- It does not read game memory. A death clip reads the game's log.
- It does not upload your clips or settings.
- Discord audio is everyone in the call together, so it cannot be split by person.

## Defaults

Out of the box, recording is 1080p, 60 fps, and Medium quality. The Discord file limit is 20 MB, and the hotkey is Ctrl+Alt+F9. Microphone and Discord audio stay off until you turn them on. In Path of Exile, a death saves a clip. At these settings the replay uses about 435 MB of RAM.

## Death clip

In Path of Exile, the app watches the game log and saves a clip when you die. It reads lines written after the app starts. A death looks like one of these:

```
[INFO Client 101948] : Name has been slain.
[INFO Client 101948] : Name has committed suicide.
```

Chat is ignored. The "You have died N times." line at login is left alone.

## Build

Install the .NET 8 SDK. From this repository:

```
dotnet test tests/RipClipShip.Tests/RipClipShip.Tests.csproj -c Release
dotnet build src/RipClipShip.csproj -c Release
```

The executable is `src/bin/Release/net8.0-windows/RipClipShip.exe`. That build uses the .NET 8 runtime already installed on the machine.

The release zip includes the runtime. [`.github/workflows/release.yml`](.github/workflows/release.yml) builds it. To make the same kind of build locally:

```
./tools/fetch-ffmpeg.ps1
dotnet publish src/RipClipShip.csproj -c Release -r win-x64 --self-contained true -o publish -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -p:DebugType=none -p:DebugSymbols=false
```

`tools/fetch-ffmpeg.ps1` downloads FFmpeg and checks it before using it. The publish folder contains `RipClipShip.exe` and an `ffmpeg` folder. If that folder is missing, the app downloads FFmpeg on first launch. A zip built on GitHub can have a different file hash, because the build machine writes its own timestamps into the archive.

## License

The application is [MIT](LICENSE). FFmpeg is LGPL-2.1-or-later. See [THIRD_PARTY.md](THIRD_PARTY.md).
