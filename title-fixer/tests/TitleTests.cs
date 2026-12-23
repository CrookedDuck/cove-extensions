using System.Diagnostics;
using TitleFixer;
using Xunit;

namespace TitleFixer.Tests;

public class TitleTests
{
    [Theory]
    [InlineData("decrypt_2026-09-15-01_793765_decrypted_output", TitleKind.Random)]
    [InlineData("adafxaqc", TitleKind.Random)]
    [InlineData("10595623156850_source", TitleKind.Random)]
    [InlineData("1917", TitleKind.Own)]
    [InlineData("2023-05-01", TitleKind.Own)]
    [InlineData("Krzysztof", TitleKind.Own)]
    [InlineData("sunset", TitleKind.Own)]
    [InlineData("IMG 4821", TitleKind.Random)]
    [InlineData("aB3kf", TitleKind.Random)]
    [InlineData("Final Output", TitleKind.Random)]
    [InlineData("red_dress_1080p", TitleKind.Untidy)]
    [InlineData("Red.Dress.1080p.WEB.x264-GRP", TitleKind.Untidy)]
    [InlineData("S.W.A.T.", TitleKind.Own)]
    [InlineData("Red Dress 4K", TitleKind.Own)]
    [InlineData("McDonald on an iPhone [HD]", TitleKind.Own)]
    public void TitleOfRenamedFile(string title, TitleKind kind) => Assert.Equal(kind, TitleJudge.Judge(title, ["Another Name 3.mp4"]));

    [Theory]
    [InlineData("aB3kf9QzLm")]
    [InlineData("xkqzvbnmtrw")]
    [InlineData("qwrtzpsdf")]
    [InlineData("9f86d081884c7d65")]
    [InlineData("d41d8cd98f00b204e9800998ecf8427e")]
    [InlineData("3f2504e0-4f89-11d3-9a0c-0305e82c3301")]
    [InlineData("dQw4w9WgXcQ")]
    [InlineData("0gk5pmx7tq2ab_source")]
    [InlineData("kJhGfRtYxZ")]
    [InlineData("1623849502")]
    [InlineData("VID_20210503_142233")]
    [InlineData("IMG_4821")]
    [InlineData("videoplayback (3)")]
    [InlineData("ph5f3a9c1d2e4b7_1080p")]
    [InlineData("zxcvbn hjkl")]
    [InlineData("decrypt_2026-09-15-01_793765_decrypted_output")]
    [InlineData("converted_2026-09-15")]
    public void Random(string name) => Assert.Equal(TitleKind.Random, TitleJudge.Judge(name, [name + ".mp4"]));

    [Theory]
    [InlineData("Red.Dress.1080p.WEB.x264-GRP")]
    [InlineData("summer_holiday_2021")]
    [InlineData("mybigfatgreekwedding")]
    [InlineData("MyBigFatGreekWedding")]
    [InlineData("Red Dress [dQw4w9WgXcQ]")]
    [InlineData("Red Dress (1)")]
    [InlineData("www.example.com - Red Dress")]
    [InlineData("Red%20Dress")]
    public void Untidy(string name) => Assert.Equal(TitleKind.Untidy, TitleJudge.Judge(name, [name + ".mp4"]));

    [Theory]
    [InlineData("Red Dress")]
    [InlineData("Decrypted Secrets")]
    [InlineData("7mins long video that will drive u insane")]
    [InlineData("urlaub am strand")]
    [InlineData("Susan Rose - A Day at the Beach")]
    [InlineData("Urlaub")]
    [InlineData("Grüße aus Köln")]
    [InlineData("Krzysztof Wiśniewski")]
    [InlineData("Übernachtung in Garmisch")]
    [InlineData("Les Vacances d'Été")]
    [InlineData("夏の思い出")]
    [InlineData("Лето на море")]
    public void Clean(string name) => Assert.Equal(TitleKind.Clean, TitleJudge.Judge(name, [name + ".mp4"]));

    [Fact]
    public void ComparesWithEveryFile()
    {
        Assert.Equal(TitleKind.Own, TitleJudge.Judge("Red Dress", ["aB3kf9QzLm.mp4"]));
        Assert.Equal(TitleKind.Clean, TitleJudge.Judge("red dress", ["other.mp4", "Red_Dress.mkv"]));
        Assert.Equal(TitleKind.Random, TitleJudge.Judge("aB3kf9QzLm.mp4", ["aB3kf9QzLm.mp4"]));
        // No title: Cove shows the file name.
        Assert.Equal(TitleKind.Random, TitleJudge.Judge(null, ["aB3kf9QzLm.mp4"]));
        Assert.Equal(TitleKind.Own, TitleJudge.Judge(null, []));
        // The file was renamed later.
        Assert.Equal(TitleKind.Random, TitleJudge.Judge("aB3kf9QzLm", ["Sunset Studios 12.mp4"]));
        Assert.Equal(TitleKind.Own, TitleJudge.Judge("1917", ["film.mp4"]));
    }

