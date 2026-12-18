![Rip Clip & Ship](docs/banner.webp)

# Rip Clip & Ship

Rip Clip & Ship allows you to easily capture the last few minutes of a game, trim the video and quickly share the video in Discord without any hassle.

## Why

I wanted a light way for people in our community to record gameplay. Common recording software adds a watermark and comes with a lot of bloat. I made this to be convenient, taking the parts that already worked in other apps and building them around what we actually need.

## Features

- One hotkey saves a clip. Saves from the same session stay in one list. Pick a thumbnail to trim or delete it.
- Drag the start and end, then copy and paste a file sized for Discord into the channel.
- A death in the Path of Exile log can save itself.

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

The hash should match the release page. The release notes also link that hash on VirusTotal. The updater reads the digest GitHub stores on the zip and refuses a file that does not match.

The executable is not code-signed, so Windows SmartScreen warns the first time.

## Open source

The source in this repository is the whole application, under the [MIT license](LICENSE). To report a security problem, use the [private advisory form](https://github.com/5055rips/rip-clip-and-ship/security/advisories/new). Details are in [SECURITY.md](SECURITY.md).

FFmpeg is a separate program, LGPL-2.1-or-later. This app starts `ffmpeg.exe`. It does not link FFmpeg. [THIRD_PARTY.md](THIRD_PARTY.md) records the build, the SHA-256, the license, and the source. The first launch downloads that build and refuses it when the hash does not match.

Clips, settings, and the game log stay on the computer. The app does not upload them. It downloads the pinned FFmpeg build, and it checks GitHub Releases. An update is downloaded only after you accept it.

## Tech stack

- C# and WPF on .NET 8
- FFmpeg and FFprobe, run as their own process
- Hardware H.264: `h264_nvenc`, `h264_amf`, or `h264_qsv`
- The watched game window, or the whole monitor when that game is fullscreen
- That game's audio, the microphone, and Discord through WASAPI
- Hotkey through `RegisterHotKey`
- The Discord file is a clipboard file drop

The same list is on the About screen.

## What this does not do

- It does not inject a DLL, install a driver, or draw an overlay.
- It does not read game memory. A death clip only reads new lines in `Client.txt`.
- It does not send clips, settings, or an account anywhere.
- It does not split a Discord call into one file per person. Discord does not provide that.

The editor and settings windows are excluded from capture.

## Defaults

1080p, 60 fps, Medium, Discord file at 20 MB, hotkey Ctrl+Alt+F9. The microphone and the Discord track stay off until you turn them on. A death in the log saves a clip. The buffer is about 450 MB of RAM.

## Death clip

The app watches the `Client.txt` paths you listed and reads only lines appended after launch. A death looks like one of these:

```
[INFO Client 101948] : Name has been slain.
[INFO Client 101948] : Name has committed suicide.
```

The second line is a self-kill, such as a mana flask that removes life. Chat is ignored. `You have died N times.` is the login counter, not a death. A character filter limits the match to one name. Leave it blank to match every death in the log.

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
