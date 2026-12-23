namespace RipClipShip;

// Pinned LGPL shared build. NVENC, AMF, and Quick Sync are in this build.
// libx264 is not. See docs/THIRD_PARTY.md.
public static class FfmpegPin
{
    public const string Version = "n8.1.4-42-g989534991c";
    public const string ZipName = "ffmpeg-n8.1.4-42-g989534991c-win64-lgpl-shared-8.1.zip";
    public const string Sha256 = "330d6bb675635c53b0299469906856aa063ee1fc353b285898003f571ee6d2db";
    public const string Url =
        "https://github.com/FFmpeg-Builds/FFmpeg-Builds/releases/download/autobuild-2026-12-17-12-44/" + ZipName;
    public const string License = "LGPL-2.1-or-later";
    public const string Source = "https://github.com/FFmpeg/FFmpeg";
    public const string Build = "https://github.com/FFmpeg-Builds/FFmpeg-Builds";
}
