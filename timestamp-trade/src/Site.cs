using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace TimestampTrade;

/// <summary>timestamp.trade didn't answer, refused, or answered something unreadable.</summary>
public sealed class SiteUnavailableException(string message, Exception? inner = null) : Exception(message, inner);

public sealed record RemoteRef(string Endpoint, string Id);
public sealed record NamedRef(string Name, IReadOnlyList<RemoteRef> RemoteIds);
public sealed record SiteGroup(string Id, string Title, string? Description, DateOnly? Date, IReadOnlyList<string> Urls, int? SceneIndex);
public sealed record SiteImage(string Url, bool Cover);
public sealed record SiteGallery(string? Title, string? Description, DateOnly? Date, IReadOnlyList<string> Urls, IReadOnlyList<string> Md5s,
    IReadOnlyList<NamedRef> Performers, IReadOnlyList<string> Tags, NamedRef? Studio);
public sealed record SiteScene(string Id, string? Title, IReadOnlyList<Marker> Markers, IReadOnlyList<string> Urls, IReadOnlyList<SiteGroup> Groups,
    IReadOnlyList<SiteGallery> Galleries, IReadOnlyList<SiteImage> Images);

/// <summary>
/// Reads the site's JSON. There is no published schema and people send the data in, so a missing or odd field is
/// skipped and never fails the rest.
/// </summary>
public static class SiteJson
{
    public static SiteScene? Scene(JsonNode? node, string sceneId)
    {
        if (node is not JsonObject { Count: > 0 } data)
            return null;
        return new SiteScene(
            Text(data["scene_id"]) ?? sceneId,
            Text(data["title"]),
            [.. Items(data["markers"]).Select(ReadMarker).OfType<Marker>()],
            Urls(data["urls"]),
            [.. Items(data["movies"]).Select(movie => ReadGroup(movie, Text(data["scene_id"]) ?? sceneId)).OfType<SiteGroup>()],
            [.. Items(data["galleries"]).Select(ReadGallery)],
            [.. Items(data["images"]).Select(image => WebUrl(Text(image["url"])) is { } url ? new SiteImage(url, Text(image["type"]) == "cover") : null).OfType<SiteImage>()]);
    }

    public static IReadOnlyList<SiteGallery> Galleries(JsonNode? node) => [.. Items(node).Select(ReadGallery)];

    /// <summary>Times are in milliseconds.</summary>
    private static Marker? ReadMarker(JsonObject marker)
    {
        var name = Text(marker["name"]) ?? "";
        var tag = Text(marker["tag_name"]) ?? name;
        return Number(marker["start_time"]) is { } start && tag.Length > 0
            ? new Marker(start / 1000, Number(marker["end_time"]) / 1000, tag, name)
            : null;
    }

    private static SiteGroup? ReadGroup(JsonObject movie, string sceneId)
    {
        if (Text(movie["title"]) is not { } title || Text(movie["id"]) is not { } id)
            return null;
        var place = Items(movie["scenes"]).FirstOrDefault(scene => Text(scene["scene_id"]) == sceneId);
        return new SiteGroup(id, title, Text(movie["description"]), Date(movie["release_date"]), Urls(movie["urls"]),
            Number(place?["scene_index"]) is { } index and >= 0 and < 10_000 ? (int)index : null);
    }

