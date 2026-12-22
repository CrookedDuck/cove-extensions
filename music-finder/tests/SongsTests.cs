using System.Text.Json;
using MusicFinder;
using Xunit;

public sealed class SongsTests
{
    private static readonly Song A = new("Artist", "One"), B = new("Artist", "Two");
    private static Heard Read(string json) => Listening.Read(JsonDocument.Parse(json).RootElement, 30);

    [Fact]
    public void Reads_a_match()
    {
        var heard = Read("""
            {"matches":[{"timeskew":0.0001,"frequencyskew":-0.0002}],
             "track":{"title":" Song ","subtitle":"Band","url":"https://www.shazam.com/track/1","genres":{"primary":"Dance"},
                      "sections":[{"type":"SONG","metadata":[{"title":"Album","text":"Record"}]},{"type":"RELATED"}]}}
            """);
        Assert.Equal(new Song("Band", "Song", "Dance", "Record", "https://www.shazam.com/track/1"), heard.Song);
        Assert.True(heard.Exact);
        Assert.Equal("Band - Song", heard.Song!.TrackId);
    }

    [Theory]
    [InlineData("""{"matches":[],"retryms":5000}""")]
    [InlineData("""{"track":{"title":""}}""")]
    [InlineData("[]")]
    public void No_track_is_no_song(string json) => Assert.Null(Read(json).Song);

    [Fact]
    public void Skewed_or_unmeasured_matches_are_not_exact_and_odd_links_are_dropped()
    {
        Assert.False(Read("""{"matches":[{"timeskew":0.02,"frequencyskew":0}],"track":{"title":"S","subtitle":"B"}}""").Exact);
        var heard = Read("""{"track":{"title":"S","url":"javascript:alert(1)"}}""");
        Assert.False(heard.Exact);
        Assert.Null(heard.Song!.Url);
        Assert.Equal("S", heard.Song.TrackId);
    }

    [Fact]
    public void Most_heard_song_wins_and_runs_become_spans()
    {
        var found = Listening.Summarize([new(60, null), new(0, A), new(30, new("ARTIST", "one")), new(90, A), new(120, B), new(150, A)]);
        Assert.Equal(A, found.Best);
        Assert.Equal((4, true, 6), (found.BestClips, found.Sure, found.Clips));
        Assert.Equal([(0d, 102d, 3), (120d, 132d, 1), (150d, 162d, 1)], found.Spans.Select(s => (s.Start, s.End, s.Clips)));
    }

    [Fact]
    public void A_single_match_is_only_sure_when_exact()
    {
        Assert.False(Listening.Summarize([new(0, A), new(30, null)]).Sure);
        Assert.True(Listening.Summarize([new(0, A, true), new(30, null)]).Sure);
        Assert.Null(Listening.Summarize([new(0, null)]).Best);
    }

    [Theory]
    [InlineData(5, 1)]
    [InlineData(20, 1)]
    [InlineData(600, 5)]
    public void Spots_fit_in_the_video(double duration, int count)
    {
        var spots = Listening.Spots(duration, 5);
        Assert.Equal(count, spots.Count);
        Assert.All(spots, at => Assert.InRange(at, 0, Math.Max(0, duration - Listening.ClipSeconds)));
    }

    [Fact]
    public void The_whole_video_is_covered_without_too_many_requests()
    {
        Assert.Equal(20, Listening.Whole(600, 30).Count);
        Assert.Equal(Listening.MaxClips, Listening.Whole(4 * 3600, 30).Count);
        Assert.Single(Listening.Whole(3, 30));
    }
}
