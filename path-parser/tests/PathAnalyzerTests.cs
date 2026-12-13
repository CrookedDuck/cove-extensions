using PathParser;
using Xunit;

public class PathAnalyzerTests
{
    private static readonly NamedEntity Anna = new(1, "Anna Maria", ["Anna M"]);
    private static readonly NamedEntity Bella = new(2, "Bella", []);
    private static readonly NamedEntity Eve = new(3, "Eve", []);
    private static readonly NamedEntity Studio = new(10, "Sunset Studios", ["SunsetS"]);
    private static readonly NamedEntity Met = new(11, "MetArt", ["Met-Art"]);

    private static readonly NameIndex Performers = new([Anna, Bella, Eve]);
    private static readonly NameIndex Studios = new([Studio, Met]);
    private static readonly AnalyzerSettings Settings = new();

    private static PathProposal Image(string path, AnalyzerSettings? settings = null)
    {
        var context = PathAnalyzer.Locate(path, isFile: true, ["performers"]);
        Assert.NotNull(context);
        return PathAnalyzer.Propose(context, ItemKind.Image, Performers, Studios, settings ?? Settings);
    }

    private static PathProposal Gallery(string folder)
    {
        var context = PathAnalyzer.Locate(folder, isFile: false, ["performers"]);
        Assert.NotNull(context);
        return PathAnalyzer.Propose(context, ItemKind.Gallery, Performers, Studios, Settings);
    }

    [Fact]
    public void Locate_SplitsPerformerFoldersAndFile()
    {
        var context = PathAnalyzer.Locate("/data/pics/Performers/Anna Maria/2021/Beach/IMG_1.jpg", true, ["performers"]);
        Assert.NotNull(context);
        Assert.Equal("Anna Maria", context.PerformerFolder);
        Assert.Equal(["2021", "Beach"], context.Folders);
        Assert.Equal("IMG_1", context.FileStem);
        Assert.Equal("/data/pics", context.RootPath);
    }

    [Fact]
    public void Locate_IgnoresPathsOutsideThePerformersFolder()
    {
        Assert.Null(PathAnalyzer.Locate("/data/pics/misc/a.jpg", true, ["performers"]));
        // A file directly in performers/ has no performer folder.
        Assert.Null(PathAnalyzer.Locate("/data/performers/a.jpg", true, ["performers"]));
        Assert.Null(PathAnalyzer.Locate("/data/performers", false, ["performers"]));
    }

    [Fact]
    public void Locate_WorksWithWindowsPaths()
    {
        var context = PathAnalyzer.Locate(@"D:\Pics\performers\Bella\Set 1", false, ["performers"]);
        Assert.NotNull(context);
        Assert.Equal("Bella", context.PerformerFolder);
        Assert.Equal(["Set 1"], context.Folders);
    }

    [Fact]
    public void Gallery_ReadsDateStudioAndNameFromItsFolder()
    {
        var proposal = Gallery("/pics/performers/Anna Maria/2021-05-03 Sunset Studios - Beach Day");
        Assert.Equal("Beach Day", proposal.Title);
        Assert.Equal(new PathDate(new DateOnly(2021, 5, 3), DateGrain.Day), proposal.Date);
        Assert.Equal(Studio, proposal.Studio);
        Assert.Equal([Anna], proposal.Performers);
        Assert.Null(proposal.UnknownPerformerFolder);
    }

    [Fact]
    public void Gallery_TakesDateAndStudioFromOuterFoldersWhenItsOwnHasNone()
    {
        var proposal = Gallery("/pics/performers/Bella/MetArt/2019/Red Dress");
        Assert.Equal("Red Dress", proposal.Title);
        Assert.Equal(new PathDate(new DateOnly(2019, 1, 1), DateGrain.Year), proposal.Date);
        Assert.Equal(Met, proposal.Studio);
    }

    [Fact]
    public void Gallery_NearestFolderWins()
    {
        var proposal = Gallery("/pics/performers/Bella/2019/2020.07 Garden");
        Assert.Equal(new PathDate(new DateOnly(2020, 7, 1), DateGrain.Month), proposal.Date);
        Assert.Equal("Garden", proposal.Title);
    }

