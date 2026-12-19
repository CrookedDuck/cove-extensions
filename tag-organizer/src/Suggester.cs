using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace TagOrganizer;

public static partial class Text
{
    /// <summary>What two spellings of one tag share: no "Category:" or "AI:" prefix, no accents, no case,
    /// only letters and digits ("Position: Doggy-Style" and "doggystyle" both give "doggystyle").</summary>
    public static string Key(string? name)
    {
        var tail = (name ?? "").Trim();
        var colon = tail.LastIndexOf(':');
        if (colon >= 0 && colon < tail.Length - 1)
            tail = tail[(colon + 1)..];
        var plain = RemoveAccents(tail).ToLowerInvariant();
        return NotAlnum().Replace(plain, "");
    }

    /// <summary>The words of a name, lowercase and without accents ("Reverse-Cowgirl" → reverse, cowgirl).</summary>
    public static HashSet<string> Words(string? name)
        => NotAlnum().Split(RemoveAccents(name ?? "").ToLowerInvariant())
            .Where(w => w.Length > 0).ToHashSet(StringComparer.Ordinal);

    private static string RemoveAccents(string text)
    {
        var decomposed = text.Normalize(NormalizationForm.FormD);
        var sb = new StringBuilder(decomposed.Length);
        foreach (var c in decomposed)
            if (CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark)
                sb.Append(c);
        return sb.ToString().Normalize(NormalizationForm.FormC);
    }

    [GeneratedRegex(@"[^\p{L}\p{N}]+")]
    private static partial Regex NotAlnum();
}

/// <summary>
/// The suggestion rules, tried in order for each tag; the first that fits wins:
/// unused → delete; same spelling as a bigger tag → merge; a StashDB alias of another tag → merge;
/// then a group from the tag's Cove group, its StashDB category, its parent's group, or a group's keywords.
/// A tag that lands in the performer traits group and is on videos is suggested to move to performers.
/// </summary>
public static class Suggester
{
    public const string High = "high", Medium = "medium", Low = "low", None = "none";

    public static Dictionary<int, Suggestion> Suggest(IReadOnlyList<TagRow> rows, Plan plan, StashCache? stash)
    {
        var groups = plan.Groups;
        var groupName = groups.ToDictionary(g => g.Key, g => g.Name);
        var byId = rows.ToDictionary(r => r.Id);

        // Spelling clusters: tags whose name or an alias shares a key with another tag's name.
        var byKey = new Dictionary<string, List<TagRow>>(StringComparer.Ordinal);
        foreach (var row in rows)
            foreach (var key in row.Aliases.Append(row.Name).Select(Text.Key).Where(k => k.Length > 0).Distinct())
                (byKey.TryGetValue(key, out var list) ? list : byKey[key] = []).Add(row);

        // StashDB: which local tag holds each StashDB tag, and the StashDB tag each name or alias belongs to.
        var localByStash = rows.Where(r => r.StashId is not null)
            .GroupBy(r => r.StashId!).ToDictionary(g => g.Key, g => Best(g));
        var stashByKey = new Dictionary<string, StashTag>(StringComparer.Ordinal);
        foreach (var tag in stash?.Tags ?? [])
            foreach (var key in tag.Aliases.Append(tag.Name).Select(Text.Key).Where(k => k.Length > 0))
                stashByKey.TryAdd(key, tag);

        // Cove groups the plan reuses, by ID or by the same name.
        var existing = new Dictionary<int, string>();
        foreach (var row in rows.Where(r => r.GroupId is not null))
        {
            var match = groups.FirstOrDefault(g => g.ExistingGroupId == row.GroupId)
                ?? groups.FirstOrDefault(g => string.Equals(g.Name, row.GroupName, StringComparison.OrdinalIgnoreCase));
            if (match is not null)
                existing[row.GroupId!.Value] = match.Key;
        }

        // First pass: groups known from the tag itself (its Cove group or its StashDB category).
        var direct = new Dictionary<int, (string Group, string Reason)>();
        foreach (var row in rows)
        {
            if (row.GroupId is { } gid && existing.TryGetValue(gid, out var fromCove))
                direct[row.Id] = (fromCove, $"Already in the Cove group {row.GroupName}.");
            else if (row.StashCategory is { Length: > 0 } category && CategoryGroup(category, plan, stash) is { } fromStash)
                direct[row.Id] = (fromStash, $"StashDB category {category}.");
        }

        var result = new Dictionary<int, Suggestion>();
        foreach (var row in rows)
            result[row.Id] = SuggestOne(row);
        return result;

        Suggestion SuggestOne(TagRow row)
        {
            if (row.Uses == 0 && row.Children == 0)
                return new("delete", null, null, High, "Not on any video, segment, performer, image or gallery.");

            var key = Text.Key(row.Name);
            if (key.Length > 0 && byKey.TryGetValue(key, out var cluster) && cluster.Count > 1)
            {
                var target = Best(cluster);
                if (target.Id != row.Id)
                    return new("merge", null, target.Id, High,
                        $"Same spelling as {target.Name} ({Plural(target.Videos, "video")}).");
            }

            if (row.StashId is null && key.Length > 0 && stashByKey.TryGetValue(key, out var stashTag)
                && localByStash.TryGetValue(stashTag.Id, out var holder) && holder.Id != row.Id)
                return new("merge", null, holder.Id, High, $"StashDB lists {row.Name} as {holder.Name}.");

            string? group = null;
            string confidence = None, reason = "No rule fits.";
            if (direct.TryGetValue(row.Id, out var known))
                (group, confidence, reason) = (known.Group, High, known.Reason);
            else if (row.ParentIds.Select(id => byId.GetValueOrDefault(id)).FirstOrDefault(p => p is not null && direct.ContainsKey(p.Id)) is { } parent)
                (group, confidence, reason) = (direct[parent.Id].Group, Medium, $"Its parent {parent.Name} is in {groupName[direct[parent.Id].Group]}.");
            else if (KeywordGroup(row.Name, groups) is { } byWord)
                (group, confidence, reason) = (byWord.Group, byWord.Tie ? Low : Medium,
                    $"The name matches “{byWord.Keyword}” in {groupName[byWord.Group]}" + (byWord.Tie ? ", and another group's keyword too." : "."));

            if (group is null)
                return new("leave", null, null, None, reason);

            if (row.Source == "scraper" && row.Uses <= 3 && confidence != High)
                (confidence, reason) = (Low, reason + " A scraper tag on few items.");

            if (group == plan.TraitsGroup && row.Videos > 0)
                return new("traits", group, null, confidence == High ? Medium : confidence,
                    reason + $" A lasting trait on {Plural(row.Videos, "video")}: move it to their performers.");

            return new("keep", group, null, confidence, reason);
        }
    }

