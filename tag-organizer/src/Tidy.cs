using System.Globalization;
using System.Text.RegularExpressions;

namespace TagOrganizer;

/// <summary>
/// The Tidy step and misspellings. Cove finds a tag for a scraped name by its name or an alias, trimmed and
/// ignoring case only, so an alias spelled with other dashes or spaces still finds the tag for a scraper
/// that sends that spelling. Tidy suggests removing aliases that add little (spelling variants and
/// misspellings of the name or of another alias) but keeps every alias StashDB lists.
/// </summary>
public static partial class Tidying
{
    /// <summary>Edit distance with swapped neighbours counting as one, or max + 1 once it is past max.</summary>
    public static int Distance(string a, string b, int max)
    {
        if (Math.Abs(a.Length - b.Length) > max)
            return max + 1;
        var d = new int[a.Length + 1, b.Length + 1];
        for (var i = 0; i <= a.Length; i++) d[i, 0] = i;
        for (var j = 0; j <= b.Length; j++) d[0, j] = j;
        for (var i = 1; i <= a.Length; i++)
        {
            var best = int.MaxValue;
            for (var j = 1; j <= b.Length; j++)
            {
                var cost = a[i - 1] == b[j - 1] ? 0 : 1;
                var v = Math.Min(Math.Min(d[i - 1, j] + 1, d[i, j - 1] + 1), d[i - 1, j - 1] + cost);
                if (i > 1 && j > 1 && a[i - 1] == b[j - 2] && a[i - 2] == b[j - 1])
                    v = Math.Min(v, d[i - 2, j - 2] + 1);
                d[i, j] = v;
                best = Math.Min(best, v);
            }
            if (best > max)
                return max + 1;
        }
        return d[a.Length, b.Length];
    }

    /// <summary>How far apart two keys may be and still be one word misspelled: one letter from 5 letters, two from 10.
    /// Keys with digits must match exactly ("4k" and "8k" are not a typo).</summary>
    public static bool LooksMisspelled(string a, string b)
    {
        if (a == b || a.Length < 5 || b.Length < 5 || a.Any(char.IsDigit) || b.Any(char.IsDigit))
            return false;
        var max = Math.Min(a.Length, b.Length) >= 10 ? 2 : 1;
        return Distance(a, b, max) <= max;
    }

    /// <summary>
    /// A tag spelled one or two letters off a much bigger tag (three times the uses, and at least 3) or a tag
    /// linked to StashDB merges into it. Tags already in a merge are left alone.
    /// </summary>
    public static void Misspellings(IReadOnlyList<TagRow> rows, Dictionary<int, Suggestion> merges, StashCache? stash)
    {
        var staying = rows.Where(r => !merges.TryGetValue(r.Id, out var m) || m.Action != "merge").ToList();
        var keys = staying.ToDictionary(r => r.Id, r => Text.Key(r.Name));
        var byLength = staying.GroupBy(r => keys[r.Id].Length).ToDictionary(g => g.Key, g => g.ToList());
        foreach (var row in staying.OrderBy(r => r.Uses))
        {
            if (merges.ContainsKey(row.Id) || row.StashId is not null)
                continue;
            var key = keys[row.Id];
            TagRow? best = null;
            for (var len = key.Length - 2; len <= key.Length + 2; len++)
                foreach (var other in byLength.GetValueOrDefault(len) ?? [])
                {
                    if (other.Id == row.Id || merges.TryGetValue(other.Id, out var om) && om.Action == "merge")
                        continue;
                    var bigger = other.StashId is not null || other.Uses >= Math.Max(3, row.Uses * 3);
                    if (bigger && LooksMisspelled(key, keys[other.Id])
                        && (best is null || other.Uses > best.Uses))
                        best = other;
                }
            if (best is not null)
                merges[row.Id] = new("merge", null, best.Id, Suggester.Low,
                    $"Looks like a misspelling of {best.Name} ({Suggester.Plural(best.Videos, "video")}).");
        }
    }

    /// <summary>The Tidy suggestions: aliases to remove and names to fix, for tags that stay.</summary>
    public static Dictionary<int, Suggestion> Suggest(IReadOnlyList<TagRow> rows, Dictionary<int, Suggestion> merges, StashCache? stash)
    {
        var stashNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var stashById = new Dictionary<string, StashTag>(StringComparer.Ordinal);
        foreach (var t in stash?.Tags ?? [])
            stashById.TryAdd(t.Id, t);

        var result = new Dictionary<int, Suggestion>();
        foreach (var row in rows)
        {
            if (merges.TryGetValue(row.Id, out var m) && m.Action == "merge")
                continue;
            // Aliases StashDB lists for the tag it is linked to stay.
            var listed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (row.StashId is not null && stashById.TryGetValue(row.StashId, out var st))
                foreach (var n in st.Aliases.Append(st.Name))
                    listed.Add(n.Trim());

            var nameKey = Text.Key(row.Name);
            var remove = new Dictionary<string, string>(StringComparer.Ordinal);
            var kept = new List<string>();
            foreach (var alias in row.Aliases)
            {
                var key = Text.Key(alias);
                if (listed.Contains(alias.Trim()) || key.Length == 0)
                {
                    kept.Add(alias);
                    continue;
                }
                if (key == nameKey)
                    remove[alias] = "Spelled like the name, apart from spaces, dashes, accents or a prefix.";
                else if (kept.FirstOrDefault(k => Text.Key(k) == key) is { } twin)
                    remove[alias] = $"Spelled like the alias {twin}.";
                else if (LooksMisspelled(key, nameKey))
                    remove[alias] = "A misspelling, or the plural or singular, of the name.";
                else
                {
                    kept.Add(alias);
                    continue;
                }
            }

            var fixedName = FixName(row.Name);
            if (remove.Count == 0 && fixedName is null)
                continue;
            var parts = new List<string>();
            if (remove.Count > 0)
                parts.Add(remove.Count == 1 ? "1 alias adds little" : $"{remove.Count} aliases add little");
            if (fixedName is not null)
                parts.Add($"the name reads better as {fixedName}");
            result[row.Id] = new("tidy", null, null, fixedName is not null && remove.Count == 0 ? Suggester.Medium : Suggester.High,
                string.Join("; ", parts) is var text && text.Length > 0 ? char.ToUpperInvariant(text[0]) + text[1..] + "." : "")
            {
                RemoveAliases = remove.Count > 0 ? remove : null,
                FixName = fixedName,
            };
        }
        return result;
    }

    /// <summary>The name with spaces trimmed and squeezed, and an all-lowercase name in Title Case
    /// ("doggy  style" → "Doggy Style"). Null when it is fine. Shouting stays (POV, BBW).</summary>
    public static string? FixName(string name)
    {
        var tidy = Spaces().Replace(name.Trim(), " ");
        if (tidy.Any(char.IsLetter) && tidy == tidy.ToLowerInvariant() && tidy.Count(char.IsLetter) > 2)
            tidy = CultureInfo.InvariantCulture.TextInfo.ToTitleCase(tidy);
        return tidy == name || tidy.Length == 0 ? null : tidy;
    }

    [GeneratedRegex(@"\s+")]
    private static partial Regex Spaces();
}
