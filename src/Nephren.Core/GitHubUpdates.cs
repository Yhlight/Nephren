using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;

namespace Nephren.Core;

public sealed record UpdateRelease(string Version, string Notes, Uri Page, Uri Download, string Sha256, long Bytes);

public sealed class GitHubUpdates(HttpClient client, string? cacheDirectory = null, Func<DateTimeOffset>? now = null)
{
    private readonly UpdateChecker checker = new(client, cacheDirectory, now);
    public const string ReleasesPage = "https://github.com/Yhlight/Nephren/releases";
    public const long MaxDownloadBytes = 256L * 1024 * 1024;
    public async Task<UpdateRelease?> CheckAsync(string currentVersion, bool includePrerelease, CancellationToken cancellation = default)
    {
        var result = await CheckDetailedAsync(currentVersion, includePrerelease, false, cancellation);
        if (result.Problem is not null && !result.FromCache) throw new IOException(result.Problem);
        return result.Release;
    }
    public Task<UpdateCheckResult> CheckDetailedAsync(string currentVersion, bool includePrerelease, bool manual = false, CancellationToken cancellation = default) =>
        checker.CheckAsync(currentVersion, includePrerelease, manual, cancellation);
    public static UpdateRelease? SelectRelease(ReadOnlyMemory<byte> json, string currentVersion, bool includePrerelease)
    {
        var current = ReleaseVersion.Parse(currentVersion);
        using var document = JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = 32 });
        if (document.RootElement.ValueKind != JsonValueKind.Array) throw new InvalidDataException("版本列表格式无效。");
        UpdateRelease? best = null; ReleaseVersion bestVersion = current;
        foreach (var release in document.RootElement.EnumerateArray())
        {
            try
            {
                string tag = release.GetProperty("tag_name").GetString()!;
                var version = ReleaseVersion.Parse(tag);
                if (release.GetProperty("draft").GetBoolean() || !includePrerelease && (release.GetProperty("prerelease").GetBoolean() || version.Prerelease.Length > 0) || version.CompareTo(bestVersion) <= 0) continue;
                string filename = $"Nephren-{version}-win-x64.zip";
                foreach (var asset in release.GetProperty("assets").EnumerateArray())
                {
                    if (asset.GetProperty("name").GetString() != filename || asset.GetProperty("state").GetString() != "uploaded") continue;
                    string hash = asset.GetProperty("digest").GetString() ?? "";
                    long size = asset.GetProperty("size").GetInt64();
                    if (!hash.StartsWith("sha256:", StringComparison.Ordinal) || !UpdatePackage.IsHash(hash[7..]) || size is <= 0 or > MaxDownloadBytes) continue;
                    var download = new Uri(asset.GetProperty("browser_download_url").GetString()!);
                    string expected = $"{ReleasesPage}/download/{Uri.EscapeDataString(tag)}/{filename}";
                    if (download.AbsoluteUri != expected) continue;
                    string notes = release.TryGetProperty("body", out var body) ? body.GetString() ?? "" : "";
                    best = new(version.ToString(), notes.Length > 30000 ? notes[..30000] : notes, new Uri($"{ReleasesPage}/tag/{Uri.EscapeDataString(tag)}"), download, hash[7..].ToUpperInvariant(), size);
                    bestVersion = version; break;
                }
            }
            catch (Exception error) when (error is InvalidDataException or KeyNotFoundException or InvalidOperationException or FormatException or ArgumentException) { }
        }
        return best;
    }
    public async Task DownloadAsync(UpdateRelease release, string destination, IProgress<int>? progress = null, CancellationToken cancellation = default)
    {
        if (release.Bytes is <= 0 or > MaxDownloadBytes || !UpdatePackage.IsHash(release.Sha256) || release.Download.Scheme != "https" || release.Download.Host != "github.com" ||
            !release.Download.AbsolutePath.StartsWith("/Yhlight/Nephren/releases/download/", StringComparison.Ordinal)) throw new InvalidDataException("更新下载信息无效。");
        using var request = new HttpRequestMessage(HttpMethod.Get, release.Download);
        request.Headers.UserAgent.ParseAdd("Nephren-Updater/1.0");
        using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellation);
        response.EnsureSuccessStatusCode();
        if (response.Content.Headers.ContentLength is { } length && length != release.Bytes) throw new InvalidDataException("更新包大小不匹配。");
        bool created = false;
        try
        {
            await using var target = new FileStream(destination, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, true); created = true;
            await using var source = await response.Content.ReadAsStreamAsync(cancellation);
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            byte[] buffer = new byte[81920]; long total = 0; int read;
            while ((read = await source.ReadAsync(buffer, cancellation)) > 0)
            {
                total += read; if (total > release.Bytes) throw new InvalidDataException("更新包超出声明大小。");
                hash.AppendData(buffer, 0, read); await target.WriteAsync(buffer.AsMemory(0, read), cancellation); progress?.Report((int)(total * 100 / release.Bytes));
            }
            if (total != release.Bytes || !Convert.ToHexString(hash.GetHashAndReset()).Equals(release.Sha256, StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("更新包校验失败，请重新下载。");
        }
        catch { if (created) File.Delete(destination); throw; }
    }
    internal static async Task<byte[]> ReadBounded(HttpContent content, int limit, CancellationToken cancellation)
    {
        await using var source = await content.ReadAsStreamAsync(cancellation); using var target = new MemoryStream();
        byte[] buffer = new byte[8192]; int read;
        while ((read = await source.ReadAsync(buffer, cancellation)) > 0)
        { if (target.Length + read > limit) throw new InvalidDataException("版本信息过大。"); target.Write(buffer, 0, read); }
        return target.ToArray();
    }
}
