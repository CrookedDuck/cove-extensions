using SegmentCount;
using Xunit;
using Row = SegmentCount.SegmentRow;

public class SummarizeTests
{
    [Fact]
    public void EveryAskedVideoGetsAnEntryInOrder()
    {
        var rows = new[]
        {
            new Row(2, 10, 90, 95, null, "Kissing", "tag"),
            new Row(2, 11, 15, null, "Intro", null, "user"),
            new Row(1, 12, 5, 6, null, null, "face"),
        };
        var result = SegmentSummary.Summarize([3, 2, 1], rows);
        Assert.Equal([3, 2, 1], result.Select(v => v.Id));
        Assert.Equal([0, 2, 1], result.Select(v => v.Count));
        Assert.Equal(["Intro", "Kissing"], result[1].Segments.Select(s => s.Label));
        Assert.Equal("Face", result[2].Segments[0].Label);
    }

    [Fact]
    public void TheListIsCappedButTheCountIsNot()
    {
        var rows = Enumerable.Range(1, 80).Select(i => new Row(1, i, 80 - i, null, null, null, null));
        var video = Assert.Single(SegmentSummary.Summarize([1], rows));
        Assert.Equal(80, video.Count);
        Assert.Equal(SegmentSummary.MaxListedPerVideo, video.Segments.Count);
        Assert.Equal(0, video.Segments[0].StartSec);
        Assert.Equal("Segment", video.Segments[0].Label);
    }
}
