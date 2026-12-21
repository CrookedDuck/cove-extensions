using System.Buffers.Binary;
using MusicFinder;
using Xunit;

public sealed class SignatureTests
{
    /// <summary>12 seconds of chirps, a changing chord and repeatable noise. data/tune.uri is shazamio-core 2.0.0's signature of the same samples.</summary>
    internal static short[] Tune()
    {
        int[] notes = [262, 330, 392, 523, 440, 349];
        long seed = 12345;
        var samples = new short[12 * Signature.SampleRate];
        for (var i = 0; i < samples.Length; i++)
        {
            var t = i / 16000d;
            seed = (seed * 1103515245 + 12345) & 0x7fffffff;
            var note = notes[(int)(t * 2) % notes.Length];
            var v = 0.25 * Math.Sin(2 * Math.PI * note * t) + 0.2 * Math.Sin(2 * Math.PI * note * 4 * t) + 0.15 * Math.Sin(2 * Math.PI * note * 9 * t);
            v += 0.15 * Math.Sin(2 * Math.PI * (300 + 180 * t) * t) + 0.05 * (seed / (double)0x7fffffff * 2 - 1);
            samples[i] = (short)Math.Floor(v * 20000);
        }
        return samples;
    }

    private static List<(int Band, uint Pass, int Magnitude, int Bin)> Peaks(byte[] data)
    {
        var peaks = new List<(int, uint, int, int)>();
        uint U32(int at) => BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(at));
        int U16(int at) => BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(at));
        for (var at = 56; at < data.Length;)
        {
            var band = (int)(U32(at) - 0x60030040);
            var length = (int)U32(at + 4);
            uint pass = 0;
            for (var p = at + 8; p < at + 8 + length;)
            {
                if (data[p] == 0xff)
                {
                    pass = U32(p + 1);
                    p += 5;
                    continue;
                }
                pass += data[p];
                peaks.Add((band, pass, U16(p + 1), U16(p + 3)));
                p += 5;
            }
            at += 8 + length + (4 - length % 4) % 4;
        }
        return peaks;
    }

    [Fact]
    public void Matches_the_reference_library()
    {
        var uri = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "data", "tune.uri")).Trim();
        var expected = Convert.FromBase64String(uri[(uri.IndexOf(',') + 1)..]);
        var signature = Signature.From(Tune());
        var actual = signature.Encode();

        // Everything in the header but the checksum and the sizes.
        Assert.Equal(expected[..4], actual[..4]);
        Assert.Equal(expected[12..48], actual[12..48]);

        // The reference rescales the samples and rounds its FFT to 32 bits, so values are off by a hair and a few borderline peaks differ.
        var want = Peaks(expected);
        var got = Peaks(actual).ToLookup(p => (p.Band, p.Pass));
        Assert.True(want.Count > 100, $"{want.Count} peaks");
        var same = want.Count(w => got[(w.Band, w.Pass)].Any(g => Math.Abs(g.Bin - w.Bin) <= 2 && Math.Abs(g.Magnitude - w.Magnitude) <= 40));
        Assert.True(same >= want.Count * 0.98, $"{same} of {want.Count} peaks match");
        Assert.InRange(signature.PeakCount, want.Count * 0.99, want.Count * 1.01);
    }

    [Fact]
    public void Header_sizes_and_checksum_describe_the_body()
    {
        var data = Signature.From(Tune()).Encode();
        Assert.Equal((uint)data.Length - 48, BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(8)));
        Assert.Equal((uint)data.Length - 48, BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(52)));
        // CRC-32 of everything after the checksum, worked out bit by bit.
        var crc = data.Skip(8).Aggregate(uint.MaxValue, (sum, value) =>
            Enumerable.Range(0, 8).Aggregate(sum ^ value, (c, _) => (c & 1) != 0 ? (c >> 1) ^ 0xEDB88320u : c >> 1)) ^ uint.MaxValue;
        Assert.Equal(crc, BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(4)));
    }

    [Fact]
    public void Silence_has_no_peaks() => Assert.Equal(0, Signature.From(new short[Signature.SampleRate * 12]).PeakCount);
}
