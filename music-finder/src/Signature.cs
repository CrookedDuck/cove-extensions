// The fingerprint Shazam's servers expect. Ported from shazamio-core (MIT, Copyright (c) 2024 dotX12), which follows
// the algorithm documented by SongRec. See THIRD-PARTY-NOTICES.md.
using System.Buffers.Binary;

namespace MusicFinder;

/// <summary>One loud point in the sound: when (in steps of 128 samples), how loud, and at which frequency.</summary>
public readonly record struct Peak(uint Pass, ushort Magnitude, ushort Bin);

/// <summary>Turns 16 kHz mono sound into a Shazam signature. Only this signature is sent, never the sound.</summary>
public sealed class Signature
{
    public const int SampleRate = 16000;
    private const int Window = 2048, Step = 128, Bins = Window / 2 + 1, Ring = 256, Delay = 46;
    private const string UriPrefix = "data:audio/vnd.shazam.sig;base64,";

    private static readonly float[] Hanning = [.. Enumerable.Range(1, Window).Select(i => (float)(0.5 * (1 - Math.Cos(2 * Math.PI * i / (Window + 1)))))];
    private static readonly int[] NeighborBins = [-10, -7, -4, -3, 1, 2, 5, 8];
    private static readonly int[] NeighborPasses = [-53, -45, 165, 172, 179, 186, 193, 200, 214, 221, 228, 235, 242, 249];

    private Signature(int samples) => Samples = samples;

    public int Samples { get; }
    /// <summary>Peaks per band: 250–520 Hz, 520–1450 Hz, 1450–3500 Hz and 3500–5500 Hz.</summary>
    public IReadOnlyList<List<Peak>> Bands { get; } = [[], [], [], []];
    public int PeakCount => Bands.Sum(band => band.Count);
    public int Milliseconds => (int)((long)Samples * 1000 / SampleRate);

    public static Signature From(ReadOnlySpan<short> samples)
    {
        var signature = new Signature(samples.Length);
        var ring = new short[Window];
        var ringAt = 0;
        var raw = NewRing();
        var spread = NewRing();
        var re = new double[Window];
        var im = new double[Window];

        for (var pass = 0; (pass + 1) * Step <= samples.Length; pass++)
        {
            samples.Slice(pass * Step, Step).CopyTo(ring.AsSpan(ringAt));
            ringAt = (ringAt + Step) & (Window - 1);
            for (var i = 0; i < Window; i++)
            {
                re[i] = ring[(i + ringAt) & (Window - 1)] * Hanning[i];
                im[i] = 0;
            }
            Fft(re, im);
            var power = raw[pass & (Ring - 1)];
            for (var i = 0; i < Bins; i++)
                power[i] = (float)Math.Max((re[i] * re[i] + im[i] * im[i]) / (1 << 17), 1e-10);
            Spread(power, spread, pass);
            if (pass + 1 >= Delay)
                signature.FindPeaks(raw, spread, pass + 1);
        }
        return signature;
    }

    private static float[][] NewRing() => [.. Enumerable.Range(0, Ring).Select(_ => new float[Bins])];

    private static void Spread(float[] power, float[][] spread, int pass)
    {
        var row = spread[pass & (Ring - 1)];
        power.CopyTo(row, 0);
        for (var i = 0; i < Bins - 2; i++)
            row[i] = Math.Max(row[i], Math.Max(row[i + 1], row[i + 2]));
        foreach (var back in (ReadOnlySpan<int>)[1, 3, 6])
        {
            var former = spread[(pass - back) & (Ring - 1)];
            for (var i = 0; i < Bins; i++)
                former[i] = Math.Max(former[i], row[i]);
        }
    }

    private void FindPeaks(float[][] raw, float[][] spread, int done)
    {
        var now = raw[(done - Delay) & (Ring - 1)];
        var near = spread[(done - 49) & (Ring - 1)];
        for (var bin = 10; bin <= 1014; bin++)
        {
            var value = now[bin];
            if (value < 1f / 64 || value < near[bin - 1])
                continue;
            var loudest = 0f;
            foreach (var offset in NeighborBins)
                loudest = Math.Max(loudest, near[bin + offset]);
            foreach (var offset in NeighborPasses)
                loudest = Math.Max(loudest, spread[(done + offset) & (Ring - 1)][bin - 1]);
            if (value <= loudest)
                continue;

            var magnitude = Loudness(value);
            var before = Loudness(now[bin - 1]);
            var after = Loudness(now[bin + 1]);
            var curve = magnitude * 2 - before - after;
            var shift = curve > 0 ? (int)((after - before) * 32 / curve) : 0;
            var corrected = (ushort)Math.Clamp(bin * 64 + shift, 0, ushort.MaxValue);
            var band = (int)(corrected * (SampleRate / 2f / 1024 / 64)) switch
            {
                >= 250 and < 520 => 0,
                >= 520 and < 1450 => 1,
                >= 1450 and < 3500 => 2,
                >= 3500 and <= 5500 => 3,
                _ => -1,
            };
            if (band >= 0)
                Bands[band].Add(new Peak((uint)(done - Delay), (ushort)Math.Clamp(magnitude, 0, ushort.MaxValue), corrected));
        }
    }

