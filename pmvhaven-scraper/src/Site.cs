using System.Globalization;
using System.Net;
using System.Numerics;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace PmvHavenScraper;

/// <summary>PMVHaven didn't answer, refused, or answered something unreadable.</summary>
public sealed class SiteUnavailableException(string message, Exception? inner = null) : Exception(message, inner);

public sealed record SiteVideo(string Id, string? Title, string? Date, string? Details, string? Image, string? Uploader,
    IReadOnlyList<string> Performers, IReadOnlyList<string> Tags, string? Phash)
{
    public string Url => Site.VideoPrefix + Id;
}

/// <summary>
/// Reads the site's JSON. There is no published schema, so a missing or odd field is skipped and never fails the rest.
/// </summary>
public static class SiteJson
{
    /// <summary>One video: { data: { … } }.</summary>
    public static SiteVideo? Video(JsonNode? node) => node is JsonObject root ? Read(root["data"] as JsonObject) : null;

    /// <summary>A search or a hash lookup: { videos: [ … ] }.</summary>
    public static IReadOnlyList<SiteVideo> Videos(JsonNode? node)
    {
        var list = node is not JsonObject root ? null : root["videos"] as JsonArray ?? root["data"] as JsonArray ?? (root["data"] as JsonObject)?["videos"] as JsonArray;
        return list is null ? [] : [.. list.Select(item => Read(item as JsonObject)).OfType<SiteVideo>()];
    }

    private static SiteVideo? Read(JsonObject? video)
    {
        if (video is null || Text(video["_id"]) is not { } id || Site.VideoId(Site.VideoPrefix + id) != id)
            return null;
        return new SiteVideo(id, Text(video["title"]), Date(video["uploadDate"]), Text(video["description"]), Image(video["thumbnailUrl"]),
            Text(video["uploaderUsername"]), Names(video["starsTags"]), Names(video["tags"]), Text(video["phash"]));
    }

    private static IReadOnlyList<string> Names(JsonNode? node) => node is JsonArray array
        ? [.. array.Select(item => Text(item is JsonObject named ? named["name"] : item)).OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase)]
        : [];

    private static string? Image(JsonNode? node)
        => Text(node) is { } text && Uri.TryCreate(new Uri(Site.DefaultAddress), text, out var uri) && uri.Scheme is "http" or "https" ? uri.AbsoluteUri : null;

    /// <summary>2026-08-19T02:01:04.442Z → 2026-08-19.</summary>
    private static string? Date(JsonNode? node)
        => Text(node) is { Length: >= 10 } text && DateOnly.TryParseExact(text[..10], "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out _)
            ? text[..10] : null;

    private static string? Text(JsonNode? node)
        => node is JsonValue value && value.GetValueKind() == JsonValueKind.String && value.GetValue<string>().Trim() is { Length: > 0 } text ? text : null;
}

/// <summary>Asks PMVHaven's API, with a short pause between requests: Cove opens every result of a title search, several at once.</summary>
public sealed partial class Site(HttpMessageHandler? handler = null, TimeSpan? pause = null, TimeSpan? backoff = null, string? address = null)
{
    public const string DefaultAddress = "https://pmvhaven.com";
    public const string VideoPrefix = "https://pmvhaven.com/video/";
    /// <summary>How many bits two perceptual hashes may differ in, as in the Stash scraper.</summary>
    public const int HashDistance = 8;
    private const int Attempts = 3;

    private readonly HttpClient _http = new(handler ?? new SocketsHttpHandler { AutomaticDecompression = DecompressionMethods.All })
    {
        Timeout = TimeSpan.FromSeconds(30),
        DefaultRequestHeaders = { { "User-Agent", "cove-scraper/v1" }, { "Accept", "application/json" } },
    };
    private readonly TimeSpan _pause = pause ?? TimeSpan.FromMilliseconds(300);
    private readonly TimeSpan _backoff = backoff ?? TimeSpan.FromSeconds(3);
    private readonly string _address = (string.IsNullOrWhiteSpace(address) ? DefaultAddress : address).TrimEnd('/');
    private readonly SemaphoreSlim _turn = new(1, 1);
    private DateTime _next = DateTime.MinValue;