    /// <summary>The tag of a cluster that the others merge into: one linked to StashDB first, then the most used.</summary>
    public static TagRow Best(IEnumerable<TagRow> cluster)
        => cluster.OrderByDescending(r => r.StashId is not null).ThenByDescending(r => r.Uses).ThenBy(r => r.Id).First();

    public static string? CategoryGroup(string category, Plan plan, StashCache? stash)
    {
        if (plan.CategoryMap.TryGetValue(category, out var mapped))
            return mapped.Length == 0 || plan.Groups.All(g => g.Key != mapped) ? null : mapped;
        var found = stash?.Categories.FirstOrDefault(c => string.Equals(c.Name, category, StringComparison.OrdinalIgnoreCase))
            ?? new StashCategory("", category, null);
        return Defaults.GroupForCategory(found, plan.Groups);
    }

    /// <summary>The group whose keyword the name matches best (the longest keyword wins). A keyword of one
    /// word matches a whole word of the name, or, from 5 letters, part of a run-together name ("doggystyle"
    /// holds "doggy"); a keyword of several words matches them written together or apart.</summary>
    public static (string Group, string Keyword, bool Tie)? KeywordGroup(string name, IReadOnlyList<PlanGroup> groups)
    {
        var words = Text.Words(name);
        var key = Text.Key(name);
        var hits = new List<(string Group, string Keyword, int Length)>();
        foreach (var group in groups)
            foreach (var keyword in group.Keywords)
            {
                var k = Text.Key(keyword);
                if (k.Length == 0)
                    continue;
                var single = Text.Words(keyword).Count == 1;
                var hit = single ? words.Contains(k) || (k.Length >= 5 && key.Contains(k)) : key.Contains(k);
                if (hit)
                    hits.Add((group.Key, keyword, k.Length));
            }
        if (hits.Count == 0)
            return null;
        var best = hits.OrderByDescending(h => h.Length).First();
        var tie = hits.Any(h => h.Group != best.Group && h.Length == best.Length);
        return (best.Group, best.Keyword, tie);
    }

    public static string Plural(int n, string word) => $"{n:N0} {word}{(n == 1 ? "" : "s")}";
}
