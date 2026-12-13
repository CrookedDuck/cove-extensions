using GalleryOrganizer;
using Xunit;

public class CopyPlannerTests
{
    private static readonly DateOnly May3 = new(2021, 5, 3);

    private static Fields Gallery() => new(7, May3, 0, "Jo", "ABC-1", "Beach day", [1, 2], [10, 11]);
    private static Fields Empty(bool organized = false) => new(null, null, 0, null, null, null, [], [], organized);

    [Fact]
    public void FillsEmptyImageWithDefaultFields()
    {
        var change = CopyPlanner.Plan(Gallery(), Empty(), new CopyOptions())!;
        Assert.Equal(7, change.StudioId);
        Assert.Equal(May3, change.Date);
        Assert.Equal(0, change.DatePrecision);
        Assert.Equal("Jo", change.Photographer);
        Assert.Null(change.Code);
        Assert.Null(change.Details);
        Assert.Equal([1, 2], change.AddPerformerIds);
        Assert.Equal([10, 11], change.AddTagIds);
    }

    [Fact]
    public void KeepsSetFieldsAndAddsOnlyMissingLinks()
    {
        var image = new Fields(3, new DateOnly(2020, 1, 1), 0, "Sam", null, null, [2, 5], [11]);
        var change = CopyPlanner.Plan(Gallery(), image, new CopyOptions())!;
        Assert.Null(change.StudioId);
        Assert.Null(change.Date);
        Assert.Null(change.Photographer);
        Assert.Equal([1], change.AddPerformerIds);
        Assert.Equal([10], change.AddTagIds);
    }

    [Fact]
    public void OverwriteReplacesSetFields()
    {
        var image = new Fields(3, new DateOnly(2020, 1, 1), 2, "Sam", "X", "old", [1, 2], [10, 11]);
        var change = CopyPlanner.Plan(Gallery(), image, new CopyOptions { Overwrite = true, Code = true, Details = true })!;
        Assert.Equal(7, change.StudioId);
        Assert.Equal(May3, change.Date);
        Assert.Equal(0, change.DatePrecision);
        Assert.Equal("Jo", change.Photographer);
        Assert.Equal("ABC-1", change.Code);
        Assert.Equal("Beach day", change.Details);
        Assert.Empty(change.AddPerformerIds);
    }

    [Fact]
    public void EmptyGalleryFieldsNeverClearTheImage()
    {
        var gallery = new Fields(null, null, 0, " ", null, null, [], []);
        var image = new Fields(3, May3, 0, "Sam", "X", "old", [1], [10]);
        Assert.Null(CopyPlanner.Plan(gallery, image, new CopyOptions { Overwrite = true, Code = true, Details = true }));
    }

    [Fact]
    public void NothingToDoWhenImageAlreadyMatches()
        => Assert.Null(CopyPlanner.Plan(Gallery(), Gallery(), new CopyOptions { Code = true, Details = true, Overwrite = true }));

    [Fact]
    public void SkipsOrganizedImagesUnlessTurnedOff()
    {
        Assert.Null(CopyPlanner.Plan(Gallery(), Empty(organized: true), new CopyOptions()));
        Assert.NotNull(CopyPlanner.Plan(Gallery(), Empty(organized: true), new CopyOptions { SkipOrganized = false }));
    }

    [Fact]
    public void FieldsSwitchedOffAreLeftAlone()
    {
        var options = new CopyOptions { Performers = false, Tags = false, Studio = false, Date = false, Photographer = false };
        Assert.Null(CopyPlanner.Plan(Gallery(), Empty(), options));
    }

    [Fact]
    public void BadSavedSettingsFallBackToDefaults()
    {
        Assert.True(GalleryOptions.Parse("{not json").Copy.Performers);
        Assert.False(GalleryOptions.Parse(null).Copy.Overwrite);
        Assert.True(GalleryOptions.Parse("{\"copy\":{\"overwrite\":true}}").Copy.Overwrite);
    }
}