    [Fact]
    public void Gallery_AddsOtherPerformersNamedInFolders()
    {
        var proposal = Gallery("/pics/performers/Anna Maria/Anna Maria & Bella - Pool Party");
        Assert.Equal([Anna, Bella], proposal.Performers);
        Assert.Equal("Pool Party", proposal.Title);
    }

    [Fact]
    public void Gallery_InThePerformerFolderItselfGetsNoTitle()
    {
        var proposal = Gallery("/pics/performers/Bella");
        Assert.Null(proposal.Title);
        Assert.Equal([Bella], proposal.Performers);
    }

    [Fact]
    public void Gallery_DottedAndUnderscoredNamesBecomeWords()
    {
        Assert.Equal("Summer Fun Set", Gallery("/pics/performers/Bella/SunsetS.2018.06.12.Summer.Fun.Set").Title);
        Assert.Equal("Summer Fun", Gallery("/pics/performers/Bella/[Met-Art]_Summer_Fun_(2018)").Title);
    }

    [Fact]
    public void Gallery_DropsResolutionAndPictureCounts()
    {
        var proposal = Gallery("/pics/performers/Bella/Lake Trip 3000x2000 (120 pics)");
        Assert.Equal("Lake Trip", proposal.Title);
        Assert.Null(proposal.Date);
    }

    [Fact]
    public void Gallery_EuropeanDayFirstDates()
    {
        var proposal = Gallery("/pics/performers/Bella/24.12.2020 Xmas");
        Assert.Equal(new PathDate(new DateOnly(2020, 12, 24), DateGrain.Day), proposal.Date);
        Assert.Equal("Xmas", proposal.Title);
    }

    [Fact]
    public void UnknownPerformerFolderIsReported()
    {
        var proposal = Gallery("/pics/performers/Zoe Unknown/Set");
        Assert.Empty(proposal.Performers);
        Assert.Equal("Zoe Unknown", proposal.UnknownPerformerFolder);
    }

    [Fact]
    public void PerformerFolderMatchesAliasesAndIgnoresCaseAndSeparators()
    {
        Assert.Equal([Anna], Gallery("/pics/performers/anna_m/Set").Performers);
        Assert.Equal([Anna], Gallery("/pics/performers/ANNA.MARIA/Set").Performers);
        // The usual layout: lowercase, first and last name joined by a dash.
        Assert.Equal([Anna], Gallery("/pics/performers/anna-maria/Set").Performers);
        var hyphenated = new NameIndex([new NamedEntity(7, "Mary-Jane Smith", [])]);
        Assert.Equal(7, hyphenated.FindExact("mary-jane-smith")?.Id);
    }

    [Fact]
    public void Image_UsesFileNameCluesFirst()
    {
        var proposal = Image("/pics/performers/Bella/2019 MetArt Red/IMG_20210503_141516.jpg");
        Assert.Equal(new PathDate(new DateOnly(2021, 5, 3), DateGrain.Day), proposal.Date);
        Assert.Equal(Met, proposal.Studio);
        Assert.Null(proposal.Title);
    }

    [Fact]
    public void Image_FileNamePerformersAreAdded()
    {
        var proposal = Image("/pics/performers/Bella/Set/Bella and Eve 012.jpg");
        Assert.Equal([Bella, Eve], proposal.Performers);
    }

    [Fact]
    public void Image_TitlesOnlyWhenTurnedOnAndNotForCameraNames()
    {
        var on = new AnalyzerSettings { ImageTitles = true };
        Assert.Equal("Sunbathing", Image("/pics/performers/Bella/Set/Sunbathing_003.jpg", on).Title);
        Assert.Null(Image("/pics/performers/Bella/Set/DSC_0042.jpg", on).Title);
        Assert.Null(Image("/pics/performers/Bella/Set/0042.jpg", on).Title);
        Assert.Null(Image("/pics/performers/Bella/Set/a1.jpg", on).Title);
        Assert.Null(Image("/pics/performers/Bella/Set/g_12.jpg", on).Title);
        Assert.Null(Image("/pics/performers/Bella/Set/Sunbathing_003.jpg").Title);
    }

    [Fact]
    public void ShortSingleWordNamesAreNotMatchedInsideText()
    {
        var index = new NameIndex([new NamedEntity(9, "Al", [])]);
        var info = PathAnalyzer.AnalyzeSegment("Al at the beach", index, Studios, Settings);
        Assert.Empty(info.Performers);
        // An exact folder name still matches.
        Assert.NotNull(index.FindExact("AL"));
    }

