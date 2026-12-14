using System.Diagnostics;

namespace ImageDuplicates;

/// <summary>
/// A second look at two images whose 64-bit hashes match. The hash only sees an 8 × 8 summary of the picture,
/// so two shots of the same pose with a different facial expression or a moved hand hash the same. This
/// shrinks each image to 96 × 96 grey pixels, evens out brightness and contrast, and compares them in small
/// overlapping blocks. A resized or recompressed copy differs a little everywhere; a different shot differs a
/// lot somewhere, and the most different block decides.
/// </summary>
/// <summary>An image shrunk to <see cref="PixelCheck.Size"/> squared grey bytes, with their mean and spread.</summary>
public sealed record Signature(byte[] Pixels, float Mean, float Spread);

public static class PixelCheck
{
    public const int Size = 96;
    private const int Block = 8;
    private const int Stride = 4;

    /// <summary>How far the most different block may be from the kept image, per preset. Resized, recompressed and
    /// converted copies (PNG, WebP, a quarter of the size, JPEG quality 35) stay under 0.06. A changed mouth or eye
    /// measured 0.19 on a face a twentieth of the picture wide and over 0.6 on larger faces. A watermark or a crop
    /// also measures far over these, so those copies need the check turned off.</summary>
    public static double Tolerance(int distance) => distance switch
    {
        <= 4 => 0.10,
        <= 8 => 0.15,
        _ => 0.25,
    };

    /// <summary>The image as 96 × 96 normalised grey values, or null when it can't be read. Decodes with the
    /// ffmpeg Cove already uses, so no image library ships with the extension.</summary>
    public static Signature? Load(string path, string? ffmpeg = null, TimeSpan? timeout = null)
    {
        try
        {
            var start = new ProcessStartInfo(string.IsNullOrWhiteSpace(ffmpeg) ? "ffmpeg" : ffmpeg)
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
            };
            foreach (var arg in new[] { "-v", "error", "-nostdin", "-i", path, "-frames:v", "1",
                "-vf", $"scale={Size}:{Size}:flags=area,format=gray,boxblur=1:1", "-f", "rawvideo", "-pix_fmt", "gray", "-" })
                start.ArgumentList.Add(arg);
            using var process = Process.Start(start);
            if (process is null)
                return null;
            _ = process.StandardError.ReadToEndAsync();
            using var output = new MemoryStream();
            var copy = process.StandardOutput.BaseStream.CopyToAsync(output);
            if (!copy.Wait(timeout ?? TimeSpan.FromSeconds(30)))
            {
                try { process.Kill(true); } catch (InvalidOperationException) { }
                return null;
            }
            process.WaitForExit();
            var bytes = output.ToArray();
            if (process.ExitCode != 0 || bytes.Length < Size * Size)
                return null;
            return Summarise(bytes.AsSpan(0, Size * Size).ToArray());
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or IOException or InvalidOperationException)
        {
            return null;
        }
    }

    /// <summary>Keeps the grey bytes with their mean and spread, so a brighter or more contrasty copy still
    /// matches once both are normalised. A flat image keeps a spread of 1 rather than amplify noise.</summary>
    public static Signature Summarise(byte[] pixels)
    {
        var mean = pixels.Average(p => (double)p);
        var spread = Math.Sqrt(pixels.Average(p => (p - mean) * (p - mean)));
        return new Signature(pixels, (float)mean, (float)Math.Max(1, spread));
    }

    /// <summary>The most different block's mean difference, in units of each image's brightness spread. Each block's
    /// own average is taken out first, so a copy that was brightened or had its contrast changed still lines up:
    /// what counts is the shapes inside the block, such as a mouth or an eye.</summary>
    public static double Difference(Signature a, Signature b)
    {
        var worst = 0.0;
        Span<float> da = stackalloc float[Block * Block];
        Span<float> db = stackalloc float[Block * Block];
        for (var by = 0; by + Block <= Size; by += Stride)
            for (var bx = 0; bx + Block <= Size; bx += Stride)
            {
                double ma = 0, mb = 0;
                var k = 0;
                for (var y = by; y < by + Block; y++)
                    for (var x = bx; x < bx + Block; x++, k++)
                    {
                        var i = y * Size + x;
                        da[k] = a.Pixels[i] / a.Spread;
                        db[k] = b.Pixels[i] / b.Spread;
                        ma += da[k];
                        mb += db[k];
                    }
                ma /= da.Length;
                mb /= db.Length;
                var sum = 0.0;
                for (k = 0; k < da.Length; k++)
                    sum += Math.Abs(da[k] - ma - (db[k] - mb));
                worst = Math.Max(worst, sum / da.Length);
            }
        return worst;
    }
}
