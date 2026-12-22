using System.Buffers.Binary;
using VideoCheck;
using Xunit;

/// <summary>Leftover DRM headers (pssh boxes), which make Firefox wait for a decryption key on clear files.</summary>
public sealed class Mp4BoxesTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("video-check-pssh-").FullName;
    private readonly Ffmpeg _ffmpeg = Ffmpeg.Locate(null, null);

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private static byte[] Box(string type, byte[] body)
    {
        var box = new byte[8 + body.Length];
        BinaryPrimitives.WriteUInt32BigEndian(box, (uint)box.Length);
        System.Text.Encoding.ASCII.GetBytes(type).CopyTo(box, 4);
        body.CopyTo(box, 8);
        return box;
    }

    // A Widevine pssh box: version/flags, system id, data.
    private static byte[] Pssh() => Box("pssh", [0, 0, 0, 0, .. Convert.FromHexString("edef8ba979d64acea3c827dcd51d21ed"), 0, 0, 0, 4, 1, 2, 3, 4]);

    /// <summary>Appends a pssh box to the moov box, which ffmpeg writes last unless faststart is on.</summary>
    private static void AddPssh(string path)
    {
        var bytes = File.ReadAllBytes(path).ToList();
        long position = 0, moov = -1;
        while (position + 8 <= bytes.Count)
        {
            var size = BinaryPrimitives.ReadUInt32BigEndian(bytes.GetRange((int)position, 4).ToArray());
            if (System.Text.Encoding.ASCII.GetString(bytes.GetRange((int)position + 4, 4).ToArray()) == "moov")
                moov = position;
            position += size;
        }
        Assert.True(moov >= 0);
        var moovSize = BinaryPrimitives.ReadUInt32BigEndian(bytes.GetRange((int)moov, 4).ToArray());
        Assert.Equal(bytes.Count, moov + moovSize);
        var pssh = Pssh();
        bytes.AddRange(pssh);
        var header = new byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(header, (uint)(moovSize + pssh.Length));
        for (var i = 0; i < 4; i++)
            bytes[(int)moov + i] = header[i];
        File.WriteAllBytes(path, bytes.ToArray());
    }

    [Fact]
    public void Finds_pssh_in_moov_and_moof_and_blanks_it_in_place()
    {
        var path = Path.Combine(_dir, "boxes.mp4");
        byte[] file = [.. Box("ftyp", "isom"u8.ToArray()), .. Box("moov", [.. Box("mvhd", new byte[12]), .. Pssh()]),
            .. Box("moof", Pssh()), .. Box("mdat", new byte[32])];
        File.WriteAllBytes(path, file);

        Assert.True(Mp4Boxes.HasPssh(path));
        Assert.Equal(2, Mp4Boxes.Neutralize(path));
        Assert.False(Mp4Boxes.HasPssh(path));
        var after = File.ReadAllBytes(path);
        Assert.Equal(file.Length, after.Length);
        Assert.Equal(2, System.Text.Encoding.ASCII.GetString(after).Split("free").Length - 1);
    }

    [Fact]
    public void Clean_and_truncated_files_have_no_pssh()
    {
        var clean = Path.Combine(_dir, "clean.mp4");
        File.WriteAllBytes(clean, [.. Box("ftyp", "isom"u8.ToArray()), .. Box("moov", Box("mvhd", new byte[12]))]);
        Assert.False(Mp4Boxes.HasPssh(clean));

        var broken = Path.Combine(_dir, "broken.mp4");
        byte[] cut = [.. Box("ftyp", "isom"u8.ToArray()), 0, 0, 0x10, 0, (byte)'m', (byte)'o', (byte)'o', (byte)'v', 1, 2];
        File.WriteAllBytes(broken, cut);
        Assert.False(Mp4Boxes.HasPssh(broken));
    }

    [Fact]
    public void A_playable_MP4_with_a_DRM_header_is_copied_into_a_new_MP4()
    {
        var verdict = Playability.Judge("mp4", "h264", "aac", new PlayRules(), drmHeader: true);
        Assert.Equal(Fix.Remux, verdict.Fix);
        Assert.Contains(Playability.DrmHeaderReason, verdict.Reasons);
        Assert.Equal(Fix.None, Playability.Judge("mp4", "h264", "aac", new PlayRules()).Fix);
    }

    [Fact]
    public async Task The_file_check_flags_the_header_and_the_conversion_output_has_none()
    {
        if (!File.Exists(_ffmpeg.FfmpegPath))
            return;
        var source = Path.Combine(_dir, "drm.mp4");
        var make = await _ffmpeg.RunAsync(_ffmpeg.FfmpegPath, ["-hide_banner", "-nostdin", "-y", "-v", "error",
            "-f", "lavfi", "-i", "testsrc2=size=320x240:rate=25:duration=5", "-f", "lavfi", "-i", "sine=duration=5",
            "-c:v", "libx264", "-preset", "ultrafast", "-c:a", "aac", source], TimeSpan.FromMinutes(1), null, default);
        Assert.True(make.ExitCode == 0, make.Errors);
        AddPssh(source);

        var check = await FileCheck.RunAsync(_ffmpeg, source, new FileInfo(source).Length, 5, thorough: false, null, default);
        Assert.Equal(Health.Ok, check.Health);
        Assert.True(check.DrmHeader);

        var probe = await _ffmpeg.ProbeAsync(source, default);
        var output = Path.Combine(_dir, "drm.web.mp4.partial");
        var plan = Planner.Build(probe, ".mp4", source, output, new PlayRules(), new EncodeOptions(), drmHeader: true)!;
        Assert.Equal(Fix.Remux, plan.Fix);
        Assert.Contains("-c:v", plan.Arguments);
        Assert.Equal("copy", plan.Arguments[plan.Arguments.ToList().IndexOf("-c:v") + 1]);
        var run = await _ffmpeg.RunAsync(_ffmpeg.FfmpegPath, plan.Arguments, TimeSpan.FromMinutes(1), null, default);
        Assert.True(run.ExitCode == 0, run.Errors);
        Mp4Boxes.Neutralize(output);
        Assert.False(Mp4Boxes.HasPssh(output));
        Assert.Null(Planner.Verify(probe, await _ffmpeg.ProbeAsync(output, default), plan));
    }
}
