namespace VideoCheck;

/// <summary>What it takes to make a file play on Direct in the browser.</summary>
public enum Fix
{
    /// <summary>Plays as it is.</summary>
    None,
    /// <summary>The streams play, the container does not: copied into an MP4 without re-encoding. Quick and lossless.</summary>
    Remux,
    /// <summary>The picture plays, the sound does not: the video is copied and the audio becomes AAC.</summary>
    Audio,
    /// <summary>The picture does not play: re-encoded to H.264 (and AAC) in an MP4.</summary>
    Video,
}

/// <summary>Which files count as playable. HEVC and MKV play in some browsers and not in others.</summary>
public sealed record PlayRules(bool HevcPlays = false, bool MkvPlays = false);

public sealed record Verdict(Fix Fix, IReadOnlyList<string> Reasons);

/// <summary>
/// Decides from a file's container and codecs whether Cove's player can start it on Direct. It follows the
/// player's own rules (Cove's ui/src/utils/directPlayCapability.ts): WMV, ASF and AVI always go to the
/// transcode, and AC-3, E-AC-3, DTS and TrueHD audio play silently. On top of those it counts only the codecs
/// every current browser decodes, because the player otherwise asks the browser and a "no" also ends on the
/// transcode.
/// </summary>
public static class Playability
{
    // Containers every browser opens. MP4 and QuickTime share a demuxer.
    private static readonly HashSet<string> PlayableContainers = ["mp4", "m4v", "mov", "webm"];
    private static readonly HashSet<string> PlayableVideo = ["h264", "avc", "vp8", "vp9", "av1"];
    private static readonly HashSet<string> HevcNames = ["hevc", "h265"];
    // Audio a browser decodes inside the containers above. Everything else is converted to AAC.
    private static readonly HashSet<string> PlayableAudio = ["aac", "mp3", "opus", "vorbis", "flac"];
    // The player starts these on Direct and the picture plays with no sound.
    private static readonly HashSet<string> SilentAudio = ["ac3", "eac3", "ec-3", "dts", "dts-hd", "truehd", "mlp"];
    // Video codecs an MP4 can carry as they are, so a remux needs no re-encode.
    private static readonly HashSet<string> Mp4Video = ["h264", "avc", "hevc", "h265", "av1", "vp9"];
    // Audio kept as it is in the converted MP4. Opus, Vorbis and FLAC in MP4 are not safe in Safari.
    private static readonly HashSet<string> Mp4Audio = ["aac", "mp3"];

    public const string DrmHeaderReason = "a leftover DRM header, which makes Firefox wait for a decryption key";

    public static string Normalize(string? value) => (value ?? "").Trim().ToLowerInvariant();

    public static bool VideoPlays(string? codec, PlayRules rules)
    {
        var name = Normalize(codec);
        return PlayableVideo.Contains(name) || (rules.HevcPlays && HevcNames.Contains(name));
    }

    public static bool AudioPlays(string? codec)
    {
        var name = Normalize(codec);
        return name.Length == 0 || PlayableAudio.Contains(name);
    }

    public static bool ContainerPlays(string? format, PlayRules rules)
    {
        var name = Normalize(format).TrimStart('.');
        return PlayableContainers.Contains(name) || (rules.MkvPlays && name == "mkv");
    }

    /// <summary>True when an MP4 can hold this video stream without re-encoding it.</summary>
    public static bool FitsMp4(string? videoCodec) => Mp4Video.Contains(Normalize(videoCodec));

    /// <summary>True when the converted MP4 keeps this audio stream as it is.</summary>
    public static bool KeepAudioInMp4(string? audioCodec) => Mp4Audio.Contains(Normalize(audioCodec));

    /// <summary>
    /// The fix a file needs, judged from what Cove stored when it scanned the file: the extension, and the
    /// codec of the first video and audio stream. <paramref name="tenBitH264"/> is set when a file check found an
    /// H.264 stream with more than 8 bits or 4:2:2/4:4:4 colour, which no browser decodes. <paramref name="drmHeader"/>
    /// is set when it found a leftover DRM header (pssh box), which Firefox takes as an encrypted file and stalls on.
    /// </summary>
    public static Verdict Judge(string? format, string? videoCodec, string? audioCodec, PlayRules rules, bool tenBitH264 = false,
        bool drmHeader = false)
    {
        var reasons = new List<string>();
        var container = Normalize(format).TrimStart('.');
        var video = Normalize(videoCodec);
        var audio = Normalize(audioCodec);

        var videoOk = video.Length > 0 && VideoPlays(video, rules) && !tenBitH264;
        if (video.Length == 0)
            reasons.Add("Cove has no video codec for this file");
        else if (tenBitH264)
            reasons.Add("10-bit or 4:2:2 H.264, which browsers can't decode");
        else if (!videoOk)
            reasons.Add($"{Label(video)} video");

        var audioOk = AudioPlays(audio);
        if (!audioOk)
            reasons.Add(SilentAudio.Contains(audio) ? $"{Label(audio)} sound, which plays silently" : $"{Label(audio)} sound");

        // WebM only holds VP8, VP9, AV1, Opus and Vorbis, so it plays whenever its codecs do.
        var containerOk = ContainerPlays(container, rules);
        if (!containerOk)
            reasons.Add($"{(container.Length == 0 ? "unknown" : container.ToUpperInvariant())} file");
        if (drmHeader)
            reasons.Add(DrmHeaderReason);

        if (video.Length == 0 || !videoOk)
            return new Verdict(video.Length == 0 ? Fix.None : Fix.Video, reasons);
        if (!containerOk && !FitsMp4(video))
            return new Verdict(Fix.Video, reasons); // VP8 outside WebM has to be re-encoded to reach an MP4.
        if (!audioOk)
            return new Verdict(Fix.Audio, reasons);
        // Copying the streams into a new MP4 leaves the DRM header behind.
        if (!containerOk || drmHeader)
            return new Verdict(Fix.Remux, reasons);
        return new Verdict(Fix.None, reasons);
    }