    private static float Loudness(float power) => Math.Max(MathF.Log(power), 1f / 64) * 1477.3f + 6144;

    /// <summary>In-place radix-2 FFT.</summary>
    private static void Fft(double[] re, double[] im)
    {
        var n = re.Length;
        for (int i = 1, j = 0; i < n; i++)
        {
            var bit = n >> 1;
            for (; (j & bit) != 0; bit >>= 1)
                j ^= bit;
            j ^= bit;
            if (i < j)
            {
                (re[i], re[j]) = (re[j], re[i]);
                (im[i], im[j]) = (im[j], im[i]);
            }
        }
        for (var size = 2; size <= n; size <<= 1)
        {
            var half = size / 2;
            var stride = n / size;
            for (var start = 0; start < n; start += size)
                for (var k = 0; k < half; k++)
                {
                    var (c, s) = (Cos[k * stride], Sin[k * stride]);
                    int a = start + k, b = a + half;
                    var (x, y) = (re[b] * c - im[b] * s, re[b] * s + im[b] * c);
                    (re[b], im[b]) = (re[a] - x, im[a] - y);
                    (re[a], im[a]) = (re[a] + x, im[a] + y);
                }
        }
    }

    private static readonly double[] Cos = [.. Enumerable.Range(0, Window / 2).Select(i => Math.Cos(2 * Math.PI * i / Window))];
    private static readonly double[] Sin = [.. Enumerable.Range(0, Window / 2).Select(i => -Math.Sin(2 * Math.PI * i / Window))];

    public byte[] Encode()
    {
        var body = new List<byte>();
        Span<byte> four = stackalloc byte[4];
        void U32(List<byte> to, uint value)
        {
            for (var shift = 0; shift < 32; shift += 8)
                to.Add((byte)(value >> shift));
        }
        void U16(List<byte> to, ushort value)
        {
            to.Add((byte)value);
            to.Add((byte)(value >> 8));
        }

        for (var band = 0; band < Bands.Count; band++)
        {
            if (Bands[band].Count == 0)
                continue;
            var peaks = new List<byte>();
            uint pass = 0;
            foreach (var peak in Bands[band])
            {
                if (peak.Pass - pass >= 255)
                {
                    peaks.Add(0xff);
                    U32(peaks, peak.Pass);
                    pass = peak.Pass;
                }
                peaks.Add((byte)(peak.Pass - pass));
                U16(peaks, peak.Magnitude);
                U16(peaks, peak.Bin);
                pass = peak.Pass;
            }
            U32(body, 0x60030040u + (uint)band);
            U32(body, (uint)peaks.Count);
            body.AddRange(peaks);
            while (body.Count % 4 != 0)
                body.Add(0);
        }

        var size = (uint)body.Count + 8;
        var bytes = new List<byte>();
        uint[] header = [0xcafe2580, 0, size, 0x94119c00, 0, 0, 0, 3u << 27, 0, 0,
            (uint)Samples + (uint)(SampleRate * 0.24f), (15u << 19) + 0x40000, 0x40000000, size];
        foreach (var field in header)
            U32(bytes, field);
        bytes.AddRange(body);
        var result = bytes.ToArray();
        BinaryPrimitives.WriteUInt32LittleEndian(four, Crc32(result.AsSpan(8)));
        four.CopyTo(result.AsSpan(4));
        return result;
    }

    public string ToUri() => UriPrefix + Convert.ToBase64String(Encode());

    private static uint Crc32(ReadOnlySpan<byte> data)
    {
        var crc = uint.MaxValue;
        foreach (var value in data)
        {
            crc ^= value;
            for (var bit = 0; bit < 8; bit++)
                crc = (crc >> 1) ^ (0xEDB88320u & (uint)-(int)(crc & 1));
        }
        return ~crc;
    }
}
