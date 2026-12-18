using System.IO.Compression;
using System.Net.Http;
using System.Security.Cryptography;

namespace RipClipShip.Capture;

public static class FfmpegFetch
{
    public const long MaxBytes = 200L * 1024 * 1024;

    public static async Task<string> Ensure(Action<string> status, CancellationToken cancel)
    {
        var existing = FfmpegLocator.Find();
        if (existing != null)
            return existing;

        status("Downloading the recorder. This happens once.");
        var zip = Path.Combine(Path.GetTempPath(), FfmpegPin.ZipName);
        await Download(FfmpegPin.Url, zip, status, cancel);
        await using (var stream = File.OpenRead(zip))
        {
            var hash = Convert.ToHexString(SHA256.HashData(stream));
            if (!hash.Equals(FfmpegPin.Sha256, StringComparison.OrdinalIgnoreCase))
            {
                TryDelete(zip);
                throw new InvalidOperationException("The download didn't match. Nothing was installed.");
            }
        }

        status("Finishing setup.");
        var dest = FfmpegLocator.InstallDirectory();
        Extract(zip, dest);
        TryDelete(zip);
        return FfmpegLocator.Find() ?? throw new InvalidOperationException("The recorder files didn't finish installing.");
    }

    public static void Extract(string zipPath, string dest)
    {
        var root = Path.GetFullPath(dest);
        Directory.CreateDirectory(root);
        using var zip = ZipFile.OpenRead(zipPath);
        string? bin = null;
        foreach (var entry in zip.Entries)
        {
            RejectUnsafe(entry.FullName);
            if (entry.Name.Equals("ffmpeg.exe", StringComparison.OrdinalIgnoreCase))
                bin = DirectoryName(entry.FullName);
        }

        if (bin == null)
            throw new InvalidOperationException("The download didn't include the recorder.");

        foreach (var entry in zip.Entries)
        {
            RejectUnsafe(entry.FullName);
            if (string.IsNullOrEmpty(entry.Name))
                continue;
            var folder = DirectoryName(entry.FullName);
            if (!folder.Equals(bin, StringComparison.OrdinalIgnoreCase))
                continue;
            var target = Path.GetFullPath(Path.Combine(root, entry.Name));
            if (!target.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("The download has a bad path.");
            entry.ExtractToFile(target, overwrite: true);
        }

        if (!File.Exists(Path.Combine(root, "ffmpeg.exe")))
            throw new InvalidOperationException("The recorder files didn't finish installing.");
    }

    private static async Task Download(string url, string dest, Action<string> status, CancellationToken cancel)
    {
        using var handler = new HttpClientHandler { AllowAutoRedirect = false };
        using var http = new HttpClient(handler) { Timeout = TimeSpan.FromMinutes(5) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("RipClipShip/" + StackInfo.Version);
        using var response = await Send(http, url, cancel);
        if (!response.IsSuccessStatusCode)
            throw new InvalidOperationException("Couldn't download the recorder. Check the connection and open the app again.");
        var length = response.Content.Headers.ContentLength;
        if (length is > MaxBytes)
            throw new InvalidOperationException("The recorder download is larger than expected.");
        await using var input = await response.Content.ReadAsStreamAsync(cancel);
        await using var output = File.Create(dest);
        var buffer = new byte[81920];
        long total = 0;
        var nextNote = 0L;
        while (true)
        {
            var read = await input.ReadAsync(buffer, cancel);
            if (read == 0)
                break;
            total += read;
            if (total > MaxBytes)
                throw new InvalidOperationException("The recorder download is larger than expected.");
            await output.WriteAsync(buffer.AsMemory(0, read), cancel);
            if (length is > 0 && total - nextNote > length / 10)
            {
                nextNote = total;
                status("Downloading the recorder. " + (total * 100 / length.Value) + "%");
            }
        }
    }

    private static async Task<HttpResponseMessage> Send(HttpClient http, string url, CancellationToken cancel)
    {
        var current = url;
        for (var hop = 0; hop < 5; hop++)
        {
            if (!Uri.TryCreate(current, UriKind.Absolute, out var uri) || !UpdateCheck.IsAllowedHost(uri))
                throw new InvalidOperationException("The recorder link left the expected site.");
            using var request = new HttpRequestMessage(HttpMethod.Get, uri);
            var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancel);
            if ((int)response.StatusCode is < 300 or >= 400)
                return response;
            var next = response.Headers.Location;
            response.Dispose();
            if (next == null)
                throw new InvalidOperationException("Couldn't download the recorder. Check the connection and open the app again.");
            current = next.IsAbsoluteUri ? next.ToString() : new Uri(uri, next).ToString();
        }

        throw new InvalidOperationException("Couldn't download the recorder. Check the connection and open the app again.");
    }

    private static void RejectUnsafe(string name)
    {
        if (name.Contains("..", StringComparison.Ordinal) || Path.IsPathRooted(name.Replace('/', Path.DirectorySeparatorChar)))
            throw new InvalidOperationException("The download has a bad path.");
    }

    private static string DirectoryName(string entryName)
    {
        var normalized = entryName.Replace('/', Path.DirectorySeparatorChar).TrimEnd(Path.DirectorySeparatorChar);
        var slash = normalized.LastIndexOf(Path.DirectorySeparatorChar);
        return slash < 0 ? "" : normalized[..slash];
    }

    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch
        {
            // The temp zip can be cleaned up later.
        }
    }
}