    /// <summary>The video's id in one of the site's addresses (/video/ID or /video/some-title_ID), or null.</summary>
    public static string? VideoId(string? url)
    {
        if (!Uri.TryCreate(url?.Trim(), UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https")
            || uri.Host.ToLowerInvariant() is not ("pmvhaven.com" or "www.pmvhaven.com")
            || !uri.AbsolutePath.StartsWith("/video/", StringComparison.OrdinalIgnoreCase))
            return null;
        var match = IdPattern().Match(uri.AbsolutePath);
        return match.Success ? match.Value.ToLowerInvariant() : null;
    }

    // The last one, because a title can hold hex digits too.
    [GeneratedRegex("(?<![0-9a-f])[0-9a-f]{24}(?![0-9a-f])", RegexOptions.IgnoreCase | RegexOptions.RightToLeft | RegexOptions.CultureInvariant)]
    private static partial Regex IdPattern();

    public async Task<SiteVideo?> VideoAsync(string id, CancellationToken ct)
        => SiteJson.Video(await AskAsync("/api/videos/" + Uri.EscapeDataString(id), ct));

    public async Task<IReadOnlyList<SiteVideo>> SearchAsync(string text, CancellationToken ct)
        => SiteJson.Videos(await AskAsync($"/api/videos/search?q={Uri.EscapeDataString(text)}&limit=20&page=1", ct));

    /// <summary>The video that looks most like the one with this perceptual hash, or null.</summary>
    public async Task<SiteVideo?> FindByHashAsync(string phash, CancellationToken ct)
        => Hash(phash) is { } own
            ? SiteJson.Videos(await AskAsync($"/api/videos/phash?hash={own:x16}&distance={HashDistance}", ct))
                .MinBy(video => Hash(video.Phash) is { } other ? BitOperations.PopCount(own ^ other) : HashDistance)
            : null;

    private static ulong? Hash(string? text)
        => ulong.TryParse(text?.Trim(), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var hash) ? hash : null;

    /// <summary>The answer, or null when the site doesn't have it.</summary>
    private async Task<JsonNode?> AskAsync(string path, CancellationToken ct)
    {
        await _turn.WaitAsync(ct);
        try
        {
            for (var attempt = 1; ; attempt++)
            {
                if (_next - DateTime.UtcNow is { Ticks: > 0 } wait)
                    await Task.Delay(wait, ct);
                try
                {
                    using var response = await _http.GetAsync(_address + path, ct);
                    if (response.StatusCode == HttpStatusCode.NotFound)
                        return null;
                    if (response.StatusCode == HttpStatusCode.TooManyRequests && attempt < Attempts)
                    {
                        _next = DateTime.UtcNow + _backoff * attempt;
                        continue;
                    }
                    if (!response.IsSuccessStatusCode)
                        throw new SiteUnavailableException($"PMVHaven answered with an error ({(int)response.StatusCode}).");
                    return JsonNode.Parse(await response.Content.ReadAsStringAsync(ct));
                }
                catch (JsonException ex)
                {
                    throw new SiteUnavailableException("PMVHaven answered with something other than data.", ex);
                }
                catch (Exception ex) when (ex is HttpRequestException || ex is OperationCanceledException && !ct.IsCancellationRequested)
                {
                    if (attempt >= Attempts)
                        throw new SiteUnavailableException("PMVHaven can't be reached.", ex);
                }
                finally
                {
                    if (DateTime.UtcNow + _pause is var next && next > _next)
                        _next = next;
                }
            }
        }
        finally
        {
            _turn.Release();
        }
    }
}
