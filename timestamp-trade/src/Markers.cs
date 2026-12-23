using System.Text.RegularExpressions;

namespace TimestampTrade;

/// <summary>A marker as timestamp.trade has it. <paramref name="End"/> is null when the site gives none.</summary>
public sealed record Marker(double Start, double? End, string Tag, string Title);

/// <summary>A marker already on the video.</summary>
public sealed record ExistingMarker(int TagId, double Start);

/// <summary>What the rules say about one of the site's markers.</summary>
public enum Verdict
{
    Good,
    /// <summary>Has an excluded word, or none of the wanted ones.</summary>
    Excluded,
    /// <summary>The same tag less than 15 seconds after another one.</summary>
    Repeat,
    /// <summary>At the very start, which is the site's placeholder for "no time", or without a name.</summary>
    NoTime,
    /// <summary>Past the end of the video.</summary>
    Late,
}

/// <summary>Decides which of the site's markers to add. The rules are those of the Stash plugin.</summary>
public static partial class Markers
{
    /// <summary>Markers with the same tag this close together count as one.</summary>
    public const double SameWithinSeconds = 15;

    [GeneratedRegex(@"[^\w\s]")]
    private static partial Regex Punctuation();

    public static IReadOnlyList<string> ParseWords(string? text)
        => [.. (text ?? "").Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
            .Select(word => word.ToLowerInvariant()).Distinct()];

    /// <summary>
    /// A word also covers its endings of up to three letters ("kiss" leaves out "kissing"), but only from four letters
    /// on; a shorter word has to match exactly. Several words together are looked for as they stand.
    /// </summary>
    public static bool HasWord(string tag, IReadOnlyList<string> words)
    {
        var parts = Punctuation().Replace(tag.ToLowerInvariant(), "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        return words.Any(word => word.Contains(' ') ? tag.Contains(word, StringComparison.OrdinalIgnoreCase) : parts.Any(part => part == word
            || (word.Length >= 4 && part.StartsWith(word, StringComparison.Ordinal) && part.Length - word.Length <= 3)));
    }

    /// <summary>All the markers in order, each with what the rules say about it.</summary>
    /// <param name="onlyWords">When there are any, a marker needs one of them.</param>
    /// <param name="duration">The video's length in seconds, or 0 when it is not known.</param>
    public static List<(Marker Marker, Verdict Verdict)> Judge(IEnumerable<Marker> markers, IReadOnlyList<string> excludedWords,
        IReadOnlyList<string> onlyWords, double duration)
    {
        var judged = new List<(Marker Marker, Verdict Verdict)>();
        foreach (var marker in markers.Where(m => double.IsFinite(m.Start)).OrderBy(m => m.Start))
        {
            var end = marker.End is { } e && double.IsFinite(e) && e > marker.Start ? duration > 0 ? Math.Min(e, duration) : e : (double?)null;
            var verdict = string.IsNullOrWhiteSpace(marker.Tag) || marker.Start <= 0 ? Verdict.NoTime
                : duration > 0 && marker.Start >= duration ? Verdict.Late
                : HasWord(marker.Tag, excludedWords) || (onlyWords.Count > 0 && !HasWord(marker.Tag, onlyWords)) ? Verdict.Excluded
                : judged.Any(j => j.Verdict == Verdict.Good && marker.Start - j.Marker.Start < SameWithinSeconds
                    && string.Equals(j.Marker.Tag, marker.Tag, StringComparison.OrdinalIgnoreCase)) ? Verdict.Repeat
                : Verdict.Good;
            judged.Add((marker with { End = end }, verdict));
        }
        return judged;
    }

    public static bool IsNew(int tagId, double start, IEnumerable<ExistingMarker> existing)
        => !existing.Any(e => e.TagId == tagId && Math.Abs(e.Start - start) < SameWithinSeconds);
}