    [Fact]
    public void ANameTwoEntitiesShareIsIgnored()
    {
        var index = new NameIndex([new NamedEntity(1, "Lena", []), new NamedEntity(2, "Lena Ray", ["Lena"])]);
        Assert.Null(index.FindExact("Lena"));
        Assert.Equal(2, index.FindExact("Lena Ray")?.Id);
    }

    [Fact]
    public void ResolutionsAreNotDates()
    {
        Assert.Null(PathAnalyzer.FindDate("Set 1920x1080", out _));
        // No month 13: only the year is read.
        Assert.Equal(DateGrain.Year, PathAnalyzer.FindDate("2021-13-40", out _)?.Grain);
    }

    [Fact]
    public void IgnoredWordsAreRemovedFromTitles()
    {
        var settings = new AnalyzerSettings { IgnoredWords = ["imageset", "WEB-DL"] };
        var context = PathAnalyzer.Locate("/pics/performers/Bella/Garden imageset WEB-DL", false, ["performers"])!;
        Assert.Equal("Garden", PathAnalyzer.Propose(context, ItemKind.Gallery, Performers, Studios, settings).Title);
    }

    [Fact]
    public void AccentsAreIgnoredWhenMatching()
    {
        var index = new NameIndex([new NamedEntity(5, "Zoë Szép", [])]);
        Assert.Equal(5, index.FindExact("Zoe_Szep")?.Id);
    }

    // The user's rules followed by the built-in detection, as the default list has it.
    private static AnalyzerSettings WithRules(params (string Pattern, RuleScope Scope)[] rules)
        => new()
        {
            Rules = CompiledRule.CompileAll(rules.Select(rule => new ParseRule { Pattern = rule.Pattern, AppliesTo = rule.Scope })
                .Append(new ParseRule { BuiltIn = true }).ToList()),
        };

    private static PathProposal GalleryWith(string folder, AnalyzerSettings settings)
        => PathAnalyzer.Propose(PathAnalyzer.Locate(folder, false, ["performers"])!, ItemKind.Gallery, Performers, Studios, settings);

    [Fact]
    public void TemplateRuleReadsFieldsInItsOwnOrder()
    {
        // Without the rule "Holiday" would be part of the title and no studio would be found.
        var settings = WithRules(("{title} ({studio}, {date})", RuleScope.Folders));
        var proposal = GalleryWith("/pics/performers/bella/Red Dress Holiday (Sunset Studios, 03.05.2021)", settings);
        Assert.Equal("Red Dress Holiday", proposal.Title);
        Assert.Equal(Studio, proposal.Studio);
        Assert.Equal(new PathDate(new DateOnly(2021, 5, 3), DateGrain.Day), proposal.Date);
        Assert.Equal(0, proposal.Segments[0].Info.Rule);
    }

    [Fact]
    public void TemplateSeparatorsMatchAnySeparatorRun()
    {
        var settings = WithRules(("{date} - {title}", RuleScope.Both));
        Assert.Equal("Garden Party", GalleryWith("/pics/performers/bella/2020_07_01__Garden_Party", settings).Title);
        Assert.Equal("Garden Party", GalleryWith("/pics/performers/bella/2020-07-01 - Garden Party", settings).Title);
    }

    [Fact]
    public void RulesAreTriedInOrderAndBuiltInDetectionHandlesTheRest()
    {
        var settings = WithRules(("{studio} {date} {title}", RuleScope.Folders), ("{title} {date}", RuleScope.Folders));
        Assert.Equal(1, GalleryWith("/pics/performers/bella/Lake Trip 2019", settings).Segments[0].Info.Rule);
        var none = GalleryWith("/pics/performers/bella/Just A Name", settings);
        Assert.Equal(2, none.Segments[0].Info.Rule); // the built-in detection, last in the list
        Assert.Equal("Just A Name", none.Title);
    }

    [Fact]
    public void BuiltInDetectionCanBeTurnedOff()
    {
        var settings = new AnalyzerSettings { Rules = [] };
        var proposal = GalleryWith("/pics/performers/bella/2019 MetArt Red Dress", settings);
        Assert.Null(proposal.Title);
        Assert.Null(proposal.Date);
        Assert.Equal([Bella], proposal.Performers); // the performer folder still counts
    }

