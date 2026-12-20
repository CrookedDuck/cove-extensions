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

    /// <summary>The words that say what a tag is, without a "Category:" prefix and filler words
    /// ("Reverse Cowgirl Sex in the Shower" → reverse, cowgirl, shower).</summary>
    public static HashSet<string> Content(string? name)
    {
        var tail = (name ?? "").Trim();
        var colon = tail.LastIndexOf(':');
        if (colon >= 0 && colon < tail.Length - 1)
            tail = tail[(colon + 1)..];
        return Words(tail).Where(w => !Filler.Contains(w)).ToHashSet(StringComparer.Ordinal);
    }

    private static readonly HashSet<string> Filler = new(StringComparer.Ordinal)
    {
        "a", "an", "and", "the", "of", "in", "on", "with", "to", "at", "for", "from", "by", "while", "during", "n", "sex",
    };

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

    /// <summary>One suggestion per tag, the first stage that has one: merge, then split, then group.</summary>
    public static Dictionary<int, Suggestion> Suggest(IReadOnlyList<TagRow> rows, Plan plan, StashCache? stash)
    {
        var all = SuggestAll(rows, plan, stash);
        return rows.ToDictionary(r => r.Id, r =>
            all.Merge.TryGetValue(r.Id, out var m) && m.Action == "merge" ? m
            : all.Split.TryGetValue(r.Id, out var sp) ? sp
            : all.Group[r.Id]);
    }

    /// <summary>The suggestions of each stage: merges and StashDB names, splits, and groups.</summary>
    public static StageSuggestions SuggestAll(IReadOnlyList<TagRow> rows, Plan plan, StashCache? stash)
    {
        var merge = Merges(rows, stash);
        var group = Groups(rows, plan, stash);
        var split = Splits(rows, merge, group, plan.Groups.ToDictionary(g => g.Key, g => g.Name));
        Tidying.Misspellings(rows, merge, stash);
        return new StageSuggestions(merge, split, group, Tidying.Suggest(rows, merge, stash));
    }

    /// <summary>
    /// Tags that are one tag: the same spelling (names and aliases, ignoring case, spaces, dashes, accents and a
    /// "Category:" prefix), or the same StashDB tag (linked to it, or named like its name or an alias). Each set
    /// merges into the tag linked to StashDB, else the one already named as StashDB names it, else the most used.
    /// The tag that stays is renamed to StashDB's name when it is spelled differently. Tags linked to different
    /// StashDB tags are never merged.
    /// </summary>
    public static Dictionary<int, Suggestion> Merges(IReadOnlyList<TagRow> rows, StashCache? stash)
    {
        var stashById = new Dictionary<string, StashTag>(StringComparer.Ordinal);
        var stashByKey = new Dictionary<string, StashTag>(StringComparer.Ordinal);
        foreach (var tag in stash?.Tags ?? [])
        {
            stashById.TryAdd(tag.Id, tag);
            if (Text.Key(tag.Name) is { Length: > 0 } k)
                stashByKey.TryAdd(k, tag);
        }
        foreach (var tag in stash?.Tags ?? [])
            foreach (var k in tag.Aliases.Select(Text.Key).Where(k => k.Length > 0))
                stashByKey.TryAdd(k, tag);

        // The StashDB tag each local tag is: the one it is linked to, else the one its name (then an alias) is.
        StashTag? Identity(TagRow row)
        {
            if (row.StashId is not null)
                return stashById.GetValueOrDefault(row.StashId);
            foreach (var name in row.Aliases.Prepend(row.Name))
                if (stashByKey.TryGetValue(Text.Key(name), out var t))
                    return t;
            return null;
        }
        var identity = rows.ToDictionary(r => r.Id, Identity);

        // Union-find over the tags; a set keeps the StashDB IDs it is linked to, and two linked sets never join.
        var parent = rows.ToDictionary(r => r.Id, r => r.Id);
        var linked = rows.ToDictionary(r => r.Id, r => r.StashId);
        int Find(int x) { while (parent[x] != x) x = parent[x] = parent[parent[x]]; return x; }
        void Union(int a, int b)
        {
            a = Find(a); b = Find(b);
            if (a == b || linked[a] is not null && linked[b] is not null && linked[a] != linked[b])
                return;
            parent[b] = a;
            linked[a] ??= linked[b];
        }
        // Linked tags first, so a set takes its StashDB ID before anything else joins it.
        var ordered = rows.OrderByDescending(r => r.StashId is not null).ThenBy(r => r.Id).ToList();
        var firstByKey = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var row in ordered)
            foreach (var key in row.Aliases.Append(row.Name).Select(Text.Key).Where(k => k.Length > 0).Distinct())
                if (firstByKey.TryGetValue(key, out var other)) Union(other, row.Id); else firstByKey[key] = row.Id;
        var firstByStash = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var row in ordered)
            if (identity[row.Id] is { } t)
            {
                if (firstByStash.TryGetValue(t.Id, out var other)) Union(other, row.Id); else firstByStash[t.Id] = row.Id;
            }

        var result = new Dictionary<int, Suggestion>();
        foreach (var set in rows.GroupBy(r => Find(r.Id)))
        {
            var members = set.ToList();
            var stashTag = linked[set.Key] is { } sid ? stashById.GetValueOrDefault(sid)
                : members.Select(m => identity[m.Id]).FirstOrDefault(t => t is not null);
            var target = members.OrderByDescending(r => r.StashId is not null)
                .ThenByDescending(r => stashTag is not null && r.Name == stashTag.Name)
                .ThenByDescending(r => stashTag is not null && Text.Key(r.Name) == Text.Key(stashTag.Name))
                .ThenByDescending(r => r.Uses).ThenBy(r => r.Id).First();
            foreach (var row in members.Where(m => m.Id != target.Id))
            {
                var reason = Text.Key(row.Name) == Text.Key(target.Name) || row.Aliases.Concat(target.Aliases).Any(a => Text.Key(a) == Text.Key(row.Name) || Text.Key(a) == Text.Key(target.Name))
                    ? $"Same spelling as {target.Name} ({Plural(target.Videos, "video")})."
                    : stashTag is not null ? $"StashDB has {row.Name} and {target.Name} as one tag, {stashTag.Name}."
                    : $"Same tag as {target.Name}.";
                result[row.Id] = new("merge", null, target.Id, High, reason);
            }
            if (stashTag is not null && target.Name != stashTag.Name.Trim() && stashTag.Name.Trim().Length > 0)
                result[target.Id] = new("rename", null, null, target.StashId is not null ? High : Medium,
                    $"StashDB calls it {stashTag.Name.Trim()}" + (members.Count > 1 ? $"; {Plural(members.Count - 1, "tag")} merge into it." : "."),
                    NewName: stashTag.Name.Trim());
        }
        return result;
    }

    /// <summary>Groups, traits and deletes, for the third stage.</summary>
    public static Dictionary<int, Suggestion> Groups(IReadOnlyList<TagRow> rows, Plan plan, StashCache? stash)
    {
        var groups = plan.Groups;
        var groupName = groups.ToDictionary(g => g.Key, g => g.Name);
        var byId = rows.ToDictionary(r => r.Id);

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

        var stashKeywords = StashKeywords(plan, stash);

        var result = new Dictionary<int, Suggestion>();
        foreach (var row in rows)
            result[row.Id] = SuggestOne(row);
        return result;

        Suggestion SuggestOne(TagRow row)
        {
            if (row.Uses == 0 && row.Children == 0)
                return new("delete", null, null, High, "Not on any video, segment, performer, image or gallery.");

            string? group = null;
            string confidence = None, reason = "No rule fits.";
            if (direct.TryGetValue(row.Id, out var known))
                (group, confidence, reason) = (known.Group, High, known.Reason);
            else if (row.ParentIds.Select(id => byId.GetValueOrDefault(id)).FirstOrDefault(p => p is not null && direct.ContainsKey(p.Id)) is { } parent)
                (group, confidence, reason) = (direct[parent.Id].Group, Medium, $"Its parent {parent.Name} is in {groupName[direct[parent.Id].Group]}.");
            else if (KeywordGroup(row.Name, groups, stashKeywords) is { } byWord)
                (group, confidence, reason) = (byWord.Group, byWord.Tie ? Low : Medium,
                    (byWord.FromStash ? $"The name matches the StashDB tag “{byWord.Keyword}” in {groupName[byWord.Group]}" : $"The name matches “{byWord.Keyword}” in {groupName[byWord.Group]}")
                    + (byWord.Tie ? ", and another group's keyword too." : "."));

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

    /// <summary>
    /// A tag whose words are all made of other tags ("Reverse Cowgirl Anal" = Reverse Cowgirl + Anal) is
    /// suggested to split into them. Longer parts are taken first, parts may not share a word, and a part
    /// that merges into another tag is replaced by that tag. Tags suggested to merge or delete are left alone.
    /// </summary>
    public static Dictionary<int, Suggestion> Splits(IReadOnlyList<TagRow> rows, Dictionary<int, Suggestion> merges,
        Dictionary<int, Suggestion> groups, Dictionary<string, string> groupName)
    {
        var splits = new Dictionary<int, Suggestion>();
        var byId = rows.ToDictionary(r => r.Id);
        var content = rows.ToDictionary(r => r.Id, r => Text.Content(r.Name));
        var index = new Dictionary<string, List<TagRow>>(StringComparer.Ordinal);
        foreach (var row in rows)
        {
            if (row.Uses == 0 && row.StashId is null || content[row.Id].Count is 0 or > 3 || groups[row.Id].Action == "delete" || merges.TryGetValue(row.Id, out var m0) && m0.Action == "merge")
                continue;
            foreach (var word in content[row.Id])
                (index.TryGetValue(word, out var list) ? list : index[word] = []).Add(row);
        }

        foreach (var row in rows)
        {
            var need = content[row.Id];
            if (merges.TryGetValue(row.Id, out var m1) && m1.Action == "merge" || groups[row.Id].Action == "delete" || need.Count < 2)
                continue;
            var candidates = need.SelectMany(w => index.GetValueOrDefault(w) ?? [])
                .Where(c => c.Id != row.Id && content[c.Id].Count < need.Count && content[c.Id].IsSubsetOf(need))
                .DistinctBy(c => c.Id)
                .OrderByDescending(c => content[c.Id].Count).ThenByDescending(c => c.StashId is not null).ThenByDescending(c => c.Uses).ThenBy(c => c.Id);
            var covered = new HashSet<string>(StringComparer.Ordinal);
            var parts = new List<TagRow>();
            foreach (var candidate in candidates)
            {
                if (content[candidate.Id].Overlaps(covered))
                    continue;
                var part = merges.GetValueOrDefault(candidate.Id) is { Action: "merge", TargetId: { } t } && byId.TryGetValue(t, out var target) ? target : candidate;
                if (part.Id == row.Id || parts.Any(p => p.Id == part.Id))
                    continue;
                covered.UnionWith(content[candidate.Id]);
                parts.Add(part);
            }
            if (parts.Count < 2 || !covered.SetEquals(need))
                continue;

            var partGroups = parts.Select(p => groups[p.Id].Group).Where(g => g is not null).Distinct().ToList();
            var names = string.Join(" and ", parts.Select(p => p.Name));
            var confidence = Medium;
            var reason = $"Its words are the tags {names}";
            if (partGroups.Count >= 2)
                reason += $" ({string.Join(", ", partGroups.Select(g => groupName.GetValueOrDefault(g!) ?? g))}).";
            else
            {
                confidence = Low;
                reason += ", but they aren't in different groups.";
            }
            if (row.StashId is not null)
                (confidence, reason) = (Low, reason + " StashDB has it as one tag.");
            splits[row.Id] = new("split", null, null, confidence, reason, parts.Select(p => p.Id).ToList());
        }
        return splits;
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

    /// <summary>A keyword, ready to match: its text, its key, and whether it is one word.</summary>
    public sealed record Keyword(string Group, string Text, string Key, bool Single, bool FromStash);

    /// <summary>The names and aliases of the StashDB tags in each group's categories ("Reverse Cowgirl" in
    /// Position goes to Positions), used as more keywords. A name in categories of two groups is left out.</summary>
    public static List<Keyword> StashKeywords(Plan plan, StashCache? stash)
    {
        if (stash is null)
            return [];
        var groupOf = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        var byKey = new Dictionary<string, Keyword?>(StringComparer.Ordinal);
        foreach (var tag in stash.Tags)
        {
            if (tag.Category is not { Length: > 0 } category)
                continue;
            if (!groupOf.TryGetValue(category, out var group))
                groupOf[category] = group = CategoryGroup(category, plan, stash);
            if (group is null)
                continue;
            foreach (var name in tag.Aliases.Prepend(tag.Name))
            {
                var key = Text.Key(name);
                if (key.Length < 3)
                    continue;
                if (byKey.TryGetValue(key, out var seen))
                {
                    if (seen is not null && seen.Group != group)
                        byKey[key] = null;
                    continue;
                }
                byKey[key] = new Keyword(group, name.Trim(), key, Text.Words(name).Count == 1, true);
            }
        }
        return byKey.Values.OfType<Keyword>().ToList();
    }

    /// <summary>The group whose keyword the name matches best (the longest keyword wins; the group's own
    /// keywords before StashDB's of the same length). A keyword of one word matches a whole word of the name,
    /// or, from 5 letters, part of a run-together name ("doggystyle" holds "doggy"); a keyword of several
    /// words matches them written together or apart.</summary>
    public static (string Group, string Keyword, bool Tie, bool FromStash)? KeywordGroup(string name, IReadOnlyList<PlanGroup> groups, IReadOnlyList<Keyword>? extra = null)
    {
        var words = Text.Words(name);
        var key = Text.Key(name);
        var hits = new List<Keyword>();
        var own = groups.SelectMany(g => g.Keywords.Select(k => new Keyword(g.Key, k, Text.Key(k), Text.Words(k).Count == 1, false)));
        foreach (var k in own.Concat(extra ?? []))
        {
            if (k.Key.Length == 0)
                continue;
            var hit = k.Single ? words.Contains(k.Key) || (k.Key.Length >= 5 && key.Contains(k.Key)) : key.Contains(k.Key);
            if (hit)
                hits.Add(k);
        }
        if (hits.Count == 0)
            return null;
        var best = hits.OrderByDescending(h => h.Key.Length).ThenBy(h => h.FromStash).First();
        var tie = hits.Any(h => h.Group != best.Group && h.Key.Length == best.Key.Length);
        return (best.Group, best.Text, tie, best.FromStash);
    }

    public static string Plural(int n, string word) => $"{n:N0} {word}{(n == 1 ? "" : "s")}";
}
