using System.Globalization;
using System.Text.Json;

namespace VideoCheck;

public sealed record MediaStream(int Index, string Type, string Codec, string? PixelFormat, int Channels, bool Cover);

/// <summary>What ffprobe says about a file.</summary>
public sealed record Probe(double Duration, IReadOnlyList<MediaStream> Streams)
{
    public MediaStream? Video => Streams.FirstOrDefault(s => s.Type == "video" && !s.Cover);
    public IEnumerable<MediaStream> Audio => Streams.Where(s => s.Type == "audio");
    public IEnumerable<MediaStream> Subtitles => Streams.Where(s => s.Type == "subtitle");

    public static Probe Parse(string json)
    {
        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;
        var streams = new List<MediaStream>();
        double longest = 0;
        if (root.TryGetProperty("streams", out var array) && array.ValueKind == JsonValueKind.Array)
            foreach (var s in array.EnumerateArray())
            {
                var cover = s.TryGetProperty("disposition", out var d) && d.TryGetProperty("attached_pic", out var a)
                    && a.ValueKind == JsonValueKind.Number && a.GetInt32() == 1;
                streams.Add(new MediaStream(
                    s.TryGetProperty("index", out var i) && i.ValueKind == JsonValueKind.Number ? i.GetInt32() : streams.Count,
                    Text(s, "codec_type") ?? "", Playability.Normalize(Text(s, "codec_name")), Text(s, "pix_fmt"),
                    (int)Number(s, "channels"), cover));
                if (Text(s, "codec_type") == "video")
                    longest = Math.Max(longest, Number(s, "duration"));
            }
        var duration = root.TryGetProperty("format", out var format) ? Number(format, "duration") : 0;
        return new Probe(duration > 0 ? duration : longest, streams);
    }

    private static string? Text(JsonElement e, string name) => e.TryGetProperty(name, out var v)
        ? v.ValueKind switch { JsonValueKind.String => v.GetString(), JsonValueKind.Number => v.GetRawText(), _ => null }
        : null;

    private static double Number(JsonElement e, string name)
        => double.TryParse(Text(e, name), NumberStyles.Float, CultureInfo.InvariantCulture, out var n) && double.IsFinite(n) ? n : 0;
}

/// <summary>How the converted files are encoded.</summary>
public sealed record EncodeOptions(string Encoder = "libx264", int Quality = 21, string Preset = "medium", int AudioKbps = 192);

/// <summary>One ffmpeg run that turns a file into a browser-friendly MP4.</summary>
public sealed record ConversionPlan(Fix Fix, IReadOnlyList<string> Arguments, IReadOnlyList<string> Notes, int AudioStreams);

public static class Planner
{
    public static readonly string[] Encoders = ["libx264", "h264_nvenc", "h264_qsv", "h264_amf", "h264_videotoolbox"];

    /// <summary>True for an H.264 stream no browser decodes: more than 8 bits, or 4:2:2 or 4:4:4 colour.</summary>
    public static bool IsUnplayableH264(MediaStream video)
        => video.Codec is "h264" or "avc" && !IsBrowserPixelFormat(video.PixelFormat);

    /// <summary>Pixel formats browsers decode: 8-bit 4:2:0 for every codec, and 10-bit 4:2:0 for HEVC, VP9 and AV1.</summary>
    public static bool IsBrowserPixelFormat(string? pixelFormat)
    {
        var format = Playability.Normalize(pixelFormat);
        return format.Length == 0 || format is "yuv420p" or "yuvj420p" or "nv12";
    }

