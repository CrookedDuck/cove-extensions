using System.Text.Json;
using System.Text.Json.Serialization;

namespace TagOrganizer;

public static class Json
{
    public static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };
}

/// <summary>One group of the plan. <see cref="Key"/> stays the same when the group is renamed, so
/// decisions and the StashDB category map keep pointing at it.</summary>
public sealed class PlanGroup
{
    public string Key { get; set; } = "";
    public string Name { get; set; } = "";
    public string? Color { get; set; }
    public string? Description { get; set; }
    /// <summary>Words that suggest this group for a tag ("beach", "pool" for Location).</summary>
    public List<string> Keywords { get; set; } = [];
    /// <summary>A tag group Cove already has that this group reuses, instead of making a new one.</summary>
    public int? ExistingGroupId { get; set; }
}

/// <summary>What the user decided for one tag. Only tags with a decision change when the plan is applied.</summary>
public sealed class Decision
{
    /// <summary>keep, merge, rename, split, traits, delete or leave.</summary>
    /// <summary>Null while only another stage is decided (a tag renamed in Merge but not grouped yet).</summary>
    public string? Action { get; set; }
    /// <summary>Stages (merge, split) where the user chose to keep the tag as it is.</summary>
    public List<string>? Skip { get; set; }
    /// <summary>For tidy: aliases to remove.</summary>
    public List<string>? RemoveAliases { get; set; }
    /// <summary>For tidy: the name with its spacing or capitals fixed.</summary>
    public string? FixName { get; set; }
    public string? Group { get; set; }
    /// <summary>The tag's parents after Apply. Null keeps the parents it has.</summary>
    public List<int>? ParentIds { get; set; }
    /// <summary>For merge: the tag that survives.</summary>
    public int? TargetId { get; set; }
    public string? NewName { get; set; }
    /// <summary>For split: the tags that replace it ("Reverse Cowgirl Anal" → Reverse Cowgirl, Anal).</summary>
    public List<int>? PartIds { get; set; }
    /// <summary>For traits: which of the video's performers get the tag (all, female, male, single).</summary>
    public string? TraitTarget { get; set; }
}

public sealed class Plan
{
    public const string StoreKey = "plan";

    public List<PlanGroup> Groups { get; set; } = [];
    /// <summary>StashDB category name → group key.</summary>
    public Dictionary<string, string> CategoryMap { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>Groups whose tags get a minimum segment length (Acts and Positions).</summary>
    public List<string> SegmentGroups { get; set; } = ["acts", "positions"];
    /// <summary>How long a video's segments of an act must last in all before the video counts as tagged with it.</summary>
    public double MinSegmentSec { get; set; } = 20;
    public string TraitsGroup { get; set; } = "traits";
    /// <summary>Keys of default groups the user removed, so they aren't added back.</summary>
    public List<string> RemovedGroups { get; set; } = [];
    /// <summary>Decisions by tag ID.</summary>
    public Dictionary<int, Decision> Decisions { get; set; } = [];

    public static Plan Parse(string? json)
    {
        Plan? plan = null;
        if (!string.IsNullOrWhiteSpace(json))
        {
            try
            {
                plan = JsonSerializer.Deserialize<Plan>(json, Json.Options);
            }
            catch (JsonException)
            {
                plan = null;
            }
        }
        plan ??= new Plan();
        plan.RemovedGroups ??= [];
        if (plan.Groups.Count == 0)
            plan.Groups = Defaults.Groups();
        else
            AddNewDefaults(plan);
        plan.CategoryMap = new Dictionary<string, string>(plan.CategoryMap ?? [], StringComparer.OrdinalIgnoreCase);
        plan.Decisions ??= [];
        plan.SegmentGroups ??= [];
        return plan;
    }

    /// <summary>Default groups added in a later version (such as Accessories) join a saved plan, after the
    /// default group they follow, unless the user removed them or has a group of that name.</summary>
    public static void AddNewDefaults(Plan plan)
    {
        var defaults = Defaults.Groups();
        for (var i = 0; i < defaults.Count; i++)
        {
            var group = defaults[i];
            if (plan.RemovedGroups.Contains(group.Key)
                || plan.Groups.Any(g => g.Key == group.Key || string.Equals(g.Name, group.Name, StringComparison.OrdinalIgnoreCase)))
                continue;
            var after = defaults.Take(i).Reverse().Select(d => plan.Groups.FindIndex(g => g.Key == d.Key)).FirstOrDefault(x => x >= 0, -1);
            // Its keywords move to it from the groups that had them before (bed and couch from Location to Surfaces).
            var mine = new HashSet<string>(group.Keywords, StringComparer.OrdinalIgnoreCase);
            foreach (var other in plan.Groups)
                other.Keywords = (other.Keywords ?? []).Where(k => !mine.Contains(k.Trim())).ToList();
            plan.Groups.Insert(after + 1, group);
        }
    }

    /// <summary>The problem with the plan's groups, or null.</summary>
    public string? Check()
    {
        var keys = new HashSet<string>(StringComparer.Ordinal);
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var group in Groups)
        {
            group.Key = (group.Key ?? "").Trim();
            group.Name = (group.Name ?? "").Trim();
            if (group.Key.Length == 0 || group.Name.Length == 0)
                return "Every group needs a name.";
            if (!keys.Add(group.Key))
                return $"Two groups share the key {group.Key}.";
            if (!names.Add(group.Name))
                return $"Two groups are called {group.Name}.";
            group.Keywords = (group.Keywords ?? []).Select(k => k.Trim()).Where(k => k.Length > 0)
                .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        }
        if (MinSegmentSec < 0 || MinSegmentSec > 3600)
            return "The minimum segment length must be between 0 and 3600 seconds.";
        var actions = new HashSet<string> { "keep", "merge", "rename", "split", "traits", "delete", "leave" };
        foreach (var (id, decision) in Decisions)
        {
            if (decision.Action is not null && !actions.Contains(decision.Action))
                return $"Tag {id} has an unknown action {decision.Action}.";
            if (decision.Group is { } g && !keys.Contains(g))
                return $"Tag {id} is put in a group that isn't in the plan.";
            if (decision.Action == "split" && decision.PartIds is { Count: > 50 })
                return $"Tag {id} is split into too many tags.";
        }
        return null;
    }
}