    private static SiteGallery ReadGallery(JsonObject gallery) => new(
        Text(gallery["title"]), Text(gallery["description"]), Date(gallery["release_date"]), Urls(gallery["urls"]),
        [.. Items(gallery["files"]).Select(file => Text(file["md5"])?.ToLowerInvariant()).OfType<string>()],
        [.. Items(gallery["performers"]).Select(ReadNamed).OfType<NamedRef>()],
        [.. Items(gallery["tags"]).Select(tag => Text(tag["name"])).OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase)],
        gallery["studio"] is JsonObject studio ? ReadNamed(studio) : null);

    private static NamedRef? ReadNamed(JsonObject item) => Text(item["name"]) is { } name
        ? new NamedRef(name, [.. Items(item["stash_ids"])
            .Select(id => Text(id["endpoint"]) is { } endpoint && Text(id["stash_id"]) is { } value ? new RemoteRef(endpoint, value) : null).OfType<RemoteRef>()])
        : null;

    private static IEnumerable<JsonObject> Items(JsonNode? node) => node is JsonArray array ? array.OfType<JsonObject>() : [];

    /// <summary>Addresses come as plain strings or as { url }.</summary>
    private static IReadOnlyList<string> Urls(JsonNode? node) => node is JsonArray array
        ? [.. array.Select(item => WebUrl(Text(item is JsonObject o ? o["url"] : item))).OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase)]
        : [];

    private static string? WebUrl(string? text)
        => Uri.TryCreate(text, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https" ? text : null;

    public static string? Text(JsonNode? node)
    {
        var text = node is JsonValue value ? value.GetValueKind() switch
        {
            JsonValueKind.String => value.GetValue<string>(),
            JsonValueKind.Number => value.ToJsonString(),
            _ => null,
        } : null;
        return string.IsNullOrWhiteSpace(text) ? null : text.Trim();
    }

    private static double? Number(JsonNode? node)
        => double.TryParse(Text(node), NumberStyles.Float, CultureInfo.InvariantCulture, out var number) && double.IsFinite(number) ? number : null;

    /// <summary>Stash writes 0001-01-01 where there is no date.</summary>
    private static DateOnly? Date(JsonNode? node)
        => Text(node) is { Length: >= 10 } text && DateOnly.TryParseExact(text[..10], "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date) && date.Year > 1
            ? date : null;
}

/// <summary>Talks to timestamp.trade, one request at a time with a pause between them.</summary>
public sealed class Site(HttpMessageHandler? handler = null, TimeSpan? pause = null, string? address = null)
{
    public const string DefaultAddress = "https://timestamp.trade";
    public const string ScenePrefix = "https://timestamp.trade/scene/";
    public const string GroupPrefix = "https://timestamp.trade/movie/";
    private const long MaxImageBytes = 50L << 20;
    private const int Attempts = 3;

    private readonly HttpClient _http = new(handler ?? new SocketsHttpHandler { AutomaticDecompression = DecompressionMethods.All })
    {
        Timeout = TimeSpan.FromSeconds(60),
        DefaultRequestHeaders = { UserAgent = { new ProductInfoHeaderValue("Cove-TimestampTrade", "0.2") } },
    };
    private readonly TimeSpan _pause = pause ?? TimeSpan.FromSeconds(1);
    private readonly string _address = (string.IsNullOrWhiteSpace(address) ? DefaultAddress : address).TrimEnd('/');
    private readonly SemaphoreSlim _turn = new(1, 1);
    private DateTime _next = DateTime.MinValue;

    /// <summary>The site's scene id in one of its addresses, or null.</summary>
    public static string? SceneId(string url)
    {
        if (!url.StartsWith(ScenePrefix, StringComparison.OrdinalIgnoreCase))
            return null;
        var id = url[ScenePrefix.Length..].Split('/', '?', '#')[0];
        return id.Length > 0 ? id : null;
    }

    /// <summary>The site's scene for a StashDB (or other metadata server) id, or null when it has none.</summary>
    public async Task<string?> FindSceneAsync(string remoteId, CancellationToken ct)
        => await AskAsync(HttpMethod.Get, "/get-markers/" + Uri.EscapeDataString(remoteId), null, ct) is JsonObject found ? SiteJson.Text(found["scene_id"]) : null;

    public async Task<SiteScene?> SceneAsync(string sceneId, CancellationToken ct)
        => SiteJson.Scene(await AskAsync(HttpMethod.Get, "/json-scene/" + Uri.EscapeDataString(sceneId), null, ct), sceneId);

    public async Task<IReadOnlyList<SiteGallery>> GalleriesAsync(string md5, CancellationToken ct)
        => SiteJson.Galleries(await AskAsync(HttpMethod.Post, "/gallery-md5/" + Uri.EscapeDataString(md5), null, ct));

    public Task SubmitVideoAsync(JsonObject video, CancellationToken ct) => AskAsync(HttpMethod.Post, "/submit-stash", video, ct, submit: true);

    public Task SubmitGalleryAsync(JsonObject gallery, CancellationToken ct) => AskAsync(HttpMethod.Post, "/submit-stash-gallery", gallery, ct, submit: true);

    /// <summary>The picture and its file extension, or null when it can't be had. Pictures are hosted elsewhere, so one failing says nothing about the site.</summary>
    public async Task<(byte[] Bytes, string Extension)?> ImageAsync(string url, CancellationToken ct)
    {
        try
        {
            using var response = await _http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct);
            var extension = response.Content.Headers.ContentType?.MediaType switch
            {
                "image/jpeg" or "image/jpg" => ".jpg",
                "image/png" => ".png",
                "image/webp" => ".webp",
                "image/gif" => ".gif",
                "image/avif" => ".avif",
                _ => null,
            };
            if (!response.IsSuccessStatusCode || extension is null || response.Content.Headers.ContentLength > MaxImageBytes)
                return null;
            await using var body = await response.Content.ReadAsStreamAsync(ct);
            using var bytes = new MemoryStream();
            var buffer = new byte[81920];
            int read;
            while ((read = await body.ReadAsync(buffer, ct)) > 0)
            {
                bytes.Write(buffer, 0, read);
                if (bytes.Length > MaxImageBytes)
                    return null;
            }
            return bytes.Length > 0 ? (bytes.ToArray(), extension) : null;
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException || (ex is OperationCanceledException && !ct.IsCancellationRequested))
        {
            return null;
        }
    }

    /// <summary>The answer; null when the site doesn't know the thing asked about.</summary>
    private async Task<JsonNode?> AskAsync(HttpMethod method, string path, JsonObject? body, CancellationToken ct, bool submit = false)
    {
        await _turn.WaitAsync(ct);
        try
        {
            for (var attempt = 1; ; attempt++)
            {
                var wait = _next - DateTime.UtcNow;
                if (wait > TimeSpan.Zero)
                    await Task.Delay(wait, ct);
                string problem;
                Exception? cause = null;
                try
                {
                    using var request = new HttpRequestMessage(method, _address + path);
                    if (body is not null)
                    {
                        request.Content = new ByteArrayContent(JsonSerializer.SerializeToUtf8Bytes(body));
                        request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
                    }
                    using var response = await _http.SendAsync(request, ct);
                    if (response.IsSuccessStatusCode)
                    {
                        if (submit)
                            return null;
                        var text = await response.Content.ReadAsStringAsync(ct);
                        return string.IsNullOrWhiteSpace(text) ? null : JsonNode.Parse(text);
                    }
                    if (response.StatusCode == HttpStatusCode.NotFound && !submit)
                        return null;
                    problem = $"timestamp.trade answered {(int)response.StatusCode}.";
                    // Asking again only helps when it is busy.
                    if (response.StatusCode != HttpStatusCode.TooManyRequests && (int)response.StatusCode < 500)
                        attempt = Attempts;
                }
                catch (JsonException ex)
                {
                    throw new SiteUnavailableException("timestamp.trade's answer could not be read.", ex);
                }
                catch (Exception ex) when (ex is HttpRequestException or IOException || (ex is OperationCanceledException && !ct.IsCancellationRequested))
                {
                    (problem, cause) = ("timestamp.trade could not be reached.", ex);
                }
                finally
                {
                    _next = DateTime.UtcNow + _pause;
                }
                if (attempt >= Attempts)
                    throw new SiteUnavailableException(problem, cause);
                _next = DateTime.UtcNow + (_pause * (5 * attempt));
            }
        }
        finally
        {
            _turn.Release();
        }
    }
}