    /// <summary>
    /// The fix this file needs, judged from its probed streams rather than what Cove stored, and the ffmpeg
    /// arguments that make it. Null when the file already plays. Text subtitles come along as MP4 subtitles; picture
    /// subtitles (PGS, VobSub) can't go in an MP4 and are left out, and the notes say so.
    /// </summary>
    public static ConversionPlan? Build(Probe probe, string sourceExtension, string input, string output, PlayRules rules, EncodeOptions encode,
        bool drmHeader = false)
    {
        var video = probe.Video ?? throw new InvalidOperationException("The file has no video stream.");
        var audio = probe.Audio.ToList();
        var verdict = Playability.Judge(sourceExtension, video.Codec, audio.FirstOrDefault()?.Codec, rules, IsUnplayableH264(video), drmHeader);
        // Cove only records the first audio stream; a later one that can't play is converted too.
        var fix = verdict.Fix;
        if (fix is Fix.None or Fix.Remux && audio.Any(a => !Playability.AudioPlays(a.Codec)))
            fix = Fix.Audio;
        if (fix == Fix.None)
            return null;

        var notes = new List<string>();
        if (drmHeader)
            notes.Add("The leftover DRM header was removed.");
        // An MP4 can't hold VP8 or the older codecs as they are, so those are re-encoded whatever else they need.
        if (!Playability.FitsMp4(video.Codec))
            fix = Fix.Video;
        var reencode = fix == Fix.Video;
        var args = new List<string> { "-hide_banner", "-nostdin", "-y", "-v", "error", "-nostats", "-progress", "pipe:1" };
        if (reencode && encode.Encoder == "h264_qsv")
            args.AddRange(["-hwaccel", "qsv", "-hwaccel_output_format", "qsv"]);
        args.AddRange(["-i", input, "-map", "0:" + video.Index.ToString(CultureInfo.InvariantCulture)]);

        if (reencode)
        {
            args.AddRange(["-c:v", encode.Encoder]);
            args.AddRange(QualityArgs(encode));
            // Browsers decode 8-bit 4:2:0 H.264, and yuv420p needs even dimensions.
            var filter = encode.Encoder == "h264_qsv"
                ? "vpp_qsv=format=nv12"
                : "scale=trunc(iw/2)*2:trunc(ih/2)*2,format=yuv420p";
            args.AddRange(["-vf", filter]);
            if (encode.Encoder == "libx264")
                args.AddRange(["-profile:v", "high"]);
        }
        else
        {
            args.AddRange(["-c:v", "copy"]);
            if (video.Codec is "hevc" or "h265")
                args.AddRange(["-tag:v", "hvc1"]); // Safari only plays HEVC tagged hvc1.
        }

        var ordinal = 0;
        foreach (var track in audio)
        {
            var o = ordinal.ToString(CultureInfo.InvariantCulture);
            args.AddRange(["-map", "0:" + track.Index.ToString(CultureInfo.InvariantCulture)]);
            if (Playability.KeepAudioInMp4(track.Codec))
                args.AddRange(["-c:a:" + o, "copy"]);
            else
            {
                // Browsers play stereo and 5.1 AAC; more channels than that are folded down.
                args.AddRange(["-c:a:" + o, "aac", "-b:a:" + o, encode.AudioKbps.ToString(CultureInfo.InvariantCulture) + "k"]);
                if (track.Channels > 6)
                    args.AddRange(["-ac:a:" + o, "6"]);
                notes.Add($"Audio track {ordinal + 1} ({Playability.Label(track.Codec)}) became AAC.");
            }
            ordinal++;
        }

        var subtitle = 0;
        var dropped = 0;
        foreach (var track in probe.Subtitles)
        {
            if (track.Codec is not ("subrip" or "srt" or "ass" or "ssa" or "webvtt" or "mov_text" or "text"))
            {
                dropped++;
                continue;
            }
            args.AddRange(["-map", "0:" + track.Index.ToString(CultureInfo.InvariantCulture),
                "-c:s:" + subtitle.ToString(CultureInfo.InvariantCulture), "mov_text"]);
            subtitle++;
        }
        if (dropped > 0)
            notes.Add($"{dropped} picture subtitle track(s) were left out, because an MP4 can't hold them.");

        // The index at the front lets the browser start playing before the whole file has loaded.
        args.AddRange(["-map_metadata", "0", "-map_chapters", "0", "-movflags", "+faststart", "-f", "mp4", output]);
        return new ConversionPlan(fix, args, notes, audio.Count);
    }

    /// <summary>Constant quality, on each encoder's own scale. Lower is better; 18 is close to the original, 28 is small.</summary>
    public static IEnumerable<string> QualityArgs(EncodeOptions encode)
    {
        var q = Math.Clamp(encode.Quality, 0, 51).ToString(CultureInfo.InvariantCulture);
        return encode.Encoder switch
        {
            "h264_nvenc" => ["-preset", "p5", "-tune", "hq", "-rc", "vbr", "-cq", q, "-b:v", "0"],
            "h264_qsv" => ["-preset", "medium", "-global_quality", q],
            "h264_amf" => ["-quality", "quality", "-rc", "cqp", "-qp_i", q, "-qp_p", q, "-qp_b", q],
            // VideoToolbox's scale runs 1-100 with higher being better.
            "h264_videotoolbox" => ["-q:v", Math.Clamp(100 - (encode.Quality * 2), 1, 100).ToString(CultureInfo.InvariantCulture)],
            _ => ["-preset", Preset(encode.Preset), "-crf", q],
        };
    }

    private static string Preset(string? preset) => preset is "ultrafast" or "superfast" or "veryfast" or "faster" or "fast" or "medium" or "slow" or "slower"
        ? preset : "medium";

    /// <summary>
    /// The converted file's name: next to the original, same name with .mp4, so a sidecar subtitle file still
    /// matches. When that is the original itself or already taken, ".web" goes before the extension, then a counter.
    /// </summary>
    public static string OutputPath(string source, Func<string, bool> taken)
    {
        var directory = Path.GetDirectoryName(source) ?? "";
        var stem = Path.GetFileNameWithoutExtension(source);
        bool Free(string path) => !string.Equals(path, source, StringComparison.OrdinalIgnoreCase) && !taken(path);
        var plain = Path.Combine(directory, stem + ".mp4");
        if (Free(plain))
            return plain;
        var named = Path.Combine(directory, stem + ".web.mp4");
        for (var n = 2; !Free(named); n++)
            named = Path.Combine(directory, $"{stem}.web-{n}.mp4");
        return named;
    }

    /// <summary>Why the converted file can't stand in for the original, or null when it can.</summary>
    public static string? Verify(Probe source, Probe output, ConversionPlan plan)
    {
        var video = output.Video;
        if (video is null)
            return "The converted file has no video stream.";
        if (plan.Fix == Fix.Video && video.Codec != "h264")
            return $"The converted file's video is {video.Codec}, not H.264.";
        if (output.Audio.Count() != plan.AudioStreams)
            return $"The converted file has {output.Audio.Count()} audio track(s) instead of {plan.AudioStreams}.";
        if (output.Audio.Any(a => !Playability.AudioPlays(a.Codec)))
            return "The converted file's audio still doesn't play in the browser.";
        if (source.Duration > 0 && Math.Abs(output.Duration - source.Duration) > Math.Max(1, source.Duration * 0.002))
            return $"The converted file is {output.Duration:0.0} s long, the original {source.Duration:0.0} s.";
        return null;
    }
}
