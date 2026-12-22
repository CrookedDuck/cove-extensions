using System.Text.Json.Nodes;
using TagThumbnails;
using Xunit;

public class RankingTests
{
    private static readonly DateTime T0 = new(2025, 1, 1, 0, 0, 0, DateTimeKind.Utc);

    private static Source V(int id, int? rating = null, int plays = 0, int likes = 0, double watched = 0, DateTime? last = null, int addedDay = 0) =>
        new("video", id, rating, plays, likes, watched, last, T0.AddDays(addedDay));

    private static List<int> Ids(IEnumerable<Source> s) => s.Select(x => x.Id).ToList();

    [Fact]
    public void BestPutsAHighRatingFirstAndALowRatingBelowUnrated()
    {
        var order = Ranking.Order([V(1), V(2, rating: 100), V(3, rating: 20), V(4, plays: 3)], Ranks.Best);
        Assert.Equal([2, 4, 1, 3], Ids(order));
    }

    [Fact]
    public void BestLetsManyLikesOutweighAMiddlingRating()
    {
        var order = Ranking.Order([V(1, rating: 60), V(2, rating: 40, likes: 10, plays: 20)], Ranks.Best);
        Assert.Equal(2, order[0].Id);
    }

    [Fact]
    public void RatingPutsUnratedAfterRated()
    {
        var order = Ranking.Order([V(1, likes: 50), V(2, rating: 20), V(3, rating: 80)], Ranks.Rating);
        Assert.Equal([3, 2, 1], Ids(order));
    }

    [Fact]
    public void PlaysLikesWatchedRecentAndNewestSortByTheirSignal()
    {
        Assert.Equal(2, Ranking.Order([V(1, plays: 1), V(2, plays: 9)], Ranks.Plays)[0].Id);
        Assert.Equal(1, Ranking.Order([V(1, likes: 4), V(2, likes: 2)], Ranks.Likes)[0].Id);
        Assert.Equal(2, Ranking.Order([V(1, watched: 60), V(2, watched: 6000)], Ranks.Watched)[0].Id);
        Assert.Equal(1, Ranking.Order([V(1, last: T0.AddDays(5)), V(2, last: T0)], Ranks.Recent)[0].Id);
        Assert.Equal(2, Ranking.Order([V(1, addedDay: 1), V(2, addedDay: 9)], Ranks.Newest)[0].Id);
    }

    [Fact]
    public void RandomIsStableForASeed()
    {
        var sources = Enumerable.Range(1, 20).Select(i => V(i)).ToList();
        Assert.Equal(Ids(Ranking.Order(sources, Ranks.Random, 7)), Ids(Ranking.Order(sources.AsEnumerable().Reverse(), Ranks.Random, 7)));
        Assert.NotEqual(Ids(Ranking.Order(sources, Ranks.Random, 7)), Ids(Ranking.Order(sources, Ranks.Random, 8)));
    }

    [Fact]
    public void UnknownRankIsBest() => Assert.Equal(Ranks.Best, Ranks.Normalize("bogus"));

    [Fact]
    public void SegmentPickPrefersYourOwnThenConfidentThenLong()
    {
        var picked = Segments.Pick([
            new TaggedSegment(1, 9, 5, 10, 20, "ai", 0.99f),
            new TaggedSegment(2, 9, 5, 50, 52, "user", null),
            new TaggedSegment(3, 9, 5, 70, 140, "user", null),
        ]);
        Assert.Equal(3, picked!.Id);
        Assert.Equal(1, Segments.Pick([new TaggedSegment(1, 9, 5, 0, 5, "ai", 0.9f), new TaggedSegment(2, 9, 5, 0, 60, "ai", 0.5f)])!.Id);
        Assert.Null(Segments.Pick([]));
    }

    [Fact]
    public void DescendantsFollowTheTreeAndSurviveLoops()
    {
        var d = Hierarchy.Descendants([(1, 2), (2, 3), (3, 1), (4, 5)], [1, 4, 6]);
        Assert.Equal([2, 3], d[1].Order());
        Assert.Equal([5], d[4].Order());
        Assert.Empty(d[6]);
    }

    [Fact]
    public void PictureOfTellsOursFromYours()
    {
        var ours = new HashSet<string> { "x" };
        Assert.Equal("none", Candidates.PictureOf(null, null, ours));
        Assert.Equal("scraped", Candidates.PictureOf(null, "s", ours));
        Assert.Equal("ours", Candidates.PictureOf("x", "s", ours));
        Assert.Equal("own", Candidates.PictureOf("y", null, ours));
    }

