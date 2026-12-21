using System.Diagnostics;
using MusicFinder;
using Xunit;

/// <summary>Runs the real ffmpeg. Skipped where it isn't installed.</summary>
public sealed class SoundTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("music-finder-").FullName;

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private string? Make(string name, params string[] args)
    {
        var path = Path.Combine(_dir, name);
        try
        {
            using var process = Process.Start("ffmpeg", ["-hide_banner", "-nostdin", "-v", "error", .. args, path]);
            process.WaitForExit();
            Assert.Equal(0, process.ExitCode);
            return path;
        }
        catch (System.ComponentModel.Win32Exception)
        {
            return null;
        }
    }

    [Fact]
    public async Task Reads_16_kHz_mono_from_a_position()
    {
        if (Make("a.mkv", "-f", "lavfi", "-i", "testsrc2=size=64x64:rate=5:duration=20", "-f", "lavfi", "-i", "sine=frequency=440:duration=20:sample_rate=48000", "-ac", "2") is not { } path)
            return;
        var samples = await Sound.ReadAsync("ffmpeg", path, 5, 12, default);
        Assert.InRange(samples.Length, 12 * 16000 - 200, 12 * 16000 + 200);
        // 440 Hz crosses zero 880 times a second.
        var crossings = samples.Zip(samples.Skip(1)).Count(pair => pair.First < 0 != pair.Second < 0);
        Assert.InRange(crossings, 880 * 12 - 60, 880 * 12 + 60);
    }

    [Fact]
    public async Task A_silent_file_has_no_samples_and_a_broken_one_says_so()
    {
        if (Make("b.mkv", "-f", "lavfi", "-i", "testsrc2=size=64x64:rate=5:duration=2") is not { } path)
            return;
        Assert.Empty(await Sound.ReadAsync("ffmpeg", path, 0, 12, default));
        var broken = Path.Combine(_dir, "c.mp4");
        await File.WriteAllTextAsync(broken, "not a video");
        await Assert.ThrowsAsync<InvalidDataException>(() => Sound.ReadAsync("ffmpeg", broken, 0, 12, default));
    }
}
