using System.Text.RegularExpressions;

namespace TimestampTrade;

/// <summary>A marker as timestamp.trade has it. <paramref name="End"/> is null when the site gives none.</summary>
public sealed record Marker(double Start, double? End, string Tag, string Title);

/// <summary>A marker already on the video.</summary>
public sealed record ExistingMarker(int TagId, double Start);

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
    public static bool Excluded(string tag, IReadOnlyList<string> words)
    {
        var parts = Punctuation().Replace(tag.ToLowerInvariant(), "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        return words.Any(word => word.Contains(' ') ? tag.Contains(word, StringComparison.OrdinalIgnoreCase) : parts.Any(part => part == word
            || (word.Length >= 4 && part.StartsWith(word, StringComparison.Ordinal) && part.Length - word.Length <= 3)));
    }

    /// <summary>
    /// The markers worth adding, in order. Leaves out markers without a name, at the very start (the site's placeholder
    /// for "no time"), past the end of the video, excluded by a word, or repeating the same tag within 15 seconds.
    /// </summary>
    /// <param name="duration">The video's length in seconds, or 0 when it is not known.</param>
    public static List<Marker> Pick(IEnumerable<Marker> markers, IReadOnlyList<string> excludedWords, double duration)
    {
        var picked = new List<Marker>();
        foreach (var marker in markers.OrderBy(m => m.Start))
        {
            if (string.IsNullOrWhiteSpace(marker.Tag) || !double.IsFinite(marker.Start) || marker.Start <= 0
                || (duration > 0 && marker.Start >= duration) || Excluded(marker.Tag, excludedWords))
                continue;
            if (picked.Any(p => marker.Start - p.Start < SameWithinSeconds && string.Equals(p.Tag, marker.Tag, StringComparison.OrdinalIgnoreCase)))
                continue;
            var end = marker.End is { } e && double.IsFinite(e) && e > marker.Start ? duration > 0 ? Math.Min(e, duration) : e : (double?)null;
            picked.Add(marker with { End = end });
        }
        return picked;
    }

    public static bool IsNew(int tagId, double start, IEnumerable<ExistingMarker> existing)
        => !existing.Any(e => e.TagId == tagId && Math.Abs(e.Start - start) < SameWithinSeconds);
}
