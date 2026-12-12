using GalleryCopy;
using Xunit;

public class SummaryTests
{
    private static GalleryResult Beach(int updated = 3) => new(1, "Beach Day", 4, updated)
    {
        Fields = new() { ["tags"] = 3, ["performers"] = 2, ["studio"] = 1 },
    };

    [Fact]
    public void ListsChangedFieldsInAFixedOrder()
        => Assert.Equal("Updated 3 of 4 images in “Beach Day” (performers on 2, tags on 3, studio on 1). Images marked organized are left alone.",
            Summary.Describe([Beach()], new CopyOptions()));

    [Fact]
    public void DryRunSaysNothingWasSaved()
        => Assert.Equal("Dry run, nothing was saved. Would update 3 of 4 images in “Beach Day” (performers on 2, tags on 3, studio on 1).",
            Summary.Describe([Beach()], new CopyOptions { DryRun = true, SkipOrganized = false }));

    [Fact]
    public void ReportsGalleriesSkippedForNotBeingOrganized()
    {
        var options = new CopyOptions { OnlyOrganizedGalleries = true, SkipOrganized = false };
        Assert.Equal("“Garden” is not marked organized, so nothing was copied.",
            Summary.Describe([new GalleryResult(2, "Garden", 0, 0, SkippedUnorganized: true)], options));
        Assert.Equal("None of the 2 galleries is marked organized, so nothing was copied.",
            Summary.Describe([new GalleryResult(2, null, 0, 0, true), new GalleryResult(3, null, 0, 0, true)], options));
        Assert.Equal("Updated 3 of 4 images in “Beach Day” (performers on 2, tags on 3, studio on 1). Skipped 1 gallery not marked organized.",
            Summary.Describe([Beach(), new GalleryResult(2, "Garden", 0, 0, true)], options));
    }

    [Fact]
    public void NothingToChangeAndMissingGallery()
    {
        Assert.Equal("Nothing to change on the 4 images in “Beach Day”.",
            Summary.Describe([new GalleryResult(1, "Beach Day", 4, 0)], new CopyOptions { SkipOrganized = false }));
        Assert.Equal("There are no images in the gallery.",
            Summary.Describe([new GalleryResult(1, null, 0, 0)], new CopyOptions()));
        Assert.Equal("The gallery no longer exists.", Summary.Describe([], new CopyOptions()));
    }
}
