using GalleryOrganizer;
using Xunit;

public class SummaryTests
{
    private static GalleryRun Beach(bool copy = true, bool move = true) => new(1, "Beach Day")
    {
        Copy = copy ? new GalleryResult(1, "Beach Day", 4, 3) { Fields = new() { ["performers"] = 3 } } : null,
        Move = move ? new GalleryPlan(1, "Beach Day")
        {
            TargetFolder = "/lib/Sunset/Beach Day",
            Moves = [new PlannedMove(10, 100, false, "/lib/a", "/lib/Sunset/Beach Day", "1.jpg")],
            Moved = 1,
        } : null,
    };

    private static GalleryOptions Options(bool copy = true, bool move = true)
        => new GalleryOptions { CopyToImages = copy, MoveToFolders = move, Copy = new CopyOptions { SkipOrganized = false } }.Normalized();

    [Fact]
    public void CopiesThenMoves()
        => Assert.Equal("Updated 3 of 4 images in “Beach Day” (performers on 3). Moved 1 image file of “Beach Day” to /lib/Sunset/Beach Day.",
            Summary.Describe([Beach()], Options(), dryRun: false));

    [Fact]
    public void DryRunSaysSoOnce()
        => Assert.Equal("Dry run, nothing was changed. Would update 3 of 4 images in “Beach Day” (performers on 3). "
            + "Would move 1 image file of “Beach Day” to /lib/Sunset/Beach Day.",
            Summary.Describe([Beach()], Options(), dryRun: true));

    [Fact]
    public void OnlyTheStepsTurnedOn()
    {
        Assert.Equal("Moved 1 image file of “Beach Day” to /lib/Sunset/Beach Day.",
            Summary.Describe([Beach(copy: false)], Options(copy: false), dryRun: false));
        Assert.StartsWith("Copy to images and Move to folders are both turned off",
            Summary.Describe([Beach(false, false)], Options(false, false), dryRun: false));
    }

    [Fact]
    public void ReportsGalleriesSkippedForNotBeingOrganized()
    {
        Assert.Equal("“Garden” is not marked organized, so nothing was changed.",
            Summary.Describe([new GalleryRun(2, "Garden", SkippedUnorganized: true)], Options(), dryRun: false));
        Assert.Equal("None of the 2 galleries is marked organized, so nothing was changed.",
            Summary.Describe([new GalleryRun(2, null, true), new GalleryRun(3, null, true)], Options(), dryRun: false));
        Assert.EndsWith("Skipped 1 gallery not marked organized.",
            Summary.Describe([Beach(), new GalleryRun(2, "Garden", true)], Options(), dryRun: false));
    }

    [Fact]
    public void OptionsDefaultToOrganizedGalleriesBothStepsAndDryRun()
    {
        var options = GalleryOptions.Parse(null);
        Assert.True(options.OnlyOrganizedGalleries && options.CopyToImages && options.MoveToFolders && options.DryRun);
        Assert.True(options.Folders.OnlyOrganizedGalleries);
        var parsed = GalleryOptions.Parse("""{"dryRun":false,"onlyOrganizedGalleries":false,"folders":{"template":"$studio","tokenCase":"KEBAB"}}""");
        Assert.False(parsed.Copy.DryRun);
        Assert.False(parsed.Folders.OnlyOrganizedGalleries);
        Assert.Equal("kebab", parsed.Folders.TokenCase);
        Assert.Equal("$studio", parsed.Folders.Template);
    }

    [Fact]
    public void LaterBatchesJoinTheirRun()
    {
        var runs = new List<RunJournal>();
        var first = new RunJournal { Galleries = 2, Moves = [new JournalMove(1, false, "/a", "/b", "1.jpg")] };
        JournalStore.Add(runs, first, null);
        JournalStore.Add(runs, new RunJournal { Galleries = 1, Moves = [new JournalMove(2, false, "/a", "/c", "2.jpg")] }, first.Id);
        Assert.Single(runs);
        Assert.Equal(3, runs[0].Galleries);
        Assert.Equal(2, runs[0].Moves.Count);
        JournalStore.Add(runs, new RunJournal(), "someone-else");
        Assert.Equal(2, runs.Count);
    }
}
