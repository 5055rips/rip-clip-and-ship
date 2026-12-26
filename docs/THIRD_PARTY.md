# Third-party software

Rip Clip & Ship runs FFmpeg as a separate process for recording and export. NVIDIA preview playback and the experimental direct GPU path also load the shared FFmpeg libraries dynamically through FFmpeg.AutoGen. Rip Clip & Ship is MIT licensed. The FFmpeg build keeps its own license.

## FFmpeg

| | |
|---|---|
| Version | n8.1.4-42-g989534991c |
| Build | FFmpeg-Builds autobuild 2026-12-17 12:44, Windows x64, LGPL, shared |
| File | ffmpeg-n8.1.4-42-g989534991c-win64-lgpl-shared-8.1.zip |
| SHA-256 | 330d6bb675635c53b0299469906856aa063ee1fc353b285898003f571ee6d2db |
| License | LGPL-2.1-or-later |
| Source | https://github.com/FFmpeg/FFmpeg |
| Build scripts | https://github.com/FFmpeg-Builds/FFmpeg-Builds |
| Download | https://github.com/FFmpeg-Builds/FFmpeg-Builds/releases/download/autobuild-2026-12-17-12-44/ffmpeg-n8.1.4-42-g989534991c-win64-lgpl-shared-8.1.zip |

This variant includes `h264_nvenc`, `h264_amf`, and `h264_qsv`, and the matching AV1 encoders `av1_nvenc`, `av1_amf`, and `av1_qsv`. It does not include libx264 or libx265. Those are GPL-only and are not shipped.

`tools/fetch-ffmpeg.ps1` downloads that zip and refuses it if the SHA-256 does not match. The DLLs next to `ffmpeg.exe` come from the same zip and are covered by the same LGPL terms. If you distribute a build, ship this notice with it and offer the corresponding FFmpeg source from the link above.

## OBS Studio

Game Capture can download OBS Studio 33.0.3 as a separate portable package after you click Install. It is not bundled with Rip Clip & Ship, and it keeps its own settings folder. Game Capture updates the shared OBS capture hook in `%ProgramData%\obs-studio-hook` so it matches that portable copy, then restores the previous hook after the game releases it.

| | |
|---|---|
| Version | 33.0.3 |
| File | OBS-Studio-33.0.3-Windows-x64.zip |
| Size | 235774237 bytes |
| SHA-256 | 18a68c325adbda6f6082d5281021a8d1e35a6432842800618e8690b71925c107 |
| License | GPL-2.0-or-later |
| Source | https://github.com/obsproject/obs-studio |
| Download | https://github.com/obsproject/obs-studio/releases/download/33.0.3/OBS-Studio-33.0.3-Windows-x64.zip |

## .NET

The self-contained Windows release includes the .NET 8 Windows Desktop runtime.

## Vortice.Direct3D11

The recorder uses Vortice 3.6.2 to convert the game window on the GPU. It is MIT licensed. Source: https://github.com/amerkoleci/Vortice.Windows

## NAudio

The editor uses NAudio.WinMM and NAudio.Core 2.4.0 for Windows audio output. Source: https://github.com/naudio/NAudio

MIT License

Copyright 2020 Mark Heath

Permission is hereby granted, free of charge, to any person obtaining a copy
of this software and associated documentation files (the "Software"), to deal
in the Software without restriction, including without limitation the rights
to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
copies of the Software, and to permit persons to whom the Software is
furnished to do so, subject to the following conditions:

The above copyright notice and this permission notice shall be included in all
copies or substantial portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE
SOFTWARE.

## FFmpeg.AutoGen

Version 8.0.0 provides the FFmpeg bindings for NVIDIA preview decoding and direct encoding. Source on [GitHub](https://github.com/Ruslan-B/FFmpeg.AutoGen).

MIT License

Copyright (c) 2025 Ruslan Balanukhin (Rationale One)

Permission is hereby granted, free of charge, to any person obtaining a copy
of this software and associated documentation files (the "Software"), to deal
in the Software without restriction, including without limitation the rights
to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
copies of the Software, and to permit persons to whom the Software is
furnished to do so, subject to the following conditions:

The above copyright notice and this permission notice shall be included in all
copies or substantial portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE
SOFTWARE.
