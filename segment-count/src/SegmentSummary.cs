namespace SegmentCount;

// No Cove types here, so the tests compile this file on its own.
public sealed record SegmentRow(int VideoId, int Id, double StartSec, double? EndSec, string? Title, string? TagName, string? Kind);

public sealed record ListedSegment(int Id, double StartSec, double? EndSec, string Label);

public sealed record VideoSegments(int Id, int Count, List<ListedSegment> Segments);

public static class SegmentSummary
{
    /// <summary>The most segments listed per video in the card's popover; the count covers all of them.</summary>
    public const int MaxListedPerVideo = 50;

    /// <summary>One entry per asked-for video, in the order asked, with its segments sorted by start.</summary>
    public static List<VideoSegments> Summarize(IReadOnlyList<int> ids, IEnumerable<SegmentRow> rows)
    {
        var byVideo = rows.GroupBy(r => r.VideoId).ToDictionary(g => g.Key, g => g.ToList());
        return ids.Select(id =>
        {
            var list = byVideo.GetValueOrDefault(id) ?? [];
            var listed = list
                .OrderBy(r => r.StartSec).ThenBy(r => r.Id)
                .Take(MaxListedPerVideo)
                .Select(r => new ListedSegment(r.Id, r.StartSec, r.EndSec, Label(r)))
                .ToList();
            return new VideoSegments(id, list.Count, listed);
        }).ToList();
    }

    /// <summary>The segment's title, else its tag, else its kind ("Face"), else "Segment".</summary>
    public static string Label(SegmentRow row)
    {
        if (!string.IsNullOrWhiteSpace(row.Title)) return row.Title.Trim();
        if (!string.IsNullOrWhiteSpace(row.TagName)) return row.TagName.Trim();
        if (!string.IsNullOrWhiteSpace(row.Kind))
        {
            var kind = row.Kind.Trim();
            return char.ToUpperInvariant(kind[0]) + kind[1..];
        }
        return "Segment";
    }
}
