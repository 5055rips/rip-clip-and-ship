<p align="center">
  <img src="docs/banner.webp" alt="Rip Clip &amp; Ship">
</p>

<h1 align="center">Rip Clip &amp; Ship</h1>

<p align="center">Capture the last few minutes of a game, trim the video, and paste a file into Discord.</p>

## Why

A light way to record gameplay. Common recording software adds a watermark and comes with a lot of extra parts. This keeps the useful pieces and leaves the rest out.

## Settings

<table>
<tr>
<td valign="top">

Resolution, frame rate, quality, and codec are one picture. The line under the clip length says what that combination uses: size on disk, memory for the buffer, and how this screen is recorded. 300 seconds keeps the last 5 minutes.

While a watched game is open, the app keeps that buffer. Recording continues if you minimize the game or put another window in front. The picture stays that game window. A fullscreen game records the monitor. The hotkey saves the buffer and opens the editor. Ctrl+Alt+F9 is the usual shortcut.

Further down are the save folder, the Discord file size, the hotkey, game volume, and optional microphone and Discord tracks. Discord is everyone in the call as one mix. People cannot be split apart. Finished clips stay in the save folder. Nothing is uploaded.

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

One hotkey saves a clip. Clips from the same session stay in one list. A card shows a thumbnail, the time, and the length. Hover a card and the trash icon deletes it. The video is removed from the save folder.

<p align="center">
  <img src="docs/editor.png" alt="The editor, with a piece of the clip selected" width="860">
</p>

Open a card to play it. Drag either end of the bar to choose the piece. The times under the bar are the start, the length, and the end.

Each audio track in the file is a checkbox, on by default. Uncheck one to leave it out of the copy. A recording can include the game, the microphone, and Discord as separate tracks.

## Discord

The buttons under the preview set the largest file Discord will take. 20 MB is free, 50 is Nitro Basic, and 100 is a level 3 boosted server. The box on the right takes another size.

A shorter selection stays smaller than that limit. In the picture, the eight second piece stays about 7.4 MB, and 20 MB is only the ceiling. A selection that would come out larger is encoded down so the copy still fits.

Copy for Discord puts the video on the clipboard. Click the Discord message box and press Ctrl+V.

## Updates

<table>
<tr>
<td valign="top" width="360">

<img src="docs/update.png" alt="An update ready to install" width="340">

</td>
<td valign="top">

Check for updates reads the latest GitHub Release. The window names the new version, the version you have, and the release notes. Download and install checks the zip, then replaces the program. Later skips that version.

The app also looks on its own, about every six hours. Nothing is downloaded until you accept it.

</td>
</tr>
</table>

## Requirements

- Windows 10 22H2 or Windows 11
- A GPU with a hardware H.264 encoder: NVIDIA NVENC, AMD AMF, or Intel Quick Sync
- The .NET 8 SDK, to build from source

A downloaded release already contains the runtime. It does not ask you to install .NET.

AMD and Intel CPUs are fine. The app reads the GPU and uses that card's encoder. If the GPU resizer is missing, it resizes on the CPU and still encodes on the GPU. A machine with no hardware encoder does not record.

## Install

Download [RipClipShip-win-x64.zip](https://github.com/5055rips/rip-clip-and-ship/releases), unzip it, and run `RipClipShip.exe`. The zip is that program plus an `ffmpeg` folder.

Clips go to `Videos\Rips`. Settings and the capture log are in `%AppData%\RipClipShip`.

## Check the download

Each release lists the SHA-256 of `RipClipShip-win-x64.zip`. The same line is in `SHA256SUMS.txt` on that release.

```
Get-FileHash .\RipClipShip-win-x64.zip -Algorithm SHA256
```

The hash should match `SHA256SUMS.txt`. The updater checks the zip before it installs.

The executable is not code-signed, so Windows SmartScreen warns the first time.

## Open source

The source in this repository is the whole application, under the [MIT license](LICENSE). To report a security problem, use the [private advisory form](https://github.com/5055rips/rip-clip-and-ship/security/advisories/new). Details are in [SECURITY.md](SECURITY.md).

FFmpeg is a separate program, LGPL-2.1-or-later. This app starts `ffmpeg.exe`. It does not link FFmpeg. [THIRD_PARTY.md](THIRD_PARTY.md) records the build, the SHA-256, the license, and the source. The first launch downloads that build and refuses it when the hash does not match.

Clips, settings, and the game log stay on the computer. The app does not upload them. It downloads the pinned FFmpeg build, and it checks GitHub Releases. An update is downloaded only after you accept it.

## Tech stack

- C# and WPF on .NET 8
- FFmpeg and FFprobe, run as their own process
- Hardware H.264, or AV1 when Settings has it selected: `h264_nvenc` / `av1_nvenc`, `h264_amf` / `av1_amf`, or `h264_qsv` / `av1_qsv`
- The watched game window, or the whole monitor when that game is fullscreen
- That game's audio, the microphone, and Discord through WASAPI
- Hotkey through `RegisterHotKey`
- The Discord file is a clipboard file drop

## What this does not do

- It does not inject a DLL, install a driver, or draw an overlay.
- It does not read game memory. A death clip only reads new lines in `Client.txt`.
- It does not send clips, settings, or an account anywhere.
- It does not split a Discord call into one file per person. Discord does not provide that.

A clip records the game window. The app's own windows show up in a normal screenshot or screen share, so you can record a tutorial.

## Defaults

1080p, 60 fps, Medium, Discord file at 20 MB, hotkey Ctrl+Alt+F9. The microphone and the Discord track stay off until you turn them on. A death in the log saves a clip. The buffer is about 450 MB of RAM.

## Death clip

The app watches the `Client.txt` paths you listed and reads only lines appended after launch. A death looks like one of these:

```
[INFO Client 101948] : Name has been slain.
[INFO Client 101948] : Name has committed suicide.
```

The second line is a self-kill, such as a mana flask that removes life. Chat is ignored. `You have died N times.` is the login counter, not a death.

## Build

Install the .NET 8 SDK. From this repository:

```
dotnet test tests/RipClipShip.Tests/RipClipShip.Tests.csproj -c Release
dotnet build src/RipClipShip.csproj -c Release
```

The executable is `src/bin/Release/net8.0-windows/RipClipShip.exe`. That build uses the .NET 8 runtime already installed on the machine.

The release zip is self-contained. [`.github/workflows/release.yml`](.github/workflows/release.yml) is the script that produces it. The same steps locally:

```
./tools/fetch-ffmpeg.ps1
dotnet publish src/RipClipShip.csproj -c Release -r win-x64 --self-contained true -o publish -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -p:DebugType=none -p:DebugSymbols=false
```

`tools/fetch-ffmpeg.ps1` downloads the pinned FFmpeg build and refuses it when the hash does not match. The publish folder is `RipClipShip.exe` plus an `ffmpeg` folder. A normal first launch downloads FFmpeg itself when that folder is missing. A local publish matches this source and these flags. The zip on GitHub also includes the build machine's timestamps, so its file hash will differ.

## License

The application is [MIT](LICENSE). FFmpeg is LGPL-2.1-or-later and is not linked into this program. See [THIRD_PARTY.md](THIRD_PARTY.md).
