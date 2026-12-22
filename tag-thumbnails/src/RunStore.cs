using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace TagThumbnails;

public static class Json
{
    public static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };
}

/// <summary>The runs kept for Undo: each the tags it gave a picture and the image Cove stored for each.</summary>
public static class RunStore
{
    public const int Kept = 30;

    /// <summary>The runs, newest first. A run with the id of one already kept replaces it.</summary>
    public static JsonArray SaveRun(JsonArray runs, JsonObject run)
    {
        var id = run["id"]!.GetValue<string>();
        var kept = new JsonArray { run.DeepClone() };
        foreach (var r in runs)
            if (r is JsonObject o && o["id"]?.GetValue<string>() != id && kept.Count < Kept)
                kept.Add(o.DeepClone());
        return kept;
    }

    public static JsonArray Runs(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
            return [];
        try
        {
            return JsonNode.Parse(json) as JsonArray ?? [];
        }
        catch (JsonException)
        {
            return [];
        }
    }

    /// <summary>The image ids this extension set and has not undone.</summary>
    public static HashSet<string> OurBlobs(JsonArray runs)
    {
        var blobs = new HashSet<string>(StringComparer.Ordinal);
        foreach (var run in runs.OfType<JsonObject>())
        {
            if (run["undone"]?.GetValue<bool>() == true || run["items"] is not JsonArray items)
                continue;
            foreach (var item in items.OfType<JsonObject>())
                if (item["blobId"]?.GetValue<string>() is { Length: > 0 } blob && item["undone"]?.GetValue<bool>() != true)
                    blobs.Add(blob);
        }
        return blobs;
    }
}
