namespace GalleryOrganizer;

/// <summary>The move half of the message Cove shows after a run. Has no Cove dependency.</summary>
public static class MoveSummary
{
    public static string Describe(IReadOnlyList<GalleryPlan> plans, bool dryRun, bool prefixDryRun = true)
    {
        if (plans.Count == 0)
            return "The gallery no longer exists.";
        var prefix = dryRun && prefixDryRun ? "Dry run, nothing was moved. " : "";
        var verb = dryRun ? "Would move" : "Moved";

        if (plans.Count == 1)
        {
            var plan = plans[0];
            var name = Name(plan);
            if (plan.Problem is not null)
                return prefix + $"{Capital(name)} was left alone: {plan.Problem}.";
            var parts = new List<string>();
            var zip = plan.Moves.Any(m => m.IsZip) && plan.Moved > 0;
            var images = plan.Moved - (zip ? 1 : 0);
            if (zip)
                parts.Add($"{verb} the zip of {name} to {plan.TargetFolder}.");
            if (images > 0)
                parts.Add($"{verb} {Count(images, "image file")} of {name} to {plan.TargetFolder}.");
            if (plan.Moved == 0)
                parts.Add(plan.AlreadyThere > 0 && plan.Skipped.Count == 0
                    ? $"{Capital(name)} is already in {plan.TargetFolder}."
                    : $"Nothing of {name} {(dryRun ? "would move" : "moved")}.");
            else if (plan.AlreadyThere > 0)
                parts.Add($"{Count(plan.AlreadyThere, "file")} {(plan.AlreadyThere == 1 ? "was" : "were")} already there.");
            if (plan.Skipped.Count > 0)
                parts.Add(Skipped(plan.Skipped));
            return prefix + string.Join(" ", parts);
        }

        var moving = plans.Where(p => p.Problem is null && p.Moved > 0).ToList();
        var files = moving.Sum(p => p.Moved);
        var text = files == 0
            ? $"Nothing to move in the {plans.Count} galleries."
            : $"{verb} {Count(files, "file")} of {Count(moving.Count, "gallery", "galleries")}.";
        var inPlace = plans.Count(p => p.Problem is null && p.Moved == 0 && p.AlreadyThere > 0 && p.Skipped.Count == 0);
        if (inPlace > 0)
            text += $" {Count(inPlace, "gallery", "galleries")} {(inPlace == 1 ? "is" : "are")} already in place.";
        var unorganized = plans.Count(p => p.SkippedUnorganized);
        if (unorganized > 0)
            text += $" Skipped {Count(unorganized, "gallery", "galleries")} not marked organized.";
        var lacking = plans.Where(p => p.MissingTokens).ToList();
        if (lacking.Count > 0)
            text += $" Skipped {Count(lacking.Count, "gallery", "galleries")} missing a value the template needs ("
                + string.Join(", ", lacking.GroupBy(p => p.Problem).OrderByDescending(g => g.Count())
                    .Select(g => $"{g.Count()} {(g.Count() == 1 ? "has" : "have")} no {g.Key!["it has no ".Length..]}")) + ").";
        var problems = plans.Where(p => p.Problem is not null && !p.SkippedUnorganized && !p.MissingTokens).ToList();
        if (problems.Count > 0)
            text += $" Left {Count(problems.Count, "gallery", "galleries")} alone: "
                + string.Join("; ", problems.Take(3).Select(p => $"{Name(p)} ({p.Problem})"))
                + (problems.Count > 3 ? $"; and {problems.Count - 3} more" : "") + ".";
        var skipped = plans.SelectMany(p => p.Skipped).ToList();
        if (skipped.Count > 0)
            text += " " + Skipped(skipped);
        return prefix + text;
    }

    private static string Skipped(IReadOnlyList<SkippedFile> skipped)
    {
        var reasons = skipped.GroupBy(s => s.Reason).OrderByDescending(g => g.Count())
            .Select(g => $"{g.Count()} because {g.Key}");
        return $"Left {Count(skipped.Count, "file")} where {(skipped.Count == 1 ? "it is" : "they are")}: {string.Join(", ", reasons)}.";
    }

    private static string Name(GalleryPlan plan)
        => !string.IsNullOrWhiteSpace(plan.Name) ? $"“{plan.Name}”" : $"gallery {plan.GalleryId}";

    private static string Capital(string text) => text.Length > 0 && char.IsLower(text[0]) ? char.ToUpperInvariant(text[0]) + text[1..] : text;

    private static string Count(int n, string word, string? plural = null) => n == 1 ? $"1 {word}" : $"{n} {plural ?? word + "s"}";
}
