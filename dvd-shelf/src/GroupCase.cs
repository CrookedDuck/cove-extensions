namespace DvdShelf;

/// <summary>What a group's case shows beyond the list's own data: whether it has a back cover, and its running time.</summary>
public sealed record GroupCase(int Id, bool Back, int? Duration);

/// <summary>One timed item of a group: a whole video (its length) or a range of one (start to end).</summary>
public sealed record TimedItem(int GroupId, bool Range, double? StartSec, double? EndSec, double VideoSec);

public static class GroupCases
{
    /// <summary>The most groups one request may ask about (a list page shows at most a few hundred cards).</summary>
    public const int MaxGroupsPerRequest = 500;

    /// <summary>The positive ids asked for, each once, in the order asked, at most <see cref="MaxGroupsPerRequest"/>.</summary>
    public static List<int> NormalizeIds(IEnumerable<int>? ids) =>
        (ids ?? []).Where(id => id > 0).Distinct().Take(MaxGroupsPerRequest).ToList();

    /// <summary>
    /// The running time in whole seconds: the group's own Duration when it has one, else the length of its
    /// videos and video ranges added up, as the group page's "Play all" counts it. Null when there is none.
    /// </summary>
    public static int? Duration(int? ownSeconds, IEnumerable<TimedItem> items)
    {
        if (ownSeconds is > 0) return ownSeconds;
        var total = 0.0;
        foreach (var item in items)
        {
            if (!item.Range)
            {
                total += Math.Max(0, item.VideoSec);
                continue;
            }
            var start = Math.Max(0, item.StartSec ?? 0);
            var end = item.EndSec ?? item.VideoSec;
            if (item.VideoSec > 0) end = Math.Min(end, item.VideoSec);
            total += Math.Max(0, end - start);
        }
        var seconds = (int)Math.Round(total);
        return seconds > 0 ? seconds : null;
    }
}
