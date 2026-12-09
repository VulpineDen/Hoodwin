using System.Net;
using System.Net.Http;
using System.Text.Json;

internal sealed record ReleaseResult(string MessageKey, Version? Available = null)
{
    internal string Text => Available == null ? UiLanguage.Get(MessageKey) : UiLanguage.Format(MessageKey, Available);
    internal Uri? Page => Available == null ? null : new($"https://github.com/{ReleaseUpdates.Repository}/releases/tag/v{Available}");
}

// The launcher owns this object on the UI thread. Manual and scheduled checks share one request.
internal sealed class ReleaseUpdates
{
    internal const string Repository = "VulpineDen/Hoodwin";
    static readonly Uri Latest = new($"https://api.github.com/repos/{Repository}/releases/latest");
    static readonly TimeSpan Interval = TimeSpan.FromDays(1);
    static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(15);
    static readonly TimeSpan DefaultRateLimitDelay = TimeSpan.FromMinutes(1);
    const int MaxMetadataBytes = 2 * 1024 * 1024;
    static readonly HttpClient Client = new(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false })
        { Timeout = RequestTimeout, MaxResponseContentBufferSize = MaxMetadataBytes };
    static readonly JsonSerializerOptions Metadata = new() { PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower };
    sealed record Asset(string? Name, string? State, long Size);
    sealed record Release(string? TagName, bool? Draft, bool? Prerelease, Asset?[]? Assets);
    sealed record Cache(DateTimeOffset LastAttempt, DateTimeOffset RetryAfter, string? OfferedVersion);

    readonly string cacheFile;
    readonly Version running;
    readonly HttpClient client;
    Cache cache = new(default, default, null);
    Task<ReleaseResult>? pending;
    internal ReleaseResult Result { get; private set; } = new("UpdateNotPublished");

    internal ReleaseUpdates(string profileDirectory, HttpClient? client = null)
    {
        this.client = client ?? Client;
        var assembly = typeof(ReleaseUpdates).Assembly.GetName().Version!;
        running = new(assembly.Major, assembly.Minor, assembly.Build);
        cacheFile = Path.Combine(profileDirectory, "release-check.json");
        try { cache = JsonSerializer.Deserialize<Cache>(File.ReadAllText(cacheFile)) ?? cache; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { }
        if (ParseVersion(cache.OfferedVersion) is { } offered && offered > running)
            Result = new("UpdateAvailable", offered);
    }

    internal bool AutomaticCheckDue
    {
        get
        {
            var now = DateTimeOffset.UtcNow;
            return pending is not { IsCompleted: false } && now >= cache.RetryAfter &&
                (now < cache.LastAttempt || now - cache.LastAttempt >= Interval);
        }
    }

    internal Task<ReleaseResult> CheckAsync(CancellationToken token)
    {
        if (pending is { IsCompleted: false }) return pending;
        if (DateTimeOffset.UtcNow < cache.RetryAfter) return Task.FromResult(new ReleaseResult("UpdateRateLimited"));
        return pending = FetchAsync(token);
    }

    async Task<ReleaseResult> FetchAsync(CancellationToken token)
    {
        cache = cache with { LastAttempt = DateTimeOffset.UtcNow, RetryAfter = default };
        Save();
        ReleaseResult result;
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, Latest);
            request.Headers.UserAgent.ParseAdd($"Hoodwin/{running}");
            request.Headers.Accept.ParseAdd("application/vnd.github+json");
            using var response = await client.SendAsync(request, token);
            if (response.StatusCode == HttpStatusCode.NotFound) result = new("UpdateNotPublished");
            else if (response.StatusCode == HttpStatusCode.TooManyRequests || response.StatusCode == HttpStatusCode.Forbidden &&
                (response.Headers.RetryAfter != null || response.Headers.TryGetValues("X-RateLimit-Remaining", out var remaining) && remaining.Contains("0")))
            {
                var now = DateTimeOffset.UtcNow;
                var retry = response.Headers.RetryAfter?.Date ?? now + (response.Headers.RetryAfter?.Delta ?? DefaultRateLimitDelay);
                if (response.Headers.TryGetValues("X-RateLimit-Reset", out var reset) &&
                    long.TryParse(reset.FirstOrDefault(), out long seconds) && seconds >= 0 &&
                    seconds <= DateTimeOffset.MaxValue.ToUnixTimeSeconds())
                {
                    var resetAt = DateTimeOffset.FromUnixTimeSeconds(seconds);
                    if (resetAt > retry) retry = resetAt;
                }
                cache = cache with { RetryAfter = retry };
                result = new("UpdateRateLimited");
            }
            else
            {
                response.EnsureSuccessStatusCode();
                var release = JsonSerializer.Deserialize<Release>(await response.Content.ReadAsByteArrayAsync(token), Metadata);
                result = Select(release);
            }
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested) { result = new("UpdateCheckFailed"); }
        catch (Exception ex) when (ex is HttpRequestException or IOException or JsonException) { result = new("UpdateCheckFailed"); }
        token.ThrowIfCancellationRequested();
        Result = result;
        cache = cache with { OfferedVersion = result.Available?.ToString() };
        Save();
        return result;
    }

    static Version? ParseVersion(string? text) =>
        Version.TryParse(text, out var version) && version.Major <= ushort.MaxValue && version.Minor <= ushort.MaxValue &&
        version.Build is >= 0 and <= ushort.MaxValue && version.Revision < 0 &&
        version.ToString() == text ? version : null;

    ReleaseResult Select(Release? release)
    {
        if (release is not { Draft: false, Prerelease: false, TagName: { } tag } ||
            !tag.StartsWith('v') || ParseVersion(tag[1..]) is not { } latest)
            return new("UpdateUnsuitable");
        if (latest <= running) return new("UpdateCurrent");
        string setup = $"Hoodwin-{latest}-win-x64-setup.exe";
        if (release.Assets?.Count(asset => asset?.Name == setup) != 1 ||
            !release.Assets.Any(asset => asset is { State: "uploaded", Size: > 0 } && asset.Name == setup))
            return new("UpdateUnsuitable");
        return new("UpdateAvailable", latest);
    }

    void Save()
    {
        try
        {
            File.WriteAllText(cacheFile + ".tmp", JsonSerializer.Serialize(cache));
            WindowsFileReplacement.Commit(cacheFile);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* Keep the schedule in memory. */ }
    }
}
