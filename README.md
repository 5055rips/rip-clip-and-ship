<p align="center">
  <img src="docs/banner.webp" alt="Rip Clip &amp; Ship">
</p>

<h1 align="center">Rip Clip &amp; Ship</h1>

<p align="center">Capture the last few minutes of a game, trim the video, and paste a file into Discord.</p>

## Why

Rip Clip &amp; Ship is a small recorder for gameplay. It keeps the last few minutes, lets you trim what you want, and makes a file you can paste into Discord. Common recording software adds a watermark and a lot of extra features. This one stays focused on recording, trimming, and sharing.

## Settings

<table>
<tr>
<td valign="top">

Settings is where you choose the picture: resolution, frame rate, quality, and codec. The summary under clip length estimates the file size and how much memory the buffer uses. The default clip length is 5 minutes.

Recording runs while a watched game is open, including when the game is minimized or another window is in front. It records that game window, or the whole monitor when the game is fullscreen. Press the hotkey to save the buffer and open the editor. The default shortcut is Ctrl+Alt+F9.

You can also set the save folder, the Discord size limit, the hotkey, game volume, and optional microphone and Discord audio. Discord audio is the whole call mixed together. Clips stay on your computer.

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

Press the hotkey and the clip is added to this list. Each clip shows a thumbnail, when it was saved, and how long it is. You can delete a clip from the list, which also removes the file from the save folder.

<p align="center">
  <img src="docs/editor.png" alt="The editor, with a piece of the clip selected" width="860">
</p>

Open a clip to play it, then drag the ends of the timeline to trim it. The editor shows the start time, the length of the selection, and the end time.

If the recording has more than one audio track, you can leave a track out of the copy. The game, the microphone, and Discord can each be recorded as their own track.

## Discord

Choose a size limit that matches Discord. 20 MB is the free limit, 50 MB is Nitro Basic, and 100 MB is a level 3 boosted server. You can type a different size if you need one.

If the trimmed clip is already under that size, the copy keeps the recording as it is. The example above is about 7.4 MB, so it stays under the 20 MB limit. If the selection is larger than the limit, the copy is compressed to fit.

Copy for Discord puts the file on the clipboard. Paste it into the Discord message box with Ctrl+V.

## Updates

<table>
<tr>
<td valign="top" width="360">

<img src="docs/update.png" alt="An update ready to install" width="340">

</td>
<td valign="top">

Check for updates looks at the latest GitHub release and shows the version and the release notes. You can download and install it, or choose Later to skip that version. The download is checked before anything is replaced.

The app also checks about every six hours. It only downloads an update after you accept it.

</td>
</tr>
</table>

## Requirements

- Windows 10 22H2 or Windows 11
- A GPU with a hardware H.264 encoder: NVIDIA NVENC, AMD AMF, or Intel Quick Sync
- The .NET 8 SDK, to build from source

A downloaded release already includes the runtime, so you do not need to install .NET.

AMD and Intel CPUs are fine. The app uses the GPU's hardware encoder. If the GPU cannot resize the picture, it resizes on the CPU and still encodes on the GPU. Recording stays off on a machine with no hardware encoder.

## Install

Download [RipClipShip-win-x64.zip](https://github.com/5055rips/rip-clip-and-ship/releases), unzip it, and run `RipClipShip.exe`. The zip contains that program and an `ffmpeg` folder.

Clips are saved to `Videos\Rips`. Settings and the capture log are in `%AppData%\RipClipShip`.

## Check the download

Each release lists the SHA-256 of `RipClipShip-win-x64.zip`. The same line is in `SHA256SUMS.txt` on that release.

```
Get-FileHash .\RipClipShip-win-x64.zip -Algorithm SHA256
```

The hash should match `SHA256SUMS.txt`. The updater checks the zip before it installs.

The executable is not code-signed, so Windows SmartScreen warns the first time.

## Open source

The source in this repository is the whole application, under the [MIT license](LICENSE). To report a security problem, use the [private advisory form](https://github.com/5055rips/rip-clip-and-ship/security/advisories/new). Details are in [SECURITY.md](SECURITY.md).

FFmpeg is a separate program, LGPL-2.1-or-later. This app starts `ffmpeg.exe` and does not link FFmpeg. [THIRD_PARTY.md](THIRD_PARTY.md) records the build, the SHA-256, the license, and the source. The first launch downloads that build and checks the hash before using it.

Clips, settings, and the game log stay on the computer. The app downloads the pinned FFmpeg build and checks GitHub Releases. It downloads an update only after you accept it.

## Tech stack

- C# and WPF on .NET 8
- FFmpeg and FFprobe, started as separate programs
- Hardware H.264, or AV1 when it is selected in Settings: `h264_nvenc` / `av1_nvenc`, `h264_amf` / `av1_amf`, or `h264_qsv` / `av1_qsv`
- The watched game window, or the whole monitor when that game is fullscreen
- Game audio, the microphone, and Discord, captured through WASAPI

## What this does not do

- It does not inject a DLL, install a driver, or draw an overlay.
- It does not read game memory. A death clip only reads new lines in `Client.txt`.
- It does not send clips, settings, or an account anywhere.
- It does not split a Discord call into one file per person. Discord does not provide that.

A clip records the game window. The app's own windows still show up in a normal screenshot or screen share, so you can record a tutorial.

## Defaults

The defaults are 1080p, 60 fps, Medium quality, a 20 MB Discord file, and the hotkey Ctrl+Alt+F9. The microphone and the Discord track stay off until you turn them on. A death in the log saves a clip. At these settings the buffer uses about 450 MB of RAM.

## Death clip

The app watches the `Client.txt` paths you listed and reads lines written after it starts. A death looks like one of these:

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

`tools/fetch-ffmpeg.ps1` downloads the pinned FFmpeg build and checks the hash before using it. The publish folder is `RipClipShip.exe` plus an `ffmpeg` folder. A normal first launch downloads FFmpeg itself when that folder is missing. A local publish matches this source and these flags. The zip on GitHub also includes the build machine's timestamps, so its file hash will differ.

## License

The application is [MIT](LICENSE). FFmpeg is LGPL-2.1-or-later and is not linked into this program. See [THIRD_PARTY.md](THIRD_PARTY.md).