/// <summary>A tag as the scan read it.</summary>
public sealed record TagRow
{
    public int Id { get; init; }
    public string Name { get; init; } = "";
    public List<string> Aliases { get; init; } = [];
    public string? Description { get; init; }
    public int? GroupId { get; init; }
    public string? GroupName { get; init; }
    public List<int> ParentIds { get; init; } = [];
    public int Children { get; init; }
    public int Videos { get; init; }
    public int Segments { get; init; }
    public int Performers { get; init; }
    public int Images { get; init; }
    public int Galleries { get; init; }
    public double? MinOccurrenceSec { get; init; }
    public string? StashId { get; init; }
    public string? StashCategory { get; init; }
    public string? StashDescription { get; init; }
    /// <summary>stashdb, scraper or own.</summary>
    public string Source { get; init; } = "own";
    /// <summary>A few videos it is on: ID and title.</summary>
    public List<Example> Examples { get; init; } = [];

    [JsonIgnore]
    public int Uses => Videos + Segments + Performers + Images + Galleries;
}

public sealed record Example(int Id, string Title);

/// <summary>What the rules suggest for one tag, and why.</summary>
public sealed record Suggestion(string Action, string? Group, int? TargetId, string Confidence, string Reason, List<int>? PartIds = null, string? NewName = null)
{
    /// <summary>For tidy: aliases to remove, each with why.</summary>
    public Dictionary<string, string>? RemoveAliases { get; init; }
    /// <summary>For tidy: the name with its spacing and capitals fixed.</summary>
    public string? FixName { get; init; }
}

/// <summary>The suggestions of the three stages, by tag ID.</summary>
public sealed record StageSuggestions(Dictionary<int, Suggestion> Merge, Dictionary<int, Suggestion> Split, Dictionary<int, Suggestion> Group, Dictionary<int, Suggestion> Tidy);

/// <summary>A StashDB tag: its ID, name, aliases and category.</summary>
public sealed record StashTag(string Id, string Name, List<string> Aliases, string? Category, string? Description);

public sealed record StashCategory(string Id, string Name, string? Group);

public sealed class StashCache
{
    public const string StoreKey = "stashdb";
    public DateTime FetchedAt { get; set; }
    public string Endpoint { get; set; } = "";
    public List<StashTag> Tags { get; set; } = [];
    public List<StashCategory> Categories { get; set; } = [];
}

public sealed class ScanResult
{
    public const string StoreKey = "scan";
    public DateTime ScannedAt { get; set; }
    public List<TagRow> Tags { get; set; } = [];
    public string? StashProblem { get; set; }
}
