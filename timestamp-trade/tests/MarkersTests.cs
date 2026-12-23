using TimestampTrade;
using Xunit;

public class MarkersTests
{
    private static Marker At(double start, string tag, double? end = null) => new(start, end, tag, tag);

    [Fact]
    public void Repeats_within_15_seconds_count_once()
    {
        var picked = Markers.Pick([At(40, "Dance"), At(30, "dance"), At(31, "Pool"), At(60, "Dance")], [], 0);
        Assert.Equal([(30d, "dance"), (31d, "Pool"), (60d, "Dance")], picked.Select(m => (m.Start, m.Tag)));
    }

    [Fact]
    public void Markers_that_cannot_be_right_are_left_out()
    {
        var picked = Markers.Pick([At(0, "Intro"), At(5, " "), At(100, "Late"), At(double.NaN, "Bad"), At(50, "Fine", 200), At(70, "Odd", 60)], [], 100);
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
        => Assert.Equal(excluded, Markers.Excluded(tag, Markers.ParseWords(words)));

    [Fact]
    public void A_marker_the_video_has_is_not_new()
    {
        ExistingMarker[] existing = [new(1, 100)];
        Assert.False(Markers.IsNew(1, 110, existing));
        Assert.True(Markers.IsNew(1, 115, existing));
        Assert.True(Markers.IsNew(2, 100, existing));
    }
}
