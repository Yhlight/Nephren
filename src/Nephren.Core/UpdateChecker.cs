using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Nephren.Core;

public sealed record UpdateCheckResult(UpdateRelease? Release, DateTimeOffset CheckedAt, bool FromCache, DateTimeOffset? RetryAt = null, string? Problem = null);

public static class UpdateFeed
{
    public const string Address = "https://raw.githubusercontent.com/Yhlight/Nephren/updates/win-x64.json";
    public static byte[] ReadReleases(ReadOnlyMemory<byte> bytes)
    {
        using var document = JsonDocument.Parse(bytes, new JsonDocumentOptions { MaxDepth = 32 });
        var root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("schemaVersion", out var schema) || !schema.TryGetInt32(out int version) || version != 1 ||
            !root.TryGetProperty("generatedUtc", out var generated) || !generated.TryGetDateTimeOffset(out _) || !root.TryGetProperty("releases", out var releases) || releases.ValueKind != JsonValueKind.Array)
            throw new InvalidDataException("更新索引格式无效。");
        return Encoding.UTF8.GetBytes(releases.GetRawText());
    }
    public static byte[] Build(ReadOnlyMemory<byte> releases, DateTimeOffset generatedUtc)
    {
        var selected = new[] { GitHubUpdates.SelectRelease(releases, "0.0.0-0", false), GitHubUpdates.SelectRelease(releases, "0.0.0-0", true) }
            .OfType<UpdateRelease>().DistinctBy(item => item.Version).ToArray();
        var entries = new JsonArray();
        using var source = JsonDocument.Parse(releases);
        foreach (var release in selected)
        {
            string tag = Uri.UnescapeDataString(release.Page.Segments[^1]);
            bool prerelease = source.RootElement.EnumerateArray().Any(item => item.TryGetProperty("tag_name", out var name) && name.GetString() == tag && item.GetProperty("prerelease").GetBoolean());
            entries.Add(new JsonObject { ["tag_name"] = tag, ["draft"] = false, ["prerelease"] = prerelease, ["body"] = release.Notes,
                ["assets"] = new JsonArray(new JsonObject { ["name"] = $"Nephren-{release.Version}-win-x64.zip", ["state"] = "uploaded", ["size"] = release.Bytes,
                    ["digest"] = "sha256:" + release.Sha256.ToLowerInvariant(), ["browser_download_url"] = release.Download.AbsoluteUri }) });
        }
        return Encoding.UTF8.GetBytes(new JsonObject { ["schemaVersion"] = 1, ["generatedUtc"] = generatedUtc.ToUniversalTime().ToString("O"), ["releases"] = entries }.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
    }
}

