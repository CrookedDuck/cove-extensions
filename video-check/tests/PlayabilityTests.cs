using VideoCheck;
using Xunit;

public class PlayabilityTests
{
    private static readonly PlayRules Default = new();

    [Theory]
    [InlineData("mp4", "h264", "aac", Fix.None)]
    [InlineData("webm", "vp9", "opus", Fix.None)]
    [InlineData("mp4", "av1", "", Fix.None)]
    [InlineData("mkv", "h264", "aac", Fix.Remux)]
    [InlineData("avi", "h264", "mp3", Fix.Remux)]
    [InlineData("mp4", "h264", "ac3", Fix.Audio)]
    [InlineData("mkv", "h264", "dts", Fix.Audio)]
    [InlineData("avi", "mpeg4", "mp3", Fix.Video)]
    [InlineData("wmv", "wmv3", "wmav2", Fix.Video)]
    [InlineData("mp4", "hevc", "aac", Fix.Video)]
    [InlineData("mpg", "mpeg2video", "mp2", Fix.Video)]
    [InlineData("mkv", "vp8", "vorbis", Fix.Video)]
    public void Judges_files_by_the_players_rules(string format, string video, string audio, Fix expected)
        => Assert.Equal(expected, Playability.Judge(format, video, audio, Default).Fix);

    [Fact]
    public void HEVC_and_MKV_can_count_as_playable()
    {
        var rules = new PlayRules(HevcPlays: true, MkvPlays: true);
        Assert.Equal(Fix.None, Playability.Judge("mkv", "hevc", "aac", rules).Fix);
        Assert.Equal(Fix.None, Playability.Judge("mp4", "hevc", "aac", rules).Fix);
        Assert.Equal(Fix.Audio, Playability.Judge("mkv", "hevc", "eac3", rules).Fix);
    }

    [Fact]
    public void Ten_bit_H264_is_re_encoded()
    {
        var verdict = Playability.Judge("mp4", "h264", "aac", Default, tenBitH264: true);
        Assert.Equal(Fix.Video, verdict.Fix);
        Assert.Contains(verdict.Reasons, r => r.Contains("10-bit"));
    }

    [Fact]
    public void Says_why()
    {
        var verdict = Playability.Judge("avi", "mpeg4", "ac3", Default);
        Assert.Equal(["MPEG-4 Part 2 (DivX/Xvid) video", "Dolby Digital (AC-3) sound, which plays silently", "AVI file"], verdict.Reasons);
    }

    [Fact]
    public void Low_quality_weighs_resolution_and_bits_per_pixel()
    {
        var rules = new QualityRules();
        Assert.Empty(Quality.Problems(1920, 1080, 6_000_000, 30, 600, "h264", rules));
        Assert.Contains(Quality.Problems(480, 272, 600_000, 25, 600, "h264", rules), p => p.Contains("272p"));
        // 1080p at 500 kbit/s is blocks in H.264.
        Assert.Contains(Quality.Problems(1920, 1080, 500_000, 30, 600, "h264", rules), p => p.Contains("heavily compressed"));
        // The same rate holds up better in AV1, but 2 Mbit/s 1080p AV1 is fine.
        Assert.Empty(Quality.Problems(1920, 1080, 2_000_000, 30, 600, "av1", rules));
        // Portrait 1080 × 1920 counts as 1080p.
        Assert.Empty(Quality.Problems(1080, 1920, 6_000_000, 30, 600, "h264", rules));
    }
}
