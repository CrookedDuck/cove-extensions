using VideoCheck;
using Xunit;

/// <summary>Runs the real ffmpeg on small generated clips. Skipped where ffmpeg isn't installed.</summary>
public sealed class FfmpegTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("video-check-").FullName;
    private readonly Ffmpeg _ffmpeg = Ffmpeg.Locate(null, null);

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private bool Available => File.Exists(_ffmpeg.FfmpegPath);

    private async Task<string> MakeAsync(string name, params string[] encode)
    {
        var path = Path.Combine(_dir, name);
        var args = new List<string> { "-hide_banner", "-nostdin", "-y", "-v", "error",
            "-f", "lavfi", "-i", "testsrc2=size=320x240:rate=25:duration=30", "-f", "lavfi", "-i", "sine=frequency=440:duration=30" };
        args.AddRange(encode);
        args.Add(path);
        var run = await _ffmpeg.RunAsync(_ffmpeg.FfmpegPath, args, TimeSpan.FromMinutes(2), null, default);
        Assert.True(run.ExitCode == 0, run.Errors);
        return path;
    }

    private async Task<(Probe Output, ConversionPlan Plan)> ConvertAsync(string source)
    {
        var probe = await _ffmpeg.ProbeAsync(source, default);
        var output = Planner.OutputPath(source, File.Exists) + ".partial";
        var plan = Planner.Build(probe, Path.GetExtension(source), source, output, new PlayRules(), new EncodeOptions(Preset: "ultrafast"))!;
        var run = await _ffmpeg.RunAsync(_ffmpeg.FfmpegPath, plan.Arguments, TimeSpan.FromMinutes(5), null, default);
        Assert.True(run.ExitCode == 0, run.Errors);
        var converted = await _ffmpeg.ProbeAsync(output, default);
        Assert.Null(Planner.Verify(probe, converted, plan));
        return (converted, plan);
    }

    [Fact]
    public async Task DivX_AVI_becomes_an_H264_MP4()
    {
        if (!Available) return;
        var (output, plan) = await ConvertAsync(await MakeAsync("divx.avi", "-c:v", "mpeg4", "-c:a", "libmp3lame"));
        Assert.Equal(Fix.Video, plan.Fix);
        Assert.Equal("h264", output.Video!.Codec);
        Assert.Equal("yuv420p", output.Video.PixelFormat);
        Assert.Equal("mp3", output.Audio.Single().Codec);
    }

    [Fact]
    public async Task AC3_MKV_keeps_its_picture_and_gets_AAC_sound()
    {
        if (!Available) return;
        var (output, plan) = await ConvertAsync(await MakeAsync("ac3.mkv", "-c:v", "libx264", "-preset", "ultrafast", "-c:a", "ac3"));
        Assert.Equal(Fix.Audio, plan.Fix);
        Assert.Equal("h264", output.Video!.Codec);
        Assert.Equal("aac", output.Audio.Single().Codec);
    }

    [Fact]
    public async Task A_clean_file_passes_the_check()
    {
        if (!Available) return;
        var path = await MakeAsync("clean.mkv", "-c:v", "libx264", "-preset", "ultrafast", "-c:a", "aac");
        var quick = await FileCheck.RunAsync(_ffmpeg, path, new FileInfo(path).Length, 30, thorough: false, null, default);
        Assert.Equal(Health.Ok, quick.Health);
        var full = await FileCheck.RunAsync(_ffmpeg, path, new FileInfo(path).Length, 30, thorough: true, null, default);
        Assert.Equal(Health.Ok, full.Health);
    }

    [Fact]
    public async Task A_download_that_stops_halfway_is_damaged()
    {
        if (!Available) return;
        var path = await MakeAsync("cut.mkv", "-c:v", "libx264", "-preset", "ultrafast", "-c:a", "aac");
        // The header still says 30 seconds; the second half is gone.
        using (var file = File.Open(path, FileMode.Open))
            file.SetLength(file.Length / 2);
        var quick = await FileCheck.RunAsync(_ffmpeg, path, new FileInfo(path).Length, 30, thorough: false, null, default);
        Assert.Equal(Health.Damaged, quick.Health);
        var full = await FileCheck.RunAsync(_ffmpeg, path, new FileInfo(path).Length, 30, thorough: true, null, default);
        Assert.Equal(Health.Damaged, full.Health);
    }

    [Fact]
    public async Task Garbage_is_damaged()
    {
        if (!Available) return;
        var path = Path.Combine(_dir, "garbage.mp4");
        await File.WriteAllBytesAsync(path, Enumerable.Range(0, 100_000).Select(i => (byte)(i * 7)).ToArray());
        var result = await FileCheck.RunAsync(_ffmpeg, path, 100_000, 0, thorough: false, null, default);
        Assert.Equal(Health.Damaged, result.Health);
    }

    [Fact]
    public async Task Ten_bit_H264_is_noticed()
    {
        if (!Available) return;
        var path = await MakeAsync("10bit.mp4", "-c:v", "libx264", "-preset", "ultrafast", "-pix_fmt", "yuv422p", "-c:a", "aac");
        var result = await FileCheck.RunAsync(_ffmpeg, path, new FileInfo(path).Length, 30, thorough: false, null, default);
        Assert.True(result.TenBitH264);
    }
}
