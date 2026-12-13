using GalleryOrganizer;
using Xunit;

public class FolderTemplateTests
{
    private static readonly FolderOptions Defaults = new();

    private static GalleryValues Beach => new(7, "Beach Day", "2021-05 beach", "Sunset Studios", "Sunset Group",
        ["Bea", "Anna", "Cleo", "Dora"], ["outdoor", "summer"], new DateOnly(2021, 5, 3), 0, "SS-12", "Max");

    [Theory]
    [InlineData("$gallery", "Beach Day")]
    [InlineData("$studio/$gallery", "Sunset Studios/Beach Day")]
    [InlineData("$parentStudio/$studio/$year/$gallery", "Sunset Group/Sunset Studios/2021/Beach Day")]
    [InlineData("{$date }$gallery", "2021-05-03 Beach Day")]
    [InlineData("$year-$month-$day $title [$code]", "2021-05-03 Beach Day [SS-12]")]
    [InlineData("$performers/$gallery", "Bea, Anna, Cleo/Beach Day")]
    [InlineData("$performer/$gallery", "Bea/Beach Day")]
    [InlineData("$folder", "2021-05 beach")]
    [InlineData("$photographer/$id", "Max/7")]
    [InlineData("$$ $gallery", "$ Beach Day")]
    public void Renders(string template, string expected)
        => Assert.Equal(expected, FolderTemplate.RenderPath(template, Beach, Defaults));

    [Fact]
    public void EmptyGroupsDisappearAndEmptyLevelsAreDropped()
    {
        var bare = new GalleryValues(3, "Set", null);
        Assert.Equal("Set", FolderTemplate.RenderPath("$studio/{$year/}{$date - }$gallery{ ($code)}", bare, Defaults));
        Assert.Equal("Sunset Studios/2021/Beach Day", FolderTemplate.RenderPath("$studio/{$year/}$gallery", Beach, Defaults));
        Assert.Equal("Set", FolderTemplate.RenderPath("Studio $studio/$gallery", bare, Defaults));
        Assert.Equal("Images/Set", FolderTemplate.RenderPath("Images/$gallery", bare, Defaults));
        Assert.Equal("", FolderTemplate.RenderPath("$studio", bare, Defaults));
    }

    [Fact]
    public void UntitledGalleryUsesItsFolderName()
    {
        var folder = new GalleryValues(4, null, "holiday-2020");
        Assert.Equal("holiday-2020", FolderTemplate.RenderPath("$gallery", folder, Defaults));
        Assert.Equal("", FolderTemplate.RenderPath("$title", folder, Defaults));
    }

    [Fact]
    public void ValuesCannotEscapeOrSplitTheFolder()
    {
        var nasty = new GalleryValues(5, "../../etc: passwd/x?*", null, Studio: "..");
        Assert.Equal("-..-etc - passwd-x", FolderTemplate.RenderPath("$gallery", nasty, Defaults));
        Assert.Equal("", FolderTemplate.RenderPath("$studio", nasty, Defaults));
        Assert.Equal("a", FolderTemplate.RenderPath("../a/./ ", nasty, Defaults));
        Assert.Equal("Dots", FolderTemplate.RenderPath("Dots...", nasty, Defaults));
    }

    [Fact]
    public void LongNamesAreShortened()
    {
        var longTitle = new GalleryValues(6, new string('x', 300), null);
        Assert.Equal(FolderTemplate.MaxLevelLength, FolderTemplate.RenderPath("$gallery", longTitle, Defaults).Length);
    }

    [Fact]
    public void PerformerAndTagSettingsApply()
    {
        var options = new FolderOptions { Separator = " & ", PerformerLimit = 0, TagLimit = 1 };
        Assert.Equal("Bea & Anna & Cleo & Dora/outdoor", FolderTemplate.RenderPath("$performers/$tags", Beach, options));
    }

    [Fact]
    public void DatePrecisionIsKept()
    {
        var month = Beach with { DatePrecision = 1 };
        Assert.Equal("2021-05/05/", FolderTemplate.RenderPath("$date/$month/", month, Defaults) + "/");
        Assert.Equal("2021", FolderTemplate.RenderPath("$date{/$day}", Beach with { DatePrecision = 2 }, Defaults));
    }

    [Theory]
    [InlineData("$gallery", null)]
    [InlineData("$studio/{$year/}$gallery", null)]
    [InlineData("{$year", "A { has no matching }.")]
    [InlineData("{$year}/$gallery", null)]
    [InlineData("{{$year}}", "Groups { … } can't be nested.")]
    [InlineData("$year}", "A } has no matching {.")]
    [InlineData("  ", "Enter a folder template, for example $gallery.")]
    public void Validates(string template, string? error)
        => Assert.Equal(error, FolderTemplate.Validate(template));

    [Fact]
    public void UnknownTokensAreNamed()
        => Assert.StartsWith("Unknown token at “$galery”", FolderTemplate.Validate("$galery"));
}

public class TokenCaseTests
{
    private static GalleryValues Wedding => new(9, "My Big Fat Greek Wedding", null, "Sunset Studios", null, ["Bea O'Neil"], null, new DateOnly(2021, 5, 3));

    [Theory]
    [InlineData("", "Sunset Studios/My Big Fat Greek Wedding")]
    [InlineData("lower", "sunset studios/my big fat greek wedding")]
    [InlineData("upper", "SUNSET STUDIOS/MY BIG FAT GREEK WEDDING")]
    [InlineData("title", "Sunset Studios/My Big Fat Greek Wedding")]
    [InlineData("kebab", "sunset-studios/my-big-fat-greek-wedding")]
    [InlineData("snake", "sunset_studios/my_big_fat_greek_wedding")]
    public void ChangesTheCaseOfTokenValues(string tokenCase, string expected)
        => Assert.Equal(expected, FolderTemplate.RenderPath("$studio/$gallery", Wedding, new FolderOptions { TokenCase = tokenCase }));

    [Fact]
    public void LeavesTypedTextAlone()
        => Assert.Equal("Shoots/sunset-studios - 2021-05-03/bea-oneil",
            FolderTemplate.RenderPath("Shoots/$studio - $date/$performer", Wedding, new FolderOptions { TokenCase = "kebab" }));

    [Theory]
    [InlineData("MyBigFat Wedding: Part 2", "kebab", "my-big-fat-wedding-part-2")]
    [InlineData("ÉTÉ à Paris", "snake", "été_à_paris")]
    [InlineData("the DVD set", "title", "The Dvd Set")]
    [InlineData("Anything", "nonsense", "Anything")]
    public void Converts(string value, string tokenCase, string expected)
        => Assert.Equal(expected, TokenCase.Apply(value, tokenCase));
}
