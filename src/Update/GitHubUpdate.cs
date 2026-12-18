using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace RipClipShip;

public sealed class ReleaseInfo
{
    public string Version { get; init; } = "";
    public string Notes { get; init; } = "";
    public string Page { get; init; } = "";
    public string AssetUrl { get; init; } = "";
    public string Sha256 { get; init; } = "";
}

public static class UpdateSource
{
    public const string Owner = "5055rips";
    public const string Repo = "rip-clip-and-ship";
    public const string AssetName = "RipClipShip-win-x64.zip";

    public static string LatestUrl =>
        "https://api.github.com/repos/" + Owner + "/" + Repo + "/releases/latest";
}

public static class UpdateCheck
{
    public static readonly TimeSpan Interval = TimeSpan.FromHours(6);

    public static bool IsNewer(string current, string latest)
    {
        if (!TryVersion(current, out var have) || !TryVersion(latest, out var offer))
            return false;
        return offer > have;
    }

    public static bool ShouldPrompt(string current, string latest, string? ignored, bool manual)
    {
        if (!IsNewer(current, latest))
            return false;
        if (manual)
            return true;
        return !string.Equals(ignored?.Trim(), latest.Trim(), StringComparison.OrdinalIgnoreCase);
    }

    public static bool Due(string? lastUtc, DateTime now)
    {
        if (string.IsNullOrWhiteSpace(lastUtc))
            return true;
        if (!DateTime.TryParse(lastUtc, null, System.Globalization.DateTimeStyles.RoundtripKind, out var last))
            return true;
        return now.ToUniversalTime() - last.ToUniversalTime() >= Interval;
    }

    public static bool IsReleaseAsset(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri))
            return false;
        if (!string.Equals(uri.Scheme, "https", StringComparison.OrdinalIgnoreCase))
            return false;
        if (!uri.Host.Equals("github.com", StringComparison.OrdinalIgnoreCase))
            return false;
        var prefix = "/" + UpdateSource.Owner + "/" + UpdateSource.Repo + "/releases/download/";
        return uri.AbsolutePath.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)
            && uri.AbsolutePath.EndsWith("/" + UpdateSource.AssetName, StringComparison.OrdinalIgnoreCase);
    }

    public static bool IsAllowedHost(Uri uri)
    {
        if (!string.Equals(uri.Scheme, "https", StringComparison.OrdinalIgnoreCase))
            return false;
        return uri.Host.Equals("github.com", StringComparison.OrdinalIgnoreCase)
            || uri.Host.Equals("api.github.com", StringComparison.OrdinalIgnoreCase)
            || uri.Host.Equals("objects.githubusercontent.com", StringComparison.OrdinalIgnoreCase)
            || uri.Host.Equals("release-assets.githubusercontent.com", StringComparison.OrdinalIgnoreCase);
    }

    public static ReleaseInfo? Parse(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        var tag = root.TryGetProperty("tag_name", out var tagName) ? tagName.GetString() ?? "" : "";
        var version = tag.Trim().TrimStart('v', 'V');
        if (!TryVersion(version, out _))
            return null;
        var notes = root.TryGetProperty("body", out var body) && body.ValueKind == JsonValueKind.String
            ? VisibleNotes(body.GetString() ?? "")
            : "";
        var page = root.TryGetProperty("html_url", out var html) ? html.GetString() ?? "" : "";
        var assetUrl = "";
        var sha = "";
        if (root.TryGetProperty("assets", out var assets))
        {
            foreach (var asset in assets.EnumerateArray())
            {
                var name = asset.TryGetProperty("name", out var assetName) ? assetName.GetString() : null;
                if (!string.Equals(name, UpdateSource.AssetName, StringComparison.OrdinalIgnoreCase))
                    continue;
                assetUrl = asset.TryGetProperty("browser_download_url", out var url) ? url.GetString() ?? "" : "";
                sha = Digest(asset);
                break;
            }
        }

        return new ReleaseInfo
        {
            Version = version,
            Notes = notes,
            Page = page,
            AssetUrl = assetUrl,
            Sha256 = sha,
        };
    }

    public static string VisibleNotes(string notes)
    {
        if (string.IsNullOrEmpty(notes))
            return "";
        return VerifyNotes.Replace(notes, "").Trim();
    }

    private static readonly Regex VerifyNotes = new(
        @"<!--\s*verify\s*-->.*?<!--\s*/verify\s*-->",
        RegexOptions.CultureInvariant | RegexOptions.Singleline | RegexOptions.Compiled);

    public static string ExtractChecked(string zipPath, string dest)
    {
        if (Directory.Exists(dest))
            Directory.Delete(dest, recursive: true);
        Directory.CreateDirectory(dest);
        var root = Path.GetFullPath(dest) + Path.DirectorySeparatorChar;
        using var zip = ZipFile.OpenRead(zipPath);
        foreach (var entry in zip.Entries)
        {
            if (entry.FullName.Contains("..", StringComparison.Ordinal) || Path.IsPathRooted(entry.FullName))
                throw new InvalidOperationException("The release zip has a path outside its folder.");
            var full = Path.GetFullPath(Path.Combine(dest, entry.FullName));
            if (!full.StartsWith(root, StringComparison.OrdinalIgnoreCase) && !full.Equals(Path.GetFullPath(dest), StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("The release zip has a path outside its folder.");
            if (string.IsNullOrEmpty(entry.Name))
            {
                Directory.CreateDirectory(full);
                continue;
            }

            Directory.CreateDirectory(Path.GetDirectoryName(full)!);
            entry.ExtractToFile(full, overwrite: true);
        }

        var exe = Directory.GetFiles(dest, "RipClipShip.exe", SearchOption.AllDirectories).FirstOrDefault();
        if (exe == null)
            throw new InvalidOperationException("The release zip does not contain RipClipShip.exe.");
        return Path.GetDirectoryName(exe)!;
    }

    private static string Digest(JsonElement asset)
    {
        if (!asset.TryGetProperty("digest", out var digest) || digest.ValueKind != JsonValueKind.String)
            return "";
        var text = digest.GetString() ?? "";
        const string prefix = "sha256:";
        return text.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) ? text[prefix.Length..] : "";
    }

    private static bool TryVersion(string text, out Version version)
    {
        version = new Version(0, 0);
        if (string.IsNullOrWhiteSpace(text))
            return false;
        var clean = text.Trim().TrimStart('v', 'V');
        var dash = clean.IndexOf('-');
        if (dash >= 0)
            clean = clean[..dash];
        return Version.TryParse(clean, out version!);
    }
}

