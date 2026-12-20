using DvdShelf;
using Xunit;

public class GroupCaseTests
{
    [Fact]
    public void NormalizeIds_keeps_positive_ids_once_in_order()
    {
        Assert.Equal([3, 1, 7], GroupCases.NormalizeIds([3, 0, 1, -2, 3, 7, 1]));
    }

    [Fact]
    public void NormalizeIds_accepts_no_ids()
    {
        Assert.Empty(GroupCases.NormalizeIds(null));
    }

    [Fact]
    public void NormalizeIds_caps_one_request()
    {
        var ids = GroupCases.NormalizeIds(Enumerable.Range(1, 2000));
        Assert.Equal(GroupCases.MaxGroupsPerRequest, ids.Count);
        Assert.Equal(1, ids[0]);
    }

    [Fact]
    public void Duration_prefers_the_groups_own()
    {
        Assert.Equal(6720, GroupCases.Duration(6720, [new TimedItem(1, false, null, null, 100)]));
    }

    [Fact]
    public void Duration_adds_up_videos_and_ranges()
    {
        TimedItem[] items =
        [
            new(1, false, null, null, 3000.4),
            new(1, true, 60, 660, 5000),      // 10 minutes of a longer video
            new(1, true, 4900, null, 5000),   // to the end: 100 s
            new(1, true, 4950, 9000, 5000),   // past the end: cut at the video's end
        ];
        Assert.Equal(3000 + 600 + 100 + 50, GroupCases.Duration(null, items));
    }

    [Fact]
    public void Duration_is_none_without_timed_items()
    {
        Assert.Null(GroupCases.Duration(0, []));
        Assert.Null(GroupCases.Duration(null, [new TimedItem(1, false, null, null, 0)]));
    }
}