    [Fact]
    public void FileRulesOnlyApplyToFileNames()
    {
        var settings = new AnalyzerSettings
        {
            Rules = CompiledRule.CompileAll([new ParseRule { Pattern = "{performer} {title} {ignore}", AppliesTo = RuleScope.Files }, new ParseRule { BuiltIn = true }]),
        };
        var context = PathAnalyzer.Locate("/pics/performers/bella/Set/eve-sunbathing-003.jpg", true, ["performers"])!;
        var proposal = PathAnalyzer.Propose(context, ItemKind.Image, Performers, Studios, settings);
        // A {title} from a file rule is used even with image titles off.
        Assert.Equal("sunbathing", proposal.Title);
        Assert.Equal([Bella, Eve], proposal.Performers);
        Assert.Equal(1, proposal.Segments[1].Info.Rule); // the folder "Set" falls to the built-in detection
    }

    [Fact]
    public void RegexRulesUseNamedGroups()
    {
        var settings = WithRules(("re:^(?<studio>[^_]+)_(?<date>\\d{8})_(?<title>.+)$", RuleScope.Folders));
        var proposal = GalleryWith("/pics/performers/bella/MetArt_20180612_Blue_Sky", settings);
        Assert.Equal(Met, proposal.Studio);
        Assert.Equal(new PathDate(new DateOnly(2018, 6, 12), DateGrain.Day), proposal.Date);
        Assert.Equal("Blue Sky", proposal.Title);
    }

    [Theory]
    [InlineData("{name} - {title}", "Unknown token {name}")]
    [InlineData("{title} {title}", "appears twice")]
    [InlineData("just text", "reads nothing")]
    [InlineData("re:(?<title>[", "not valid")]
    public void BadRulesAreRefusedWithTheirNumber(string pattern, string message)
    {
        var error = Assert.Throws<RuleException>(() => CompiledRule.CompileAll([new ParseRule { Pattern = "{title}" }, new ParseRule { Pattern = pattern }]));
        Assert.StartsWith("Rule 2:", error.Message);
        Assert.Contains(message, error.Message);
    }

    [Fact]
    public void DisabledRulesAreSkipped()
    {
        var rules = CompiledRule.CompileAll([new ParseRule { Pattern = "{nonsense}", Enabled = false }, new ParseRule { Pattern = "{title}" }]);
        Assert.Single(rules);
        Assert.Equal(1, rules[0].Index);
    }

    [Fact]
    public void BuiltInDetectionFirstShadowsRulesBelowIt()
    {
        var settings = new AnalyzerSettings
        {
            Rules = CompiledRule.CompileAll([new ParseRule { BuiltIn = true, AppliesTo = RuleScope.Files }, new ParseRule { Pattern = "{title}" }]),
        };
        var context = PathAnalyzer.Locate("/pics/performers/bella/Set/beach.jpg", true, ["performers"])!;
        var proposal = PathAnalyzer.Propose(context, ItemKind.Image, Performers, Studios, settings);
        Assert.Equal(0, proposal.Segments[0].Info.Rule); // file: built-in
        Assert.Equal(1, proposal.Segments[1].Info.Rule); // folder: the rule below it
    }

    [Fact]
    public void NamesMatchWithoutSpaces()
    {
        Assert.Equal(Studio, Gallery("/pics/performers/bella/SunsetStudios Garden").Studio);
        Assert.Equal([Anna, Bella], Gallery("/pics/performers/AnnaMaria/AnnaMaria-and-Bella").Performers);
    }

