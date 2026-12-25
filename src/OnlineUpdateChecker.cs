using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace DTNetworkMonitor;

public sealed record OnlineUpdateInfo(
    string Version,
    string? FileName,
    string? DownloadUrl,
    string? ReleaseUrl,
    string? Sha256);

public static class OnlineUpdateChecker
{
    public const string ManifestUrl = "https://dennis-tech.com/software/visual-system-monitor/version.json";
    public const string DownloadPageUrl = "https://dennis-tech.com/software/visual-system-monitor/";
    public const string DirectDownloadUrl = "https://dennis-tech.com/software/visual-system-monitor/download.php";

    private const int MaxManifestBytes = 8192;
    private const int MaxRedirects = 5;

    private static readonly HttpClient ManifestClient = new(new HttpClientHandler
    {
        AllowAutoRedirect = false
    })
    {
        Timeout = TimeSpan.FromSeconds(8)
    };

    private static readonly Regex VersionPattern = new(
        @"^(0|[1-9]\d*)\.(0|[1-9]\d*)\.(0|[1-9]\d*)(?:-(beta))?$",
        RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);

    private static readonly Regex Sha256Pattern = new(
        @"^[0-9a-f]{64}$",
        RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);

    public static bool IsNewer(string latest, string current)
    {
        var a = VersionPattern.Match(latest.Trim());
        var b = VersionPattern.Match(current.Trim());
        if (!a.Success || !b.Success) return false;
        for (int i = 1; i <= 3; i++)
        {
            if (!int.TryParse(a.Groups[i].Value, out int av) || !int.TryParse(b.Groups[i].Value, out int bv))
                return false;
            if (av != bv) return av > bv;
        }
        return !a.Groups[4].Success && b.Groups[4].Success;
    }

    public static bool IsAllowedDownloadUri(Uri uri)
    {
        if (!uri.IsAbsoluteUri || !string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
            return false;

        if (string.Equals(uri.Host, "dennis-tech.com", StringComparison.OrdinalIgnoreCase))
            return uri.AbsolutePath.StartsWith("/software/visual-system-monitor/", StringComparison.OrdinalIgnoreCase);

        if (string.Equals(uri.Host, "github.com", StringComparison.OrdinalIgnoreCase))
            return uri.AbsolutePath.StartsWith("/pirolid/DT-System-Monitor/releases/", StringComparison.OrdinalIgnoreCase);

        return false;
    }

    private static bool IsAllowedRedirectUri(Uri uri)
    {
        if (IsAllowedDownloadUri(uri)) return true;
        if (!uri.IsAbsoluteUri || !string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
            return false;

        return uri.Host.EndsWith(".githubusercontent.com", StringComparison.OrdinalIgnoreCase);
    }

    public static Task<OnlineUpdateInfo?> CheckAsync(string currentVersion, CancellationToken cancellationToken = default) =>
        CheckAsync(ManifestClient, new Uri(ManifestUrl), currentVersion, cancellationToken);

    public static async Task<OnlineUpdateInfo?> CheckAsync(
        HttpClient http,
        Uri manifest,
        string currentVersion,
        CancellationToken cancellationToken = default)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, manifest);
        request.Headers.CacheControl = new CacheControlHeaderValue { NoCache = true, NoStore = true };
        using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        if (!response.IsSuccessStatusCode || response.Content.Headers.ContentLength > MaxManifestBytes)
            return null;

        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
        using var buffer = new MemoryStream();
        var chunk = new byte[1024];
        int count;
        while ((count = await stream.ReadAsync(chunk, cancellationToken)) > 0)
        {
            if (buffer.Length + count > MaxManifestBytes) return null;
            buffer.Write(chunk, 0, count);
        }

        using var document = JsonDocument.Parse(buffer.ToArray());
        var root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object ||
            !root.TryGetProperty("version", out var versionProp) ||
            versionProp.ValueKind != JsonValueKind.String)
            return null;

        string? latest = versionProp.GetString()?.Trim();
        if (string.IsNullOrEmpty(latest) || !IsNewer(latest, currentVersion))
            return null;

        string? fileName = ReadOptionalString(root, "file");
        string? downloadUrl = ReadAllowedUrl(root, "downloadUrl");
        string? releaseUrl = ReadAllowedUrl(root, "releaseUrl");
        string? sha256 = ReadOptionalString(root, "sha256");
        if (sha256 is not null && !Sha256Pattern.IsMatch(sha256))
            sha256 = null;

