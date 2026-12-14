using System.Diagnostics;
using ImageDuplicates;
using Xunit;

public class PixelCheckTests
{
    private const int N = PixelCheck.Size;

    private static byte[] Scene(int seed)
    {
        var random = new Random(seed);
        var pixels = new byte[N * N];
        for (var y = 0; y < N; y++)
            for (var x = 0; x < N; x++)
                pixels[y * N + x] = (byte)Math.Clamp(110 + 60 * Math.Sin(x / 7.0 + seed) * Math.Cos(y / 11.0) + random.Next(-4, 5), 0, 255);
        return pixels;
    }

    [Fact]
    public void ACopyWithNoiseOrOtherBrightnessMatches()
    {
        var original = Scene(1);
        var random = new Random(2);
        var noisy = original.Select(p => (byte)Math.Clamp(p + random.Next(-3, 4), 0, 255)).ToArray();
        var brighter = original.Select(p => (byte)Math.Clamp(p * 1.1 + 12, 0, 255)).ToArray();
        var a = PixelCheck.Summarise(original);
        Assert.True(PixelCheck.Difference(a, PixelCheck.Summarise(noisy)) <= PixelCheck.Tolerance(0));
        Assert.True(PixelCheck.Difference(a, PixelCheck.Summarise(brighter)) <= PixelCheck.Tolerance(0));
    }

    [Fact]
    public void ASmallLocalChangeDoesNotMatch()
    {
        // Like a different mouth: a 6 × 4 patch out of 96 × 96 changes.
        var original = Scene(1);
        var changed = (byte[])original.Clone();
        for (var y = 60; y < 64; y++)
            for (var x = 40; x < 46; x++)
                changed[y * N + x] = (byte)(changed[y * N + x] > 128 ? 30 : 220);
        Assert.True(PixelCheck.Difference(PixelCheck.Summarise(original), PixelCheck.Summarise(changed)) > PixelCheck.Tolerance(4));
    }

    [Fact]
    public void ADifferentPictureDoesNotMatchAtAnyPreset()
        => Assert.True(PixelCheck.Difference(PixelCheck.Summarise(Scene(1)), PixelCheck.Summarise(Scene(5))) > PixelCheck.Tolerance(12));

    [Fact]
    public void ReadsImagesWithFfmpeg()
    {
        var dir = Directory.CreateTempSubdirectory("pixelcheck");
        try
        {
            string Make(string name, string input, string extra = "")
            {
                var path = Path.Combine(dir.FullName, name);
                var start = new ProcessStartInfo("ffmpeg") { RedirectStandardError = true, UseShellExecute = false };
                foreach (var arg in $"-v error {input} -frames:v 1 {extra} -y".Split(' ', StringSplitOptions.RemoveEmptyEntries).Append(path))
                    start.ArgumentList.Add(arg);
                try
                {
                    using var process = Process.Start(start)!;
                    process.WaitForExit();
                }
                catch (System.ComponentModel.Win32Exception)
                {
                    return "";
                }
                return path;
            }
            var big = Make("big.png", "-f lavfi -i testsrc2=size=640x480:duration=1");
            if (big == "")
                return; // no ffmpeg on this machine
            // A half-size, lower-quality JPEG of the same picture, as a re-upload would be.
            var small = Make("small.jpg", "-i " + big, "-vf scale=320:240 -q:v 8");
            var a = PixelCheck.Load(big);
            var b = PixelCheck.Load(small);
            Assert.NotNull(a);
            Assert.NotNull(b);
            Assert.True(PixelCheck.Difference(a!, b!) <= PixelCheck.Tolerance(0));
            Assert.Null(PixelCheck.Load(Path.Combine(dir.FullName, "missing.jpg")));
        }
        finally
        {
            dir.Delete(true);
        }
    }
}