    [Fact]
    public void ReadableTitlesNeedNoFixing()
    {
        Assert.False(TitleJudge.NeedsTitle(TitleKind.Clean));
        Assert.True(TitleJudge.NeedsTitle(TitleKind.Untidy));
        Assert.False(TitleJudge.NeedsTitle(TitleKind.Own));
    }

    [Theory]
    [InlineData("Red.Dress.1080p.WEB.x264-GRP", "Red Dress")]
    [InlineData("Sunset.21.05.03.Susan.Rose.Red.Dress.XXX.1080p.HEVC-ABC", "Sunset Susan Rose Red Dress")]
    [InlineData("summer_holiday", "Summer Holiday")]
    [InlineData("mybigfatgreekwedding", "My Big Fat Greek Wedding")]
    [InlineData("MyBigFatGreekWedding", "My Big Fat Greek Wedding")]
    [InlineData("a-day-at-the-beach", "A Day at the Beach")]
    [InlineData("Red Dress [dQw4w9WgXcQ]", "Red Dress")]
    [InlineData("Red Dress (Part 2) (1)", "Red Dress (Part 2)")]
    [InlineData("www.example.com - Red Dress", "Red Dress")]
    [InlineData("Red%20Dress", "Red Dress")]
    [InlineData("Susan Rose - Red Dress - 720p", "Susan Rose - Red Dress")]
    [InlineData("Dr. Strange vol. 2", "Dr. Strange vol. 2")]
    [InlineData("aB3kf9QzLm", null)]
    [InlineData("decrypt_2026-09-15-01_793765_decrypted_output", null)]
    [InlineData("decrypt_793765_red_dress_decrypted_output", "Red Dress")]
    [InlineData("red_dress_part_2", "Red Dress Part 2")]
    [InlineData("VID_20210503_142233", null)]
    public void Tidies(string name, string? expected) => Assert.Equal(expected, Suggestions.Tidy(name));

    [Fact]
    public void SuggestsFromEveryClue()
    {
        var clues = new Clues("aB3kf9QzLm.mp4", "A Day at the Beach", ["https://example.com/videos/123/red-dress-in-the-garden"],
            "Garden Party", 1, ["Anna Maria", "Susan Rose"], "Sunset Studios", "2021-05-03");
        var list = Suggestions.For(clues);
        Assert.Equal(
            [new("inside", "A Day at the Beach"), new("url", "Red Dress in the Garden"), new("folder", "Garden Party"), new("people", "Anna Maria & Susan Rose - Sunset Studios")],
            list);
        Assert.Equal("A Day at the Beach", Suggestions.Prefill(list, 1));
    }

    [Fact]
    public void LeavesOutUselessClues()
    {
        var clues = new Clues("aB3kf9QzLm.mp4", "www.example.com", ["https://example.com/v/aB3kf9QzLm"], "Downloads", 90, ["Susan Rose"], null, null);
        var list = Suggestions.For(clues);
        Assert.Equal([new Suggestion("people", "Susan Rose")], list);
        Assert.Null(Suggestions.Prefill(list, 90));
        // A performer's folder is not a title, and a big folder's name is offered but not filled in.
        Assert.Empty(Suggestions.For(clues with { Performers = [], Folder = "New Folder" }));
        var shared = Suggestions.For(clues with { Performers = [], Folder = "Garden Party" });
        Assert.Equal("folder", Assert.Single(shared).Source);
        Assert.Null(Suggestions.Prefill(shared, 90));
        Assert.Equal("Garden Party", Suggestions.Prefill(shared, 1));
    }

    [Fact]
    public void JudgesALargeLibraryQuickly()
    {
        TitleJudge.Read("warm up");
        var watch = Stopwatch.StartNew();
        for (var i = 0; i < 50_000; i++)
            TitleJudge.Judge(null, [$"Some.Video.Name.{i}.1080p.WEB.x264-GRP.mp4"]);
        // Cove gives a filter two seconds for the whole list.
        Assert.True(watch.ElapsedMilliseconds < 1500, $"{watch.ElapsedMilliseconds} ms");
    }
}
