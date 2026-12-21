using VideoCheck;
using Xunit;

public class PlannerTests
{
    private static Probe Media(params MediaStream[] streams) => new(120, streams);
    private static MediaStream V(string codec, string pix = "yuv420p") => new(0, "video", codec, pix, 0, false);
    private static MediaStream A(int index, string codec, int channels = 2) => new(index, "audio", codec, null, channels, false);
    private static ConversionPlan? Plan(Probe probe, string ext, PlayRules? rules = null, EncodeOptions? encode = null)
        => Planner.Build(probe, ext, "/in" + ext, "/out.mp4.partial", rules ?? new PlayRules(), encode ?? new EncodeOptions());

    [Fact]
    public void A_playable_MP4_needs_nothing()
        => Assert.Null(Plan(Media(V("h264"), A(1, "aac")), ".mp4"));

    [Fact]
    public void An_MKV_is_copied_without_re_encoding()
    {
        var plan = Plan(Media(V("h264"), A(1, "aac")), ".mkv")!;
        Assert.Equal(Fix.Remux, plan.Fix);
        Assert.Contains("copy", plan.Arguments);
        Assert.DoesNotContain("libx264", plan.Arguments);
        Assert.Contains("+faststart", plan.Arguments);
    }

    [Fact]
    public void AC3_sound_becomes_AAC_and_the_picture_is_copied()
    {
        var plan = Plan(Media(V("h264"), A(1, "ac3", 6)), ".mp4")!;
        Assert.Equal(Fix.Audio, plan.Fix);
        var args = string.Join(" ", plan.Arguments);
        Assert.Contains("-c:v copy", args);
        Assert.Contains("-c:a:0 aac", args);
    }

    [Fact]
    public void A_second_audio_track_that_cant_play_is_converted_too()
    {
        // Cove only stores the first audio codec, so the probe decides.
        var plan = Plan(Media(V("h264"), A(1, "aac"), A(2, "dts")), ".mp4")!;
        Assert.Equal(Fix.Audio, plan.Fix);
        var args = string.Join(" ", plan.Arguments);
        Assert.Contains("-c:a:0 copy", args);
        Assert.Contains("-c:a:1 aac", args);
        Assert.Equal(2, plan.AudioStreams);
    }

    [Fact]
    public void DivX_is_re_encoded_to_8_bit_H264()
    {
        var plan = Plan(Media(V("mpeg4"), A(1, "mp3")), ".avi")!;
        Assert.Equal(Fix.Video, plan.Fix);
        var args = string.Join(" ", plan.Arguments);
        Assert.Contains("-c:v libx264 -preset medium -crf 21", args);
        Assert.Contains("format=yuv420p", args);
        Assert.Contains("-c:a:0 copy", args);
    }

    [Fact]
    public void Ten_bit_H264_is_re_encoded()
        => Assert.Equal(Fix.Video, Plan(Media(V("h264", "yuv420p10le"), A(1, "aac")), ".mp4")!.Fix);

    [Fact]
    public void HEVC_kept_in_an_MP4_is_tagged_for_Safari()
    {
        var plan = Plan(Media(V("hevc"), A(1, "aac")), ".mkv", new PlayRules(HevcPlays: true))!;
        Assert.Equal(Fix.Remux, plan.Fix);
        Assert.Contains("hvc1", plan.Arguments);
    }

    [Fact]
    public void VP8_outside_WebM_is_re_encoded_because_an_MP4_cant_hold_it()
        => Assert.Equal(Fix.Video, Plan(Media(V("vp8"), A(1, "ac3")), ".mkv", new PlayRules(MkvPlays: true))!.Fix);

    [Fact]
    public void Picture_subtitles_are_left_out_and_text_subtitles_kept()
    {
        var plan = Plan(Media(V("h264"), A(1, "aac"), new MediaStream(2, "subtitle", "subrip", null, 0, false),
            new MediaStream(3, "subtitle", "hdmv_pgs_subtitle", null, 0, false)), ".mkv")!;
        var args = string.Join(" ", plan.Arguments);
        Assert.Contains("-map 0:2 -c:s:0 mov_text", args);
        Assert.DoesNotContain("0:3", args);
        Assert.Contains(plan.Notes, n => n.Contains("picture subtitle"));
    }

    [Theory]
    [InlineData("h264_nvenc", "-cq 23")]
    [InlineData("h264_qsv", "-global_quality 23")]
    [InlineData("libx264", "-crf 23")]
    public void Each_encoder_gets_its_own_quality_setting(string encoder, string expected)
    {
        var plan = Plan(Media(V("wmv3"), A(1, "wmav2")), ".wmv", encode: new EncodeOptions(encoder, 23))!;
        Assert.Contains(expected, string.Join(" ", plan.Arguments));
    }

    [Fact]
    public void The_output_goes_next_to_the_original()
    {
        var dir = Path.Combine("lib", "a");
        Assert.Equal(Path.Combine(dir, "clip.mp4"), Planner.OutputPath(Path.Combine(dir, "clip.avi"), _ => false));
        Assert.Equal(Path.Combine(dir, "clip.web.mp4"), Planner.OutputPath(Path.Combine(dir, "clip.mp4"), _ => false));
        var taken = new HashSet<string> { Path.Combine(dir, "clip.mp4"), Path.Combine(dir, "clip.web.mp4") };
        Assert.Equal(Path.Combine(dir, "clip.web-2.mp4"), Planner.OutputPath(Path.Combine(dir, "clip.mkv"), taken.Contains));
    }

    [Fact]
    public void Verify_catches_a_short_or_silent_result()
    {
        var source = Media(V("mpeg4"), A(1, "mp3"));
        var plan = Plan(source, ".avi")!;
        Assert.Null(Planner.Verify(source, new Probe(120.2, [V("h264"), A(1, "mp3")]), plan));
        Assert.NotNull(Planner.Verify(source, new Probe(60, [V("h264"), A(1, "mp3")]), plan));
        Assert.NotNull(Planner.Verify(source, new Probe(120, [V("h264")]), plan));
        Assert.NotNull(Planner.Verify(source, new Probe(120, [V("mpeg4"), A(1, "mp3")]), plan));
    }
}

public class FfmpegMessageTests
{
    [Fact]
    public void Drops_the_demuxer_prefix()
        => Assert.Equal("Length 8 exceeds max length 4.", Ffmpeg.Clean("[matroska,webm @ 0x55da58f9d4c0] Length 8 exceeds max length 4."));
}