internal sealed class UpdateChecker
{
    private const string Api = "https://api.github.com/repos/Yhlight/Nephren/releases?per_page=100";
    private sealed record SourceCache(string? Data = null, string? ETag = null, DateTimeOffset? Success = null, DateTimeOffset? Attempt = null, DateTimeOffset? Retry = null);
    private sealed record Cache(Dictionary<string, SourceCache> Sources, string? Problem = null);
    private readonly HttpClient client;
    private readonly string? path;
    private readonly Func<DateTimeOffset> now;
    private readonly SemaphoreSlim gate = new(1, 1);
    private Cache cache = new(new());
    internal UpdateChecker(HttpClient client, string? directory, Func<DateTimeOffset>? clock)
    {
        this.client = client; now = clock ?? (() => DateTimeOffset.UtcNow);
        if (directory is null) return;
        path = Path.Combine(Path.GetFullPath(directory), "update-check-v1.json");
        try
        {
            if (File.Exists(path) && new FileInfo(path).Length <= 5 * 1024 * 1024)
            {
                var loaded = JsonSerializer.Deserialize<Cache>(File.ReadAllText(path));
                if (loaded?.Sources is not null)
                    cache = loaded with { Sources = loaded.Sources.Where(pair => pair.Value is not null && pair.Key is UpdateFeed.Address or Api).ToDictionary(pair => pair.Key, pair => pair.Value) };
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException or ArgumentException) { }
    }
    internal async Task<UpdateCheckResult> CheckAsync(string currentVersion, bool includePrerelease, bool manual, CancellationToken cancellation)
    {
        _ = ReleaseVersion.Parse(currentVersion);
        await gate.WaitAsync(cancellation);
        try
        {
            var instant = now();
            var cached = Cached(currentVersion, includePrerelease);
            if (!manual && cached.FromCache && instant >= cached.CheckedAt && instant - cached.CheckedAt < TimeSpan.FromHours(6)) return cached;
            var attempted = cache.Sources.Values.MaxBy(value => value.Attempt)?.Attempt;
            if (attempted is { } recent && instant >= recent && instant - recent < TimeSpan.FromMinutes(1)) return Cached(currentVersion, includePrerelease, recent.AddMinutes(1));
            string? problem = null;
            foreach (string address in new[] { UpdateFeed.Address, Api })
            {
                var state = cache.Sources.GetValueOrDefault(address) ?? new();
                if (state.Retry > instant) { problem = "GitHub 请求额度暂时用完。"; continue; }
                state = state with { Attempt = instant }; cache.Sources[address] = state;
                try
                {
                    using var request = new HttpRequestMessage(HttpMethod.Get, address);
                    request.Headers.UserAgent.ParseAdd("Nephren-Updater/1.1");
                    if (address == Api) request.Headers.Accept.ParseAdd("application/vnd.github+json");
                    if (state.ETag is { } etag) request.Headers.TryAddWithoutValidation("If-None-Match", etag);
                    using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellation); timeout.CancelAfter(TimeSpan.FromSeconds(8));
                    using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
                    if (response.StatusCode == HttpStatusCode.NotModified && state.Data is not null)
                    {
                        _ = GitHubUpdates.SelectRelease(Encoding.UTF8.GetBytes(state.Data), currentVersion, includePrerelease);
                        cache.Sources[address] = state with { Success = instant, Retry = null }; cache = cache with { Problem = null }; Save();
                        return new(GitHubUpdates.SelectRelease(Encoding.UTF8.GetBytes(state.Data), currentVersion, includePrerelease), instant, false);
                    }
                    byte[] bytes = await GitHubUpdates.ReadBounded(response.Content, 2 * 1024 * 1024, timeout.Token);
                    bool limited = response.StatusCode == HttpStatusCode.TooManyRequests || response.StatusCode == HttpStatusCode.Forbidden &&
                        (response.Headers.TryGetValues("x-ratelimit-remaining", out var remaining) && remaining.Contains("0") || Encoding.UTF8.GetString(bytes).Contains("rate limit", StringComparison.OrdinalIgnoreCase));
                    if (limited)
                    {
                        var retry = instant.AddMinutes(1);
                        if (response.Headers.RetryAfter?.Delta is { } delta) retry = instant + delta;
                        if (response.Headers.RetryAfter?.Date is { } date && date > retry) retry = date;
                        if (response.Headers.TryGetValues("x-ratelimit-reset", out var reset) && long.TryParse(reset.FirstOrDefault(), out long epoch) && epoch is >= 0 and <= 253402300799)
                        { var resetAt = DateTimeOffset.FromUnixTimeSeconds(epoch); if (resetAt > retry) retry = resetAt; }
                        cache.Sources[address] = state with { Retry = retry > instant ? retry : instant.AddMinutes(1) };
                        problem = "GitHub 请求额度暂时用完。"; continue;
                    }
                    if (!response.IsSuccessStatusCode) { problem = $"更新服务器暂时不可用（{(int)response.StatusCode}）。"; continue; }
                    byte[] data = address == UpdateFeed.Address ? UpdateFeed.ReadReleases(bytes) : bytes;
                    var release = GitHubUpdates.SelectRelease(data, currentVersion, includePrerelease);
                    cache.Sources[address] = new(Encoding.UTF8.GetString(data), response.Headers.ETag?.ToString(), instant, instant);
                    cache = cache with { Problem = null }; Save(); return new(release, instant, false);
                }
                catch (OperationCanceledException) when (!cancellation.IsCancellationRequested) { problem = "连接更新服务器超时。"; }
                catch (Exception error) when (error is HttpRequestException or IOException or InvalidDataException or JsonException or InvalidOperationException or FormatException)
                { problem = "暂时无法读取更新信息，请稍后重试或打开下载页面。"; }
            }
            cancellation.ThrowIfCancellationRequested();
            cache = cache with { Problem = problem ?? "暂时无法获取更新信息。" }; Save();
            return Cached(currentVersion, includePrerelease);
        }
        finally { gate.Release(); }
    }
    private UpdateCheckResult Cached(string current, bool includePrerelease, DateTimeOffset? minimumRetry = null)
    {
        var retry = cache.Sources.Values.Where(value => value.Retry > now()).Select(value => value.Retry).Min();
        retry ??= minimumRetry;
        foreach (var state in cache.Sources.Values.Where(value => value.Data is not null && value.Success is not null).OrderByDescending(value => value.Success))
        {
            try { return new(GitHubUpdates.SelectRelease(Encoding.UTF8.GetBytes(state.Data!), current, includePrerelease), state.Success!.Value, true, retry, cache.Problem); }
            catch (Exception error) when (error is JsonException or InvalidDataException or InvalidOperationException) { }
        }
        return new(null, DateTimeOffset.MinValue, false, retry, cache.Problem ?? "暂时无法获取更新信息，请稍后重试。");
    }
    private void Save()
    {
        if (path is null) return;
        try { Directory.CreateDirectory(Path.GetDirectoryName(path)!); AtomicFile.WriteBytes(path, JsonSerializer.SerializeToUtf8Bytes(cache), overwrite: true); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
    }
}