    public static string Label(string codec) => Normalize(codec) switch
    {
        "h264" or "avc" => "H.264",
        "hevc" or "h265" => "HEVC",
        "av1" => "AV1",
        "vp8" => "VP8",
        "vp9" => "VP9",
        "mpeg4" => "MPEG-4 Part 2 (DivX/Xvid)",
        "msmpeg4v1" or "msmpeg4v2" or "msmpeg4v3" or "msmpeg4" => "MS-MPEG-4",
        "mpeg2video" => "MPEG-2",
        "mpeg1video" => "MPEG-1",
        "wmv1" or "wmv2" or "wmv3" => "Windows Media",
        "vc1" => "VC-1",
        "mjpeg" => "Motion JPEG",
        "prores" => "ProRes",
        "flv1" => "Flash (Sorenson)",
        "theora" => "Theora",
        "ac3" => "Dolby Digital (AC-3)",
        "eac3" or "ec-3" => "Dolby Digital Plus (E-AC-3)",
        "dts" or "dts-hd" => "DTS",
        "truehd" or "mlp" => "Dolby TrueHD",
        "wmav1" or "wmav2" or "wmapro" => "Windows Media Audio",
        "pcm_s16le" or "pcm_s24le" or "pcm_u8" or "pcm_s16be" => "PCM",
        "" => "unknown",
        var other => other.ToUpperInvariant(),
    };
}

/// <summary>Where a file falls short on picture quality.</summary>
public sealed record QualityRules(int MinHeight = 360, double MinBitsPerPixel = 0.02, double MinDuration = 1);

/// <summary>
/// Spots files that are very low quality: too few lines, or so few bits for each pixel that the picture is
/// blocks. Bits per pixel are weighed by the codec, because HEVC, VP9 and AV1 need fewer bits than H.264 for
/// the same picture, and DivX-era codecs need more.
/// </summary>
public static class Quality
{
    /// <summary>How many H.264 bits one bit of this codec is worth.</summary>
    public static double Efficiency(string? codec) => Playability.Normalize(codec) switch
    {
        "h264" or "avc" => 1,
        "hevc" or "h265" or "vp9" => 1.6,
        "av1" => 2,
        "mpeg4" or "msmpeg4v3" or "msmpeg4v2" or "msmpeg4v1" or "wmv3" or "vc1" or "theora" or "vp8" => 0.75,
        "mpeg2video" or "mpeg1video" or "wmv1" or "wmv2" or "flv1" => 0.5,
        "mjpeg" or "prores" => 0.1,
        _ => 1,
    };

    /// <summary>Bits per pixel per frame, in H.264 terms. 0 when the file's numbers are missing.</summary>
    public static double BitsPerPixel(long bitRate, int width, int height, double frameRate, string? codec)
    {
        if (bitRate <= 0 || width <= 0 || height <= 0)
            return 0;
        var fps = frameRate is > 0 and < 1000 ? frameRate : 30;
        return bitRate / ((double)width * height * fps) * Efficiency(codec);
    }

    /// <summary>Why a file counts as very low quality; empty when it doesn't.</summary>
    public static List<string> Problems(int width, int height, long bitRate, double frameRate, double duration, string? codec, QualityRules rules)
    {
        var problems = new List<string>();
        // Portrait videos count by their shorter side too.
        var lines = width > 0 && height > 0 ? Math.Min(width, height) : 0;
        if (lines > 0 && lines < rules.MinHeight)
            problems.Add($"{lines}p, below {rules.MinHeight}p");
        var bpp = BitsPerPixel(bitRate, width, height, frameRate, codec);
        if (bpp > 0 && bpp < rules.MinBitsPerPixel)
            problems.Add($"{bitRate / 1000:N0} kbit/s for {width} × {height}, heavily compressed");
        if (duration > 0 && duration < rules.MinDuration)
            problems.Add($"only {duration:0.0} s long");
        return problems;
    }
}
