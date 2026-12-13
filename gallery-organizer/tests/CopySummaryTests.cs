using GalleryOrganizer;
using Xunit;

public class CopySummaryTests
{
    private static GalleryResult Beach(int updated = 3) => new(1, "Beach Day", 4, updated)
    {
        Fields = new() { ["tags"] = 3, ["performers"] = 2, ["studio"] = 1 },
    };

    [Fact]
    public void ListsChangedFieldsInAFixedOrder()
        => Assert.Equal("Updated 3 of 4 images in “Beach Day” (performers on 2, tags on 3, studio on 1). Images marked organized are left alone.",
            CopySummary.Describe([Beach()], new CopyOptions()));

    [Fact]
    public void DryRunSaysNothingWasSaved()
        => Assert.Equal("Dry run, nothing was saved. Would update 3 of 4 images in “Beach Day” (performers on 2, tags on 3, studio on 1).",
            CopySummary.Describe([Beach()], new CopyOptions { DryRun = true, SkipOrganized = false }));

    [Fact]
    public void NothingToChangeAndMissingGallery()
    {
        Assert.Equal("Nothing to change on the 4 images in “Beach Day”.",
            CopySummary.Describe([new GalleryResult(1, "Beach Day", 4, 0)], new CopyOptions { SkipOrganized = false }));
        Assert.Equal("There are no images in the gallery.",
            CopySummary.Describe([new GalleryResult(1, null, 0, 0)], new CopyOptions()));
        Assert.Equal("The gallery no longer exists.", CopySummary.Describe([], new CopyOptions()));
    }
}
