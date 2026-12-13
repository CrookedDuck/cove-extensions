namespace GalleryOrganizer;

/// <summary>What one run did to one gallery: the copy step, the move step, or neither when the gallery
/// was skipped for not being organized. A step that is turned off is null.</summary>
public sealed record GalleryRun(int GalleryId, string? Name, bool SkippedUnorganized = false)
{
    public GalleryResult? Copy { get; init; }
    public GalleryPlan? Move { get; init; }
}

/// <summary>The message Cove shows after a run: the copy step, then the move step. Has no Cove dependency.</summary>
public static class Summary
{
    public static string Describe(IReadOnlyList<GalleryRun> runs, GalleryOptions options, bool dryRun)
    {
        if (runs.Count == 0)
            return "The gallery no longer exists.";
        if (!options.CopyToImages && !options.MoveToFolders)
            return "Copy to images and Move to folders are both turned off under Settings → Extensions → Gallery Organizer.";

        var skipped = runs.Count(r => r.SkippedUnorganized);
        var used = runs.Where(r => !r.SkippedUnorganized).ToList();
        if (used.Count == 0)
            return runs.Count == 1
                ? $"{Name(runs[0])} is not marked organized, so nothing was changed."
                : $"None of the {runs.Count} galleries is marked organized, so nothing was changed.";

        var parts = new List<string>();
        var copies = used.Where(r => r.Copy is not null).Select(r => r.Copy!).ToList();
        if (copies.Count > 0)
        {
            var copyOptions = options.Copy;
            copyOptions.DryRun = dryRun;
            parts.Add(CopySummary.Describe(copies, copyOptions, prefixDryRun: false));
        }
        var moves = used.Where(r => r.Move is not null).Select(r => r.Move!).ToList();
        if (moves.Count > 0)
            parts.Add(MoveSummary.Describe(moves, dryRun, prefixDryRun: false));
        if (skipped > 0)
            parts.Add($"Skipped {(skipped == 1 ? "1 gallery" : $"{skipped} galleries")} not marked organized.");
        return (dryRun ? "Dry run, nothing was changed. " : "") + string.Join(" ", parts);
    }

    private static string Name(GalleryRun run)
        => !string.IsNullOrWhiteSpace(run.Name) ? $"“{run.Name}”" : $"Gallery {run.GalleryId}";
}
