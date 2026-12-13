namespace GalleryOrganizer;

/// <summary>What copying one gallery did, or would do in a dry run. <c>Fields</c> counts the images each field changes on.</summary>
public sealed record GalleryResult(int GalleryId, string? Title, int Images, int Updated)
{
    public Dictionary<string, int> Fields { get; init; } = [];
}

/// <summary>The copy half of the message Cove shows after a run. Has no Cove dependency.</summary>
public static class CopySummary
{
    private static readonly string[] FieldOrder = ["performers", "tags", "studio", "date", "photographer", "code", "details"];

    public static string Describe(IReadOnlyList<GalleryResult> used, CopyOptions options, bool prefixDryRun = true)
    {
        if (used.Count == 0)
            return "The gallery no longer exists.";

        var images = used.Sum(result => result.Images);
        var updated = used.Sum(result => result.Updated);
        var where = used.Count == 1 ? Name(used[0]) : $"{used.Count} galleries";
        var prefix = options.DryRun && prefixDryRun ? "Dry run, nothing was saved. " : "";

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
        return prefix + text;
    }

    private static string Name(GalleryResult result)
        => !string.IsNullOrWhiteSpace(result.Title) ? $"“{result.Title}”" : "the gallery";

    private static string Count(int n, string word, string? plural = null) => n == 1 ? $"1 {word}" : $"{n} {plural ?? word + "s"}";
}
