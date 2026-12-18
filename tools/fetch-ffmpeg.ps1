$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $PSScriptRoot
$dest = Join-Path $root "third_party\ffmpeg"
$zipName = "ffmpeg-n8.1.4-42-g989534991c-win64-lgpl-shared-8.1.zip"
$expected = "330d6bb675635c53b0299469906856aa063ee1fc353b285898003f571ee6d2db"
$url = "https://github.com/FFmpeg-Builds/FFmpeg-Builds/releases/download/autobuild-2026-12-17-12-44/$zipName"
$zip = Join-Path $env:TEMP $zipName
$unpack = Join-Path $env:TEMP "ripclipship-ffmpeg"

Invoke-WebRequest -Uri $url -OutFile $zip
$hash = (Get-FileHash -Algorithm SHA256 -Path $zip).Hash
if ($hash -ne $expected) {
    throw "SHA-256 mismatch. Expected $expected, got $hash"
}

if (Test-Path $unpack) { Remove-Item $unpack -Recurse -Force }
Expand-Archive -Path $zip -DestinationPath $unpack
$exe = Get-ChildItem $unpack -Recurse -Filter ffmpeg.exe | Select-Object -First 1
if (-not $exe) { throw "ffmpeg.exe was not in the zip." }

New-Item -ItemType Directory -Force -Path $dest | Out-Null
Copy-Item (Join-Path $exe.DirectoryName "*") $dest -Force
$license = Get-ChildItem $unpack -Recurse -Filter "LICENSE*" | Select-Object -First 1
if ($license) { Copy-Item $license.FullName (Join-Path $dest "FFMPEG-LICENSE.txt") -Force }
Write-Output "FFmpeg is in $dest"
