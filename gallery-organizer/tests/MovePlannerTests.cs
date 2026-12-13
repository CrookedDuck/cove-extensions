using GalleryOrganizer;
using Xunit;

public class MovePlannerTests
{
    private static readonly string[] Roots = ["/lib/images", "/lib/other"];

    private static GallerySource Gallery(string? title, params FileRef[] files)
        => new(new GalleryValues(1, title, "loose"), Organized: true, FolderPath: "/lib/images/loose", Zip: null, Files: files);

    private static GalleryPlan Plan(GallerySource source, FolderOptions? options = null, Func<string, bool>? occupied = null)
        => MovePlanner.Plan(source, options ?? new FolderOptions(), Roots, occupied ?? (_ => false));

    [Fact]
    public void MovesEveryFileIntoTheGalleryFolderKeepingItsName()
    {
        var plan = Plan(Gallery("Beach Day",
            new FileRef(10, 100, "/lib/images/loose", "IMG_0001.jpg"),
            new FileRef(11, 101, "/lib/images/loose/sub", "IMG_0002.jpg")));
        Assert.Null(plan.Problem);
        Assert.Equal("/lib/images/Beach Day", plan.TargetFolder);
        Assert.Equal(["/lib/images/Beach Day/IMG_0001.jpg", "/lib/images/Beach Day/IMG_0002.jpg"], plan.Moves.Select(m => m.To));
        Assert.Equal("/lib/images/loose/IMG_0001.jpg", plan.Moves[0].From);
    }

    [Fact]
    public void FilesStayInTheirOwnLibraryUnlessUnderIsSet()
    {
        var source = Gallery("Set", new FileRef(10, 100, "/lib/other/x", "a.jpg"));
        Assert.Equal("/lib/other/Set", Plan(source).TargetFolder);
        Assert.Equal("/lib/images/Set", Plan(source, new FolderOptions { Under = "/lib/images/" }).TargetFolder);
    }

    [Fact]
    public void FilesAlreadyInPlaceAreCounted()
    {
        var plan = Plan(Gallery("Set",
            new FileRef(10, 100, "/lib/images/Set", "a.jpg"),
            new FileRef(11, 101, "/lib/images/loose", "b.jpg")));
        Assert.Equal(1, plan.AlreadyThere);
        Assert.Single(plan.Moves);
    }

    [Fact]
    public void ImagesInSeveralGalleriesStayWhereTheyAre()
    {
        var plan = Plan(Gallery("Set",
            new FileRef(10, 100, "/lib/images/loose", "a.jpg", Galleries: 2),
            new FileRef(11, 101, "/lib/images/loose", "b.jpg")));
        Assert.Equal(["b.jpg"], plan.Moves.Select(m => m.Basename));
        Assert.Equal("the image is in 2 galleries", Assert.Single(plan.Skipped).Reason);
    }

    [Fact]
    public void AnImageInSeveralGalleriesMovesWithTheGalleryWhoseFolderItIsIn()
    {
        var plan = Plan(Gallery("Set", new FileRef(10, 100, "/lib/images/loose", "a.jpg", Galleries: 2, InGalleryFolder: true)));
        Assert.Equal(["a.jpg"], plan.Moves.Select(m => m.Basename));
        Assert.Empty(plan.Skipped);
    }

    [Fact]
    public void NameCollisionsAreSkippedNotRenamed()
    {
        var plan = Plan(Gallery("Set",
                new FileRef(10, 100, "/lib/images/a", "1.jpg"),
                new FileRef(11, 101, "/lib/images/b", "1.jpg"),
                new FileRef(12, 102, "/lib/images/c", "2.jpg")),
            occupied: path => path == "/lib/images/Set/2.jpg");
        Assert.Equal([10], plan.Moves.Select(m => m.FileId));
        Assert.Equal(["another file of this gallery has the same name", "a file with that name is already in the new folder"],
            plan.Skipped.Select(s => s.Reason));
    }

    [Fact]
    public void ZipGalleriesMoveTheirZip()
    {
        var zip = new GallerySource(new GalleryValues(2, null, "holiday"), true, null,
            new FileRef(50, null, "/lib/images/zips", "holiday.zip"), []);
        var plan = Plan(zip);
        var move = Assert.Single(plan.Moves);
        Assert.True(move.IsZip);
        Assert.Equal("/lib/images/holiday/holiday.zip", move.To);
    }

    [Fact]
    public void FilesOutsideTheLibrariesAreLeftAlone()
    {
        var plan = Plan(Gallery("Set", new FileRef(10, 100, "/elsewhere", "a.jpg")));
        Assert.Equal("it isn't inside one of Cove's library folders", Assert.Single(plan.Skipped).Reason);
        Assert.Empty(plan.Moves);
    }

