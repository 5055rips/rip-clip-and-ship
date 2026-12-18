# Rip Clip & Ship

Rip Clip & Ship keeps the last few minutes of a game, trims them, and copies a file small enough to paste into Discord.

It is a Windows tray app. Recording runs only while a watched game is the window in front. One hotkey saves that buffer. The editor opens when you leave the game, so it does not sit on top of the match.

## Features

- Replay buffer, 5 minutes by default. Nothing is written to disk until you save a clip.
- Hotkey saves the buffer. Each save in the same play session is kept. The editor opens when you leave the game and shows a thumbnail for every clip from that session. Choose one to edit it. Back returns to the thumbnails.
- Trim by dragging the start and end. Times are shown to the millisecond, and the Discord file uses that range.
- Preview stays paused until you press Play. Playback loops the selection.
- Copy for Discord encodes H.264 under a size you set and puts the file on the clipboard. In Discord, click the message box and press Ctrl+V.
- Picture controls: 720p, 1080p, 1440p, or native; 30, 60, or 120 fps; Low, Medium, High, or a custom bitrate.
- Optional microphone track, with its own device and volume.
- Optional Discord track. Windows mixes everyone in the call into one stream. People cannot be split apart. The game track leaves that mix out, so voices are not doubled.
- Optional death clip. The app follows new lines in Path of Exile's `Client.txt`. After "has been slain." it keeps recording for 10 seconds, or until you leave the game if that is sooner.
- Path of Exile and Path of Exile 2 are detected from the usual install folder and from Steam libraries, including libraries on another drive. The game is watched by program name, so the drive does not matter for recording.
- First launch is a short setup: hotkey, games, picture, sound, and save folder. Later launches open Settings. Setup can be run again from the tray.
- If FFmpeg is not beside the app, the first launch downloads a pinned build, checks its SHA-256, and continues.
- The app checks GitHub Releases about every six hours, and when you choose Check for updates. A newer version is installed only after you accept it.

## Requirements

- Windows 10 22H2 or Windows 11
- A GPU encoder: NVIDIA NVENC, AMD AMF, or Intel Quick Sync
- The .NET 8 SDK, to build from source

A downloaded release already contains the .NET runtime. Running that copy does not ask you to install .NET.

Recording stays off if none of those encoders is available. There is no software encoder fallback.

## Other computers

The processor can be AMD or Intel. This is a 64-bit Windows program. It does not depend on a particular CPU.

Recording follows the graphics card:

- AMD Radeon uses AMF (`h264_amf`)
- NVIDIA uses NVENC (`h264_nvenc`)
- Intel uses Quick Sync (`h264_qsv`)

On startup the app reads the GPU name and picks that encoder. It then tries that GPU's resizer. If the resizer is unavailable, it resizes on the CPU and still encodes on the GPU. A current Radeon with the AMD graphics driver installed is the AMD path. A Ryzen processor is enough for the app itself. The GPU still has to encode H.264. A machine with no hardware encoder does not record.

Capture uses Desktop Duplication on the normal Windows desktop. Windows 10 22H2 or Windows 11 is the supported range.

## Open source

The source in this repository is the whole application, under the [MIT license](LICENSE). You can read it, build it, and compare a build with that source.

FFmpeg is a separate open-source program, LGPL-2.1-or-later. Rip Clip & Ship starts `ffmpeg.exe`. It does not link FFmpeg into the application. [THIRD_PARTY.md](THIRD_PARTY.md) records the exact build, the SHA-256, the license, and the link to the FFmpeg source. The first launch downloads that build and refuses it when the hash does not match.

Clips, settings, and the game log stay on the computer. The app does not upload them. The network calls are that pinned FFmpeg download and a check of GitHub Releases. An update is downloaded only after you accept it.

Encoding uses the H.264 encoder in the graphics driver already on the PC: NVIDIA NVENC, AMD AMF, or Intel Quick Sync.

## Tech stack

- C# and WPF on .NET 8. The windows are native. There is no web view.
- FFmpeg and FFprobe, LGPL shared build, started as their own process. This program does not link FFmpeg. The pin, license, and checksum are in [THIRD_PARTY.md](THIRD_PARTY.md).
- Hardware H.264 only: `h264_nvenc`, `h264_amf`, or `h264_qsv`. libx264 is not used.
- Desktop capture through FFmpeg `ddagrab`. The app tries that GPU's hardware resizer first. If the resizer is missing, it resizes on the CPU and still encodes on the GPU.
- System audio and the microphone through WASAPI. Discord audio, when enabled, is process loopback of `Discord.exe`, Canary, or PTB.
- The hotkey is `RegisterHotKey`, not a low-level keyboard hook.
- The Discord file is placed on the clipboard as a file drop.
- Updates are GitHub Releases. The app and FFmpeg are the only downloads, and only as described above.

The same list is on the About screen.

## What this does not do

- It does not inject a DLL into the game.
- It does not install a driver.
- It does not draw an overlay inside the game.
- It does not read game memory. The death clip only tails new lines in `Client.txt`.
- It does not send clips, settings, or an account anywhere.
- It does not split a Discord call into one file per person. Discord does not provide that.

The editor and settings windows are excluded from capture.

## Defaults

A new install keeps the last 5 minutes at 1080p, 60 fps, and Medium quality, and sizes the Discord file to 20 MB. The hotkey is Ctrl+Alt+F9. Clips go to `Videos\Rips`. The microphone and the Discord track stay off until you turn them on. A death in the log saves a clip. That buffer is about 450 MB of RAM, and Settings shows the figure for the numbers you choose. Settings and the capture log are in `%AppData%\RipClipShip`.

## Death clip

Turn the option on in setup or under Settings. The app watches the `Client.txt` paths you listed. The usual Path of Exile 2 log is:

`C:\Program Files (x86)\Grinding Gear Games\Path of Exile 2\logs\Client.txt`

A death line looks like this:

```
[INFO Client 101948] : Name has been slain.
```

The app starts at the end of the file and reads only lines appended after that. Chat is ignored. `You have died N times.` is the login counter, not a death. A character filter limits the match to one name. Leave it blank to match every death in the log.

## Build

```
dotnet test tests/RipClipShip.Tests/RipClipShip.Tests.csproj -c Release
dotnet build src/RipClipShip.csproj -c Release
```

The executable is `src/bin/Release/net8.0-windows/RipClipShip.exe`. Double-click `RipClipShip.cmd` in this folder to start that build.

`tools/fetch-ffmpeg.ps1` downloads the pinned FFmpeg build, checks the hash, and puts it where a Release build can copy it next to the app. A normal first launch does the same download itself, so end users do not run the script. Release builds run it so the zip already contains FFmpeg.

## Updates

Releases are published from this repository. Publishing a release runs `.github/workflows/release.yml`, which builds the app, fetches FFmpeg, and attaches `RipClipShip-win-x64.zip`. Tag the release `v0.2.0` or similar. The running app compares that tag with its own version.

Check for updates is in the tray and in Settings. Later hides that version until a newer one exists. Download and install checks the asset hash, replaces the files next to `RipClipShip.exe`, and starts the app again. Settings in `%AppData%` are left alone.

This build is not code-signed. Windows SmartScreen warns the first time you run `RipClipShip.exe`.

## License

The application is [MIT](LICENSE). FFmpeg is LGPL-2.1-or-later and is not linked into this program. See [THIRD_PARTY.md](THIRD_PARTY.md).
