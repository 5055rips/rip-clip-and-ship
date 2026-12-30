$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $PSScriptRoot
$dest = Join-Path $root "third_party\ffmpeg"
# Upstream autobuilds expire. This release contains the same LGPL shared build.
$url = "https://github.com/5055rips/rip-clip-and-ship/releases/download/v0.4.3/RipClipShip-win-x64.zip"
$expected = "822f2adb20c385ab99fc4729538ec25944c598a024334f080e877caeacec0c88"
$temp = New-TemporaryFile
try {
    Invoke-WebRequest -Uri $url -OutFile $temp.FullName
    if ((Get-FileHash $temp.FullName -Algorithm SHA256).Hash -ne $expected) {
        throw "Unexpected v0.4.3 archive checksum"
    }
    $archive = [IO.Compression.ZipFile]::OpenRead($temp.FullName)
    try {
        New-Item -ItemType Directory -Force -Path $dest | Out-Null
        foreach ($entry in $archive.Entries) {
            if ($entry.FullName -match '^ffmpeg/([^/]+)$') {
                [IO.Compression.ZipFileExtensions]::ExtractToFile($entry, (Join-Path $dest $Matches[1]), $true)
            }
        }
        foreach ($name in "ffmpeg.exe", "ffprobe.exe", "FFMPEG-LICENSE.txt") {
            if (!$archive.GetEntry("ffmpeg/$name")) { throw "Missing $name" }
        }
    } finally { $archive.Dispose() }
} finally { Remove-Item -LiteralPath $temp.FullName }