    [Fact]
    public void SplitCaseAndDashesAreOptional()
    {
        var context = PathAnalyzer.Locate("/pics/performers/bella/BeachDayAtTheLake", false, ["performers"])!;
        Assert.Equal("BeachDayAtTheLake", PathAnalyzer.Propose(context, ItemKind.Gallery, Performers, Studios, new AnalyzerSettings()).Title);
        var split = new AnalyzerSettings { SplitCase = true, SplitDashes = true };
        Assert.Equal("Beach Day At The Lake", PathAnalyzer.Propose(context, ItemKind.Gallery, Performers, Studios, split).Title);

        string Title(string folder) => PathAnalyzer.Propose(PathAnalyzer.Locate("/pics/performers/bella/" + folder, false, ["performers"])!,
            ItemKind.Gallery, Performers, Studios, split).Title!;
        Assert.Equal("camel Case", Title("camelCase"));
        Assert.Equal("Dashed Name String", Title("dashed-name-string"));
        Assert.Equal("HTML Parser", Title("HTMLParser"));
        // A dash with spaces around it separates parts and stays.
        Assert.Equal("Red Dress - Part Two", Title("red-dress - part-two"));
        Assert.Equal("dashed-name", PathAnalyzer.Propose(PathAnalyzer.Locate("/pics/performers/bella/dashed-name", false, ["performers"])!,
            ItemKind.Gallery, Performers, Studios, new AnalyzerSettings()).Title);
    }

    [Fact]
    public void SplittingAppliesToRuleTitlesToo()
    {
        var settings = new AnalyzerSettings
        {
            SplitCase = true,
            Rules = CompiledRule.CompileAll([new ParseRule { Pattern = "{date}_{title}" }]),
        };
        Assert.Equal("Garden Party", GalleryWith("/pics/performers/bella/2020-07-01_GardenParty", settings).Title);
    }

    [Fact]
    public void ARuleWhoseNamesAreUnknownFallsThrough()
    {
        var settings = WithRules(("{performer} {title}", RuleScope.Both), ("{studio} {title}", RuleScope.Both));
        var proposal = GalleryWith("/pics/performers/bella/sunset-studios-red-dress", settings);
        Assert.Equal(1, proposal.Segments[0].Info.Rule);
        Assert.Equal(Studio, proposal.Studio);
        Assert.Equal("red-dress", proposal.Title);
        Assert.Equal(2, GalleryWith("/pics/performers/bella/nobody-known", settings).Segments[0].Info.Rule);
    }

    [Fact]
    public void LongNamesDoNotStallTheTemplateMatcher()
    {
        var settings = WithRules(("{ignore} {performer} {ignore} {studio} {ignore} {performer} {title}", RuleScope.Both));
        var name = string.Join(' ', Enumerable.Repeat("word", 40));
        var watch = System.Diagnostics.Stopwatch.StartNew();
        GalleryWith("/pics/performers/bella/" + name, settings);
        Assert.True(watch.ElapsedMilliseconds < 2000, $"took {watch.ElapsedMilliseconds} ms");
    }
}

public class RunTogetherNameTests
{
    private static readonly NamedEntity Susan = new(5, "Susan Rose", []);
    private static readonly NamedEntity Anna = new(1, "Anna Maria", []);
    private static readonly NameIndex Performers = new([Susan, Anna]);
    private static readonly NameIndex Studios = new([new NamedEntity(10, "Sunset Studios", [])]);

    private static PathProposal Gallery(string folder, bool split = true)
    {
        var settings = new AnalyzerSettings { Splitter = split ? new WordSplitter(["Susan Rose", "Anna Maria", "Sunset Studios"]) : null };
        var context = PathAnalyzer.Locate(folder, isFile: false, ["performers"]);
        Assert.NotNull(context);
        return PathAnalyzer.Propose(context, ItemKind.Gallery, Performers, Studios, settings);
    }

    [Fact]
    public void SplitsTheTitleAndFindsThePerformerInside()
    {
        var proposal = Gallery("/pics/performers/anna-maria/mybigfatgreekweddingsusanrose");
        Assert.Equal("My Big Fat Greek Wedding", proposal.Title);
        Assert.Equal(["Anna Maria", "Susan Rose"], proposal.Performers.Select(p => p.Name));
    }

    [Fact]
    public void FindsTheStudioAndDateToo()
    {
        var proposal = Gallery("/pics/performers/anna-maria/2021-05-03 sunsetstudiosbeachday");
        Assert.Equal("Beach Day", proposal.Title);
        Assert.Equal("Sunset Studios", proposal.Studio?.Name);
        Assert.Equal("2021-05-03", proposal.Date?.ToString());
    }

    [Fact]
    public void TurnedOffKeepsTheNameAsItIs()
        => Assert.Equal("mybigfatgreekwedding", Gallery("/pics/performers/anna-maria/mybigfatgreekwedding", split: false).Title);
}