public readonly record struct DownloadProgress(long Received, long? Total, double BytesPerSecond)
{
    public double Fraction => Total is > 0 ? Math.Clamp((double)Received / Total.Value, 0, 1) : 0;

    public string Text
    {
        get
        {
            var speed = BytesPerSecond >= 1024 * 1024
                ? Bitrate.FormatMegabytes((long)BytesPerSecond) + "/s"
                : (BytesPerSecond / 1024d).ToString("0") + " KB/s";
            var got = Bitrate.FormatMegabytes(Received);
            if (Total is not > 0)
                return got + " · " + speed;
            var pct = (int)Math.Clamp(Received * 100 / Total.Value, 0, 100);
            return got + " of " + Bitrate.FormatMegabytes(Total.Value) + " (" + pct + "%) · " + speed;
        }
    }
}

public static class UpdateClient
{
    public const long MaxBytes = 300L * 1024 * 1024;

    public static async Task<ReleaseInfo?> Latest(CancellationToken cancel)
    {
        using var http = NewClient(allowRedirect: false);
        using var response = await Send(http, HttpMethod.Get, UpdateSource.LatestUrl, cancel);
        if (response.StatusCode == HttpStatusCode.NotFound)
            return null;
        if (!response.IsSuccessStatusCode)
            throw new InvalidOperationException("GitHub returned " + (int)response.StatusCode + ".");
        var json = await response.Content.ReadAsStringAsync(cancel);
        return UpdateCheck.Parse(json);
    }

