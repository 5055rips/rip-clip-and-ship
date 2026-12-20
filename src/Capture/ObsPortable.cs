using System.IO.Compression;
using System.Net.Http;
using System.Security.Cryptography;

namespace RipClipShip.Capture;

internal static partial class ObsPortable
{
    public const string Version = "33.0.3";
    public const long ZipBytes = 235_774_237;
    private const string Sha256 = "18a68c325adbda6f6082d5281021a8d1e35a6432842800618e8690b71925c107";
    private const string Url = $"https://github.com/obsproject/obs-studio/releases/download/{Version}/OBS-Studio-{Version}-Windows-x64.zip";
    private const string Marker = "portable_mode.txt";
    private const string Exe = @"bin\64bit\obs64.exe";
    // OBS 33 ships plugins under core\, not obs-plugins\64bit.
    private static readonly string[] RequiredFiles =
    [
        Exe, @"bin\64bit\obs.dll", @"core\win-capture\win-capture.dll",
        @"core\obs-websocket\obs-websocket.dll", @"core\win-wasapi\win-wasapi.dll",
        @"core\win-capture\data\graphics-hook64.dll", @"core\win-capture\data\inject-helper64.exe"
    ];

    public static string Root => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "RipClipShip", "obs-" + Version);
    public static string Executable => Path.Combine(Root, Exe);
    public static bool IsInstalled => Status.State == PortableState.Current;

    internal static bool IsInstalledAt(string root)
    {
        var directory = new DirectoryInfo(root);
        if (!directory.Exists || directory.Attributes.HasFlag(FileAttributes.ReparsePoint)
            || directory.Parent!.Attributes.HasFlag(FileAttributes.ReparsePoint))
            return false;

        var marker = new FileInfo(Path.Combine(root, Marker));
        if (!marker.Exists || marker.Attributes.HasFlag(FileAttributes.ReparsePoint))
            return false;

        foreach (var name in RequiredFiles)
        {
            var file = new FileInfo(Path.Combine(root, name));
            if (!file.Exists || file.Attributes.HasFlag(FileAttributes.ReparsePoint) || file.Length == 0)
                return false;
            for (var folder = file.Directory!; folder.FullName != directory.FullName; folder = folder.Parent!)
                if (folder.Attributes.HasFlag(FileAttributes.ReparsePoint))
                    return false;
        }
        return true;
    }

    public static async Task InstallAsync(IProgress<(double Fraction, string Status)> progress, CancellationToken cancel)
    {
        cancel.ThrowIfCancellationRequested();
        if (IsInstalled)
        {
            progress.Report((1, "Portable OBS is ready."));
            return;
        }

        progress.Report((0, "Connecting to GitHub for OBS Studio " + Version + "."));
        using var handler = new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false };
        using var http = new HttpClient(handler);
        http.DefaultRequestHeaders.UserAgent.ParseAdd("RipClipShip/" + StackInfo.Version);
        using var response = await OpenDownloadAsync(http, cancel).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        if (response.Content.Headers.ContentLength is long length && length != ZipBytes)
            throw new InvalidDataException("The OBS download size does not match the release.");

        await using var stream = await response.Content.ReadAsStreamAsync(cancel).ConfigureAwait(false);
        await InstallFromStreamAsync(stream, Root, ZipBytes, Sha256, progress, cancel, maintenance: true).ConfigureAwait(false);
    }

    private static async Task<HttpResponseMessage> OpenDownloadAsync(HttpClient http, CancellationToken cancel)
    {
        var uri = new Uri(Url);
        for (var hop = 0; hop < 5; hop++)
        {
            if (!UpdateCheck.IsAllowedHost(uri) || !uri.IsDefaultPort || uri.UserInfo.Length != 0)
                throw new InvalidDataException("The OBS download link left GitHub.");
            var response = await http.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, cancel).ConfigureAwait(false);
            if ((int)response.StatusCode is < 300 or >= 400)
                return response;

            using (response)
            {
                var next = response.Headers.Location ?? throw new InvalidDataException("Missing OBS download link.");
                uri = new Uri(uri, next);
            }
        }
        throw new InvalidDataException("Too many redirects downloading OBS.");
    }

    internal static async Task InstallFromStreamAsync(Stream input, string root, long expectedBytes, string expectedHash,
        IProgress<(double Fraction, string Status)> progress, CancellationToken cancel, bool maintenance = false)
    {
        cancel.ThrowIfCancellationRequested();
        var parent = Directory.CreateDirectory(Path.GetDirectoryName(root)!);
        if (parent.Attributes.HasFlag(FileAttributes.ReparsePoint))
            throw new IOException("The portable OBS folder cannot be installed through a directory link.");

        // Never extract over an installation or reuse a staging tree left by a crashed process.
        var stage = Path.Combine(parent.FullName, ".obs-" + Guid.NewGuid().ToString("N"));
        await using var zip = new FileStream(stage + ".zip", FileMode.CreateNew, FileAccess.ReadWrite,
            FileShare.None, 81920, FileOptions.Asynchronous | FileOptions.DeleteOnClose);
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = new byte[81920];
        long total = 0;
        var percent = 0;
        while (true)
        {
            var read = await input.ReadAsync(buffer, cancel).ConfigureAwait(false);
            if (read == 0)
                break;
            total += read;
            if (total > expectedBytes)
                throw new InvalidDataException("The OBS download is larger than expected.");
            hash.AppendData(buffer, 0, read);
            await zip.WriteAsync(buffer.AsMemory(0, read), cancel).ConfigureAwait(false);
            if (total * 100 / expectedBytes > percent)
            {
                percent = (int)(total * 100 / expectedBytes);
                progress.Report((percent * 0.008, $"Downloading OBS Studio. {percent}%"));
            }
        }
        if (total != expectedBytes || !Convert.ToHexString(hash.GetHashAndReset()).Equals(expectedHash, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("The OBS download did not match the verified release.");

        cancel.ThrowIfCancellationRequested();
        zip.Position = 0;
        Directory.CreateDirectory(stage);
        try
        {
            await ExtractAsync(zip, stage, progress, cancel).ConfigureAwait(false);
            using (File.Open(Path.Combine(stage, Marker), FileMode.CreateNew)) { }
            bool Valid(string directory) => IsInstalledAt(directory) && (!maintenance || CorrectVersion(directory));
            if (!Valid(stage))
                throw new InvalidDataException("The download is missing required OBS Studio files.");
            cancel.ThrowIfCancellationRequested();
            Publish(stage, root, maintenance, Valid);
        }
        catch
        {
            try { Directory.Delete(stage, recursive: true); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            throw;
        }
        progress.Report((1, "Portable OBS is ready."));
    }

    private static async Task ExtractAsync(Stream stream, string stage,
        IProgress<(double Fraction, string Status)> progress, CancellationToken cancel)
    {
        using var archive = new ZipArchive(stream, ZipArchiveMode.Read, leaveOpen: true);
        var invalid = Path.GetInvalidFileNameChars();
        var percent = -1;
        for (var i = 0; i < archive.Entries.Count; i++)
        {
            if (i * 100 / archive.Entries.Count > percent)
            {
                percent = i * 100 / archive.Entries.Count;
                progress.Report((0.8 + percent * 0.002, "Extracting portable OBS."));
            }
            cancel.ThrowIfCancellationRequested();
            var entry = archive.Entries[i];
            var name = entry.FullName.Replace('\\', '/');
            var path = Path.GetFullPath(Path.Combine(stage, name));
            if (!path.StartsWith(stage + Path.DirectorySeparatorChar, StringComparison.Ordinal)
                || name.TrimEnd('/').Split('/').Any(part => part.Length == 0 || part.EndsWith('.') ||
                    part.EndsWith(' ') || part.IndexOfAny(invalid) >= 0)
                || (entry.ExternalAttributes & (int)FileAttributes.ReparsePoint) != 0
                || (entry.ExternalAttributes >> 16 & 0xf000) == 0xa000) // Unix symlink
                throw new InvalidDataException("Unsafe path in the OBS archive.");

            if (name.EndsWith('/'))
            {
                Directory.CreateDirectory(path);
                continue;
            }
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            using var source = entry.Open();
            await using var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, true);
            await source.CopyToAsync(output, cancel).ConfigureAwait(false);
        }
    }
}