        return new OnlineUpdateInfo(latest, fileName, downloadUrl, releaseUrl, sha256?.ToLowerInvariant());
    }

    public static async Task<string> DownloadAsync(
        OnlineUpdateInfo info,
        string destinationFolder,
        IProgress<int>? progress = null,
        CancellationToken cancellationToken = default)
    {
        Directory.CreateDirectory(destinationFolder);

        Uri target = info.DownloadUrl is not null && Uri.TryCreate(info.DownloadUrl, UriKind.Absolute, out var parsed) && IsAllowedDownloadUri(parsed)
            ? parsed
            : new Uri(DirectDownloadUrl);

        string safeVersion = Regex.Replace(info.Version, @"[^0-9A-Za-z._-]", "");
        if (string.IsNullOrEmpty(safeVersion))
            throw new InvalidDataException("Invalid update version.");

        string baseName = $"Visual-System-Monitor-{safeVersion}-win-x64.zip";
        string finalPath = ResolveUniquePath(destinationFolder, baseName);
        string tempPath = finalPath + "." + Guid.NewGuid().ToString("N") + ".part";

        using var handler = new HttpClientHandler { AllowAutoRedirect = false };
        using var http = new HttpClient(handler) { Timeout = TimeSpan.FromMinutes(3) };

        try
        {
            using var response = await SendFollowingAllowedRedirectsAsync(http, target, cancellationToken);
            response.EnsureSuccessStatusCode();

            long? totalLength = response.Content.Headers.ContentLength;
            long totalRead = 0;
            int lastPercent = -1;

            await using (var remote = await response.Content.ReadAsStreamAsync(cancellationToken))
            await using (var local = new FileStream(tempPath, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, useAsync: true))
            using (var sha = SHA256.Create())
            {
                var buffer = new byte[81920];
                int read;
                while ((read = await remote.ReadAsync(buffer, cancellationToken)) > 0)
                {
                    await local.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
                    sha.TransformBlock(buffer, 0, read, null, 0);
                    totalRead += read;
                    if (totalLength is > 0)
                    {
                        int percent = (int)Math.Clamp(totalRead * 100 / totalLength.Value, 0, 100);
                        if (percent != lastPercent)
                        {
                            lastPercent = percent;
                            progress?.Report(percent);
                        }
                    }
                }
                sha.TransformFinalBlock([], 0, 0);

                if (info.Sha256 is not null)
                {
                    string actual = Convert.ToHexStringLower(sha.Hash!);
                    if (!string.Equals(actual, info.Sha256, StringComparison.OrdinalIgnoreCase))
                        throw new InvalidDataException("Downloaded update checksum did not match version.json.");
                }
            }

            File.Move(tempPath, finalPath, overwrite: false);
            progress?.Report(100);
            return finalPath;
        }
        catch
        {
            try { if (File.Exists(tempPath)) File.Delete(tempPath); } catch { }
            throw;
        }
    }

    private static async Task<HttpResponseMessage> SendFollowingAllowedRedirectsAsync(
        HttpClient http,
        Uri initialUri,
        CancellationToken cancellationToken)
    {
        var current = initialUri;
        for (int hops = 0; hops <= MaxRedirects; hops++)
        {
            if (hops == 0 && !IsAllowedDownloadUri(current))
                throw new InvalidOperationException("Update download URL is not allowed.");
            if (hops > 0 && !IsAllowedRedirectUri(current))
                throw new InvalidOperationException("Update redirect target is not allowed.");

            using var request = new HttpRequestMessage(HttpMethod.Get, current);
            request.Headers.UserAgent.ParseAdd("DT-Visual-System-Monitor/1.0");
            var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
            if (!IsRedirectStatus(response.StatusCode))
                return response;

            var location = response.Headers.Location;
            response.Dispose();
            if (location is null)
                throw new HttpRequestException("Redirect response did not include a Location header.");

            current = location.IsAbsoluteUri ? location : new Uri(current, location);
        }

        throw new HttpRequestException("Too many redirects while downloading update.");
    }

    private static bool IsRedirectStatus(HttpStatusCode code) =>
        code is HttpStatusCode.MovedPermanently
            or HttpStatusCode.Found
            or HttpStatusCode.SeeOther
            or HttpStatusCode.TemporaryRedirect
            or HttpStatusCode.PermanentRedirect;

    private static string ResolveUniquePath(string folder, string fileName)
    {
        string candidate = Path.Combine(folder, fileName);
        if (!File.Exists(candidate)) return candidate;

        string stem = Path.GetFileNameWithoutExtension(fileName);
        string ext = Path.GetExtension(fileName);
        for (int i = 2; i < 1000; i++)
        {
            string next = Path.Combine(folder, $"{stem} ({i}){ext}");
            if (!File.Exists(next)) return next;
        }
        return Path.Combine(folder, $"{stem}-{Guid.NewGuid():N}{ext}");
    }

    private static string? ReadOptionalString(JsonElement root, string name) =>
        root.TryGetProperty(name, out var prop) && prop.ValueKind == JsonValueKind.String
            ? prop.GetString()?.Trim()
            : null;

    private static string? ReadAllowedUrl(JsonElement root, string name)
    {
        var raw = ReadOptionalString(root, name);
        return raw is not null && Uri.TryCreate(raw, UriKind.Absolute, out var uri) && IsAllowedDownloadUri(uri)
            ? raw
            : null;
    }
}