    [Fact]
    public void GalleriesWithoutAFolderNameAreLeftAlone()
    {
        var plan = Plan(Gallery("Set", new FileRef(10, 100, "/lib/images/a", "1.jpg")), new FolderOptions { Template = "$studio", SkipMissingTokens = false });
        Assert.Equal("the template gives no folder name for this gallery", plan.Problem);
        Assert.Empty(plan.Moves);
    }

    [Fact]
    public void GalleriesMissingARequiredTokenAreSkipped()
    {
        var source = Gallery("Set", new FileRef(10, 100, "/lib/images/a", "1.jpg"));
        var plan = Plan(source, new FolderOptions { Template = "$studio/$gallery" });
        Assert.True(plan.MissingTokens);
        Assert.Equal("it has no studio", plan.Problem);
        Assert.Empty(plan.Moves);

        var both = Plan(source, new FolderOptions { Template = "$studio/$year/$date $gallery" });
        Assert.Equal("it has no studio and no date", both.Problem);
    }

    [Fact]
    public void TokensInGroupsStayOptional()
    {
        var plan = Plan(Gallery("Set", new FileRef(10, 100, "/lib/images/a", "1.jpg")), new FolderOptions { Template = "{$studio/}$gallery" });
        Assert.Null(plan.Problem);
        Assert.Equal("/lib/images/Set", plan.TargetFolder);
    }

    [Fact]
    public void MissingTokensCanBeAllowed()
    {
        var plan = Plan(Gallery("Set", new FileRef(10, 100, "/lib/images/a", "1.jpg")),
            new FolderOptions { Template = "$studio/$gallery", SkipMissingTokens = false });
        Assert.Equal("/lib/images/Set", plan.TargetFolder);
    }

    [Fact]
    public void OnlyOrganizedGalleries()
    {
        var source = Gallery("Set", new FileRef(10, 100, "/lib/images/a", "1.jpg")) with { Organized = false };
        var plan = Plan(source, new FolderOptions { OnlyOrganizedGalleries = true });
        Assert.True(plan.SkippedUnorganized);
        Assert.Empty(plan.Moves);
    }

    [Theory]
    [InlineData("/lib/images/a", "/lib/images")]
    [InlineData("/lib/images", "/lib/images")]
    [InlineData("/lib/imagesX/a", null)]
    public void ContainingRootRespectsFolderBoundaries(string path, string? root)
        => Assert.Equal(root, PathText.ContainingRoot(path, Roots));
}

public class KeepFoldersTests
{
    private static readonly string[] Roots = ["/data/media/images"];

    private static GalleryPlan Plan(int keep, string template, params FileRef[] files)
        => MovePlanner.Plan(
            new GallerySource(new GalleryValues(1, "Red Dress", "set", Studio: "Sunset Studios"), true, null, null, files),
            new FolderOptions { KeepFolders = keep, Template = template }, Roots, _ => false);

    [Fact]
    public void KeepsThePerformerFolderAndStartsBelowIt()
    {
        var plan = Plan(1, "$studio/$gallery",
            new FileRef(10, 100, "/data/media/images/Anna/2021/old set", "1.jpg"),
            new FileRef(11, 101, "/data/media/images/Anna/2021/old set/more", "2.jpg"));
        Assert.Equal("/data/media/images/Anna/Sunset Studios/Red Dress", plan.TargetFolder);
        Assert.All(plan.Moves, m => Assert.Equal("/data/media/images/Anna/Sunset Studios/Red Dress", m.ToFolder));
    }

    [Fact]
    public void EachPerformerFolderKeepsItsOwnFiles()
    {
        var plan = Plan(1, "$gallery",
            new FileRef(10, 100, "/data/media/images/Anna/x", "1.jpg"),
            new FileRef(11, 101, "/data/media/images/Bea/y", "2.jpg"));
        Assert.Equal(["/data/media/images/Anna/Red Dress/1.jpg", "/data/media/images/Bea/Red Dress/2.jpg"], plan.Moves.Select(m => m.To));
    }

    [Fact]
    public void FilesNotDeepEnoughStay()
    {
        var plan = Plan(2, "$gallery", new FileRef(10, 100, "/data/media/images/Anna", "1.jpg"));
        Assert.Equal("it isn't 2 folders deep inside the library folder", Assert.Single(plan.Skipped).Reason);
    }

    [Fact]
    public void FilesInThePerformerFolderItselfMoveBelowIt()
    {
        var plan = Plan(1, "$gallery", new FileRef(10, 100, "/data/media/images/Anna", "1.jpg"));
        Assert.Equal("/data/media/images/Anna/Red Dress/1.jpg", Assert.Single(plan.Moves).To);
    }
}
