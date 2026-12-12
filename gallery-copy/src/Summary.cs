namespace GalleryCopy;

/// <summary>What copying one gallery did, or would do in a dry run. <c>Fields</c> counts the images each field changes on.</summary>
public sealed record GalleryResult(int GalleryId, string? Title, int Images, int Updated, bool SkippedUnorganized = false)
{
    public Dictionary<string, int> Fields { get; init; } = [];
}

/// <summary>The message Cove shows after Copy to images. Has no Cove dependency.</summary>
public static class Summary
{
    private static readonly string[] FieldOrder = ["performers", "tags", "studio", "date", "photographer", "code", "details"];

    public static string Describe(IReadOnlyList<GalleryResult> results, CopyOptions options)
    {
        if (results.Count == 0)
            return "The gallery no longer exists.";

        var skipped = results.Count(result => result.SkippedUnorganized);
        var used = results.Where(result => !result.SkippedUnorganized).ToList();
        if (used.Count == 0)
            return results.Count == 1
                ? $"{Name(results[0], start: true)} is not marked organized, so nothing was copied."
                : $"None of the {results.Count} galleries is marked organized, so nothing was copied.";

        var images = used.Sum(result => result.Images);
        var updated = used.Sum(result => result.Updated);
        var where = used.Count == 1 ? Name(used[0]) : $"{used.Count} galleries";
        var prefix = options.DryRun ? "Dry run, nothing was saved. " : "";

        string text;
        if (images == 0)
            text = $"There are no images in {where}.";
        else if (updated == 0)
            text = $"Nothing to change on the {Count(images, "image")} in {where}.";
        else
        {
            var fields = FieldOrder
                .Select(field => (field, n: used.Sum(result => result.Fields.GetValueOrDefault(field))))
                .Where(pair => pair.n > 0)
                .Select(pair => $"{pair.field} on {pair.n}");
            text = $"{(options.DryRun ? "Would update" : "Updated")} {updated} of {Count(images, "image")} in {where} ({string.Join(", ", fields)}).";
        }
        if (options.SkipOrganized && updated < images)
            text += " Images marked organized are left alone.";
        if (skipped > 0)
            text += $" Skipped {Count(skipped, "gallery", "galleries")} not marked organized.";
        return prefix + text;
    }

    private static string Name(GalleryResult result, bool start = false)
        => !string.IsNullOrWhiteSpace(result.Title) ? $"“{result.Title}”" : start ? "The gallery" : "the gallery";

    private static string Count(int n, string word, string? plural = null) => n == 1 ? $"1 {word}" : $"{n} {plural ?? word + "s"}";
}