    public static async Task Install(ReleaseInfo release, Action<string> status, Action<DownloadProgress>? progress, CancellationToken cancel)
    {
        if (!UpdateCheck.IsReleaseAsset(release.AssetUrl))
            throw new InvalidOperationException("The download link is not this repo's GitHub release.");
        if (release.Sha256.Length != 64)
            throw new InvalidOperationException("This release has no SHA-256. It was not installed.");

        status("Downloading " + release.Version + "...");
        var zip = Path.Combine(Path.GetTempPath(), "RipClipShip-" + release.Version + ".zip");
        await Download(release.AssetUrl, zip, progress, cancel);
        status("Checking the download...");
        var hash = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(zip)));
        if (!hash.Equals(release.Sha256, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("The download hash does not match the release.");

        status("Checking the files...");
        var staging = UpdateCheck.ExtractChecked(zip, Path.Combine(Path.GetTempPath(), "RipClipShip-stage"));
        var install = AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var probe = Path.Combine(install, ".update-write-test");
        try
        {
            File.WriteAllText(probe, "ok");
            File.Delete(probe);
        }
        catch (Exception ex)
        {
            throw new InvalidOperationException("Can't write the app folder. Move it somewhere your account can write, then try again. " + ex.Message);
        }

        status("The app will close and reopen.");
        var script = Path.Combine(Path.GetTempPath(), "RipClipShip-apply.cmd");
        var exe = Path.Combine(install, "RipClipShip.exe");
        var pid = Environment.ProcessId;
        File.WriteAllText(script, ApplyScript(pid, staging, install, exe));
        Process.Start(new ProcessStartInfo
        {
            FileName = "cmd.exe",
            Arguments = "/c \"" + script + "\"",
            CreateNoWindow = true,
            UseShellExecute = false,
            WindowStyle = ProcessWindowStyle.Hidden,
        });
    }

    public static string ApplyScript(int pid, string staging, string install, string exe)
    {
        return "@echo off\r\n"
            + "setlocal\r\n"
            + "set /a N=0\r\n"
            + ":wait\r\n"
            + "set /a N+=1\r\n"
            + "if %N% GTR 40 exit /b 1\r\n"
            + "tasklist /FI \"PID eq " + pid + "\" 2>nul | find \"" + pid + "\" >nul\r\n"
            + "if not errorlevel 1 (\r\n"
            + "  ping 127.0.0.1 -n 2 >nul\r\n"
            + "  goto wait\r\n"
            + ")\r\n"
            + "robocopy \"" + staging + "\" \"" + install + "\" /MIR /NFL /NDL /NJH /NJS /nc /ns /np\r\n"
            + "if errorlevel 8 (\r\n"
            + "  echo Update failed. The app was not restarted.> \"%TEMP%\\RipClipShip-update.log\"\r\n"
            + "  exit /b 1\r\n"
            + ")\r\n"
            + "start \"\" \"" + exe + "\"\r\n";
    }

    private static async Task Download(string url, string dest, Action<DownloadProgress>? progress, CancellationToken cancel)
    {
        using var http = NewClient(allowRedirect: false);
        using var response = await Send(http, HttpMethod.Get, url, cancel);
        if (!response.IsSuccessStatusCode)
            throw new InvalidOperationException("The download returned " + (int)response.StatusCode + ".");
        var length = response.Content.Headers.ContentLength;
        if (length is > MaxBytes)
            throw new InvalidOperationException("The release is larger than expected.");
        await using var input = await response.Content.ReadAsStreamAsync(cancel);
        await using var output = File.Create(dest);
        var buffer = new byte[81920];
        long total = 0;
        var clock = System.Diagnostics.Stopwatch.StartNew();
        long markedBytes = 0;
        long markedMs = 0;
        double speed = 0;
        while (true)
        {
            var read = await input.ReadAsync(buffer, cancel);
            if (read == 0)
                break;
            total += read;
            if (total > MaxBytes)
                throw new InvalidOperationException("The release is larger than expected.");
            await output.WriteAsync(buffer.AsMemory(0, read), cancel);
            var elapsed = clock.ElapsedMilliseconds;
            if (progress != null && elapsed - markedMs >= 200)
            {
                var dt = (elapsed - markedMs) / 1000d;
                if (dt > 0)
                    speed = (total - markedBytes) / dt;
                markedBytes = total;
                markedMs = elapsed;
                progress(new DownloadProgress(total, length, speed));
            }
        }

        progress?.Invoke(new DownloadProgress(total, length, speed));
    }

    private static async Task<HttpResponseMessage> Send(HttpClient http, HttpMethod method, string url, CancellationToken cancel)
    {
        var current = url;
        for (var hop = 0; hop < 5; hop++)
        {
            if (!Uri.TryCreate(current, UriKind.Absolute, out var uri) || !UpdateCheck.IsAllowedHost(uri))
                throw new InvalidOperationException("The update link left GitHub.");
            using var request = new HttpRequestMessage(method, uri);
            var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancel);
            if ((int)response.StatusCode is < 300 or >= 400)
                return response;
            var next = response.Headers.Location;
            response.Dispose();
            if (next == null)
                throw new InvalidOperationException("GitHub redirected without a link.");
            current = next.IsAbsoluteUri ? next.ToString() : new Uri(uri, next).ToString();
        }

        throw new InvalidOperationException("GitHub redirected too many times.");
    }

    private static HttpClient NewClient(bool allowRedirect)
    {
        var handler = new HttpClientHandler { AllowAutoRedirect = allowRedirect };
        var http = new HttpClient(handler) { Timeout = TimeSpan.FromMinutes(10) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("RipClipShip/" + StackInfo.Version);
        http.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
        http.DefaultRequestHeaders.Add("X-GitHub-Api-Version", "2022-11-28");
        return http;
    }
}
