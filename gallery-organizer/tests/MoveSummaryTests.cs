using GalleryOrganizer;
using Xunit;

public class MoveSummaryTests
{
    private static PlannedMove Move(int id, bool zip = false) => new(id, zip ? null : id, zip, "/lib/a", "/lib/Set", $"{id}.jpg");

    [Fact]
    public void OneGalleryDryRun()
    {
        var plan = new GalleryPlan(1, "Beach Day") { TargetFolder = "/lib/Beach Day", Moves = [Move(1), Move(2)], AlreadyThere = 1, Moved = 2,
            Skipped = [new SkippedFile(3, "/lib/a/3.jpg", "the image is in 2 galleries")] };
        Assert.Equal("Dry run, nothing was moved. Would move 2 image files of “Beach Day” to /lib/Beach Day. 1 file was already there. "
            + "Left 1 file where it is: 1 because the image is in 2 galleries.", MoveSummary.Describe([plan], dryRun: true));
    }

    [Fact]
    public void ZipGallery()
    {
        var plan = new GalleryPlan(1, "Holiday") { TargetFolder = "/lib/Holiday", Moves = [Move(9, zip: true)], Moved = 1 };
        Assert.Equal("Moved the zip of “Holiday” to /lib/Holiday.", MoveSummary.Describe([plan], dryRun: false));
    }

    [Fact]
    public void AlreadyInPlace()
    {
        var plan = new GalleryPlan(1, null) { TargetFolder = "/lib/Set", AlreadyThere = 4 };
        Assert.Equal("Gallery 1 is already in /lib/Set.", MoveSummary.Describe([plan], dryRun: false));
    }

    [Fact]
    public void Problem()
    {
        var plan = new GalleryPlan(1, "Set") { Problem = "the template gives no folder name for this gallery" };
        Assert.Equal("“Set” was left alone: the template gives no folder name for this gallery.", MoveSummary.Describe([plan], dryRun: false));
    }

    [Fact]
    public void SeveralGalleries()
    {
        GalleryPlan[] plans =
        [
            new(1, "A") { Moves = [Move(1), Move(2)], Moved = 2 },
            new(2, "B") { AlreadyThere = 3 },
            new(3, "C") { Problem = "not marked organized", SkippedUnorganized = true },
            new(4, "D") { Problem = "the template gives no folder name for this gallery" },
        ];
        Assert.Equal("Moved 2 files of 1 gallery. 1 gallery is already in place. Skipped 1 gallery not marked organized. "
            + "Left 1 gallery alone: “D” (the template gives no folder name for this gallery).", MoveSummary.Describe(plans, dryRun: false));
    }

    [Fact]
    public void GalleriesMissingTokensAreCountedTogether()
    {
        GalleryPlan[] plans =
        [
            new(1, "A") { Moves = [Move(1)], Moved = 1 },
            new(2, "B") { Problem = "it has no studio", MissingTokens = true },
            new(3, "C") { Problem = "it has no studio", MissingTokens = true },
            new(4, "D") { Problem = "it has no date", MissingTokens = true },
        ];
        Assert.Equal("Would move 1 file of 1 gallery. Skipped 3 galleries missing a value the template needs (2 have no studio, 1 has no date).",
            MoveSummary.Describe(plans, dryRun: true)[("Dry run, nothing was moved. ".Length)..]);
    }

    [Fact]
    public void JournalKeepsTheLastRuns()
    {
        var runs = Enumerable.Range(0, JournalStore.Keep + 5).Select(i => new RunJournal { Galleries = i }).ToList();
        var kept = JournalStore.Parse(JournalStore.Serialize(runs));
        Assert.Equal(JournalStore.Keep, kept.Count);
        Assert.Equal(JournalStore.Keep + 4, kept[^1].Galleries);
    }
}
