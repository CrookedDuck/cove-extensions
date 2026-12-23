using TimestampTrade;
using Xunit;

public class MarkersTests
{
    private static Marker At(double start, string tag, double? end = null) => new(start, end, tag, tag);

    private static List<Marker> Pick(Marker[] markers, string excluded = "", string only = "", double duration = 0)
        => [.. Markers.Judge(markers, Markers.ParseWords(excluded), Markers.ParseWords(only), duration).Where(j => j.Verdict == Verdict.Good).Select(j => j.Marker)];

    [Fact]
    public void Repeats_within_15_seconds_count_once()
    {
        var picked = Pick([At(40, "Dance"), At(30, "dance"), At(31, "Pool"), At(60, "Dance")]);
        Assert.Equal([(30d, "dance"), (31d, "Pool"), (60d, "Dance")], picked.Select(m => (m.Start, m.Tag)));
    }

    [Fact]
    public void Markers_that_cannot_be_right_are_left_out()
    {
        var picked = Pick([At(0, "Intro"), At(5, " "), At(100, "Late"), At(double.NaN, "Bad"), At(50, "Fine", 200), At(70, "Odd", 60)], duration: 100);
        Assert.Equal([(50d, (double?)100d), (70d, null)], picked.Select(m => (m.Start, m.End)));
    }

    [Theory]
    [InlineData("Dancing", "dance", false)]
    [InlineData("Kissing", "kiss", true)]
    [InlineData("Kissing", "kis", false)]
    [InlineData("Pov!", "POV", true)]
    [InlineData("Slow Dance", "slow dance", true)]
    [InlineData("Dance", "slow dance", false)]
    [InlineData("Anything", "", false)]
    public void Excluded_words_cover_their_endings(string tag, string words, bool excluded)
        => Assert.Equal(excluded, Markers.HasWord(tag, Markers.ParseWords(words)));

    [Fact]
    public void A_marker_the_video_has_is_not_new()
    {
        ExistingMarker[] existing = [new(1, 100)];
        Assert.False(Markers.IsNew(1, 110, existing));
        Assert.True(Markers.IsNew(1, 115, existing));
        Assert.True(Markers.IsNew(2, 100, existing));
    }

    [Fact]
    public void Only_the_wanted_words_are_picked_and_excluded_ones_win()
    {
        Marker[] markers = [At(10, "Slow Dance"), At(40, "Pool"), At(70, "Pool Dance")];
        Assert.Equal(["Slow Dance", "Pool Dance"], Pick(markers, only: "dance").Select(m => m.Tag));
        Assert.Equal(["Slow Dance"], Pick(markers, "pool", "dance").Select(m => m.Tag));
    }

    [Fact]
    public void Every_marker_gets_a_reason()
    {
        var judged = Markers.Judge([At(0, "Intro"), At(10, "Pool"), At(12, "Pool"), At(20, "Credits"), At(200, "Late")], ["credits"], [], 100);
        Assert.Equal([Verdict.NoTime, Verdict.Good, Verdict.Repeat, Verdict.Excluded, Verdict.Late], judged.Select(j => j.Verdict));
    }
}