    [Fact]
    public void TitleFallsBackToTheFileName()
    {
        Assert.Equal("My clip", Candidates.TitleOf(null, "/media/a/My clip.mp4", "Video 1"));
        Assert.Equal("Video 1", Candidates.TitleOf(" ", null, "Video 1"));
    }

    [Fact]
    public void RunsKeepTheNewestAndOurBlobsSkipUndone()
    {
        var runs = RunStore.SaveRun([], JsonNode.Parse("""{"id":"a","items":[{"tagId":1,"blobId":"b1"}]}""")!.AsObject());
        runs = RunStore.SaveRun(runs, JsonNode.Parse("""{"id":"b","items":[{"tagId":2,"blobId":"b2","undone":true},{"tagId":3,"blobId":"b3"}]}""")!.AsObject());
        runs = RunStore.SaveRun(runs, JsonNode.Parse("""{"id":"a","undone":true,"items":[{"tagId":1,"blobId":"b1"}]}""")!.AsObject());
        Assert.Equal(["a", "b"], runs.Select(r => r!["id"]!.GetValue<string>()));
        Assert.Equal(["b3"], RunStore.OurBlobs(runs));
    }

    [Fact]
    public void ResolutionUsesTheShorterSideAndLetsUnknownSizesThrough()
    {
        Assert.Equal(1080, Resolution.ShortSide(1920, 1080));
        Assert.Equal(1080, Resolution.ShortSide(1080, 1920));
        Assert.Equal(0, Resolution.ShortSide(0, 720));
        Assert.True(Resolution.Passes(720, 720));
        Assert.False(Resolution.Passes(480, 720));
        Assert.True(Resolution.Passes(0, 1080));
        Assert.True(Resolution.Passes(360, 0));
    }

    [Fact]
    public void SlotsKeepRoomForImagesInRankOrder()
    {
        string[] ranked = ["v1", "v2", "v3", "v4", "i1", "v5", "i2", "i3"];
        bool IsImage(string x) => x.StartsWith('i');
        Assert.Equal(["v1", "v2", "i1", "i2"], Slots.Take(ranked, 4, 2, IsImage));
        Assert.Equal(["v1", "v2", "v3", "v4"], Slots.Take(ranked, 4, 0, IsImage));
        Assert.Equal(["v1", "v2", "v3", "v4", "i1"], Slots.Take(ranked, 5, 1, IsImage));
        Assert.Equal(["v1", "i1"], Slots.Take(["v1", "v2", "i1"], 2, 5, IsImage));
        Assert.Equal(["i1", "i2"], Slots.Take(["i1", "i2", "v1"], 2, 1, IsImage));
    }

    [Fact]
    public void FrameIsTakenFullSizeAtTheSegmentStart()
    {
        var args = Frames.Arguments(new Frames.Source("/media/a b.mp4", 12.5));
        Assert.Equal(["-ss", "12.5", "-i", "/media/a b.mp4"], args.Skip(4).Take(4));
        Assert.DoesNotContain(args, a => a.StartsWith("scale"));
        Assert.Equal("pipe:1", args[^1]);
        Assert.Contains(Frames.Arguments(new Frames.Source("/a.mp4", 0, 480)), a => a.StartsWith("scale='min(iw,480)'"));
    }

    [Fact]
    public async Task GrabTakesARealFrameWhenFfmpegIsThere()
    {
        var ffmpeg = Frames.Locate(null);
        if (!File.Exists(ffmpeg))
            return;
        var video = Path.Combine(Path.GetTempPath(), $"tth-{Guid.NewGuid():N}.mp4");
        var make = System.Diagnostics.Process.Start(ffmpeg, ["-v", "error", "-f", "lavfi", "-i", "testsrc=s=1920x1080:d=3", "-pix_fmt", "yuv420p", video]);
        await make!.WaitForExitAsync();
        try
        {
            var jpeg = await Frames.GrabAsync(ffmpeg, new Frames.Source(video, 1.5), CancellationToken.None);
            Assert.NotNull(jpeg);
            Assert.Equal(0xFF, jpeg![0]);
            Assert.Equal(0xD8, jpeg[1]);
            Assert.Null(await Frames.GrabAsync(ffmpeg, new Frames.Source(video + ".missing", 0), CancellationToken.None));
        }
        finally
        {
            File.Delete(video);
        }
    }
}
