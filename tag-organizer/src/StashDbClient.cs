using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;

namespace TagOrganizer;

/// <summary>Reads every StashDB tag with its category, a page of 100 at a time, with the address and key
/// set under Cove's metadata servers.</summary>
public sealed class StashDbClient(HttpClient http, string endpoint, string apiKey)
{
    private const int PerPage = 100;
    private const int MaxPages = 200;

    private const string TagsQuery = """
        query Tags($page: Int!, $perPage: Int!) {
          queryTags(input: { page: $page, per_page: $perPage }) {
            count
            tags { id name description aliases category { id name group } }
          }
        }
        """;

    private const string CategoriesQuery = """
        query { queryTagCategories { tag_categories { id name group } } }
        """;

    public static bool IsStashDb(string? endpoint)
        => Uri.TryCreate(endpoint, UriKind.Absolute, out var uri)
           && (uri.Host.Equals("stashdb.org", StringComparison.OrdinalIgnoreCase)
               || uri.Host.EndsWith(".stashdb.org", StringComparison.OrdinalIgnoreCase));

    public async Task<StashCache> FetchAsync(CancellationToken ct)
    {
        var cache = new StashCache { Endpoint = endpoint, FetchedAt = DateTime.UtcNow };
        var categories = await PostAsync(CategoriesQuery, null, ct);
        foreach (var c in categories.GetProperty("queryTagCategories").GetProperty("tag_categories").EnumerateArray())
            cache.Categories.Add(new StashCategory(Str(c, "id") ?? "", Str(c, "name") ?? "", Str(c, "group")));

        for (var page = 1; page <= MaxPages; page++)
        {
            var data = await PostAsync(TagsQuery, new { page, perPage = PerPage }, ct);
            var result = data.GetProperty("queryTags");
            var tags = result.GetProperty("tags");
            foreach (var t in tags.EnumerateArray())
            {
                var aliases = t.TryGetProperty("aliases", out var a) && a.ValueKind == JsonValueKind.Array
                    ? a.EnumerateArray().Select(x => x.GetString() ?? "").Where(x => x.Length > 0).ToList()
                    : [];
                var category = t.TryGetProperty("category", out var c) && c.ValueKind == JsonValueKind.Object ? Str(c, "name") : null;
                cache.Tags.Add(new StashTag(Str(t, "id") ?? "", Str(t, "name") ?? "", aliases, category, Str(t, "description")));
            }
            var count = result.TryGetProperty("count", out var n) ? n.GetInt32() : 0;
            if (tags.GetArrayLength() < PerPage || cache.Tags.Count >= count)
                break;
        }
        return cache;
    }

    private async Task<JsonElement> PostAsync(string query, object? variables, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, endpoint)
        {
            Content = JsonContent.Create(new { query, variables }),
        };
        request.Headers.Add("ApiKey", apiKey);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        using var response = await http.SendAsync(request, ct);
        var body = await response.Content.ReadAsStringAsync(ct);
        if (!response.IsSuccessStatusCode)
            throw new StashDbException($"StashDB answered HTTP {(int)response.StatusCode}" +
                (response.StatusCode == System.Net.HttpStatusCode.Unauthorized ? ": check the API key under Settings → Metadata servers." : "."));
        using var doc = JsonDocument.Parse(body);
        if (doc.RootElement.TryGetProperty("errors", out var errors) && errors.ValueKind == JsonValueKind.Array && errors.GetArrayLength() > 0)
            throw new StashDbException("StashDB: " + (Str(errors[0], "message") ?? "the query failed."));
        return doc.RootElement.GetProperty("data").Clone();
    }

    private static string? Str(JsonElement e, string name)
        => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
}

public sealed class StashDbException(string message) : Exception(message);
