namespace VideoCheck;

/// <summary>A video's primary file as Cove stored it when it scanned the file.</summary>
public sealed record FileRow(
    int VideoId, string? Title, int FileId, string Path, string? Format, string? VideoCodec, string? AudioCodec,
    int Width, int Height, double Duration, double FrameRate, long BitRate, long Size, bool InZip, string? OtherFile, string? Unreadable);

public sealed record VideoView(
    int Id, string? Title, string Path, string Format, string VideoCodec, string AudioCodec, int Width, int Height,
    double Duration, long Size, long BitRate, Fix Fix, IReadOnlyList<string> Reasons, string? Problem);

/// <summary>Sorts the library into what plays, what needs converting, what is damaged and what is very low quality.</summary>
public static class Library
{
    /// <param name="drmHeader">Set when the caller read the file's header itself and found a DRM header there.</param>
    public static Verdict Judge(FileRow row, IReadOnlyDictionary<int, CheckResult> checks, Options options, bool drmHeader = false)
    {
        var fresh = checks.TryGetValue(row.FileId, out var check) && check.Size == row.Size;
        return Playability.Judge(row.Format, row.VideoCodec, row.AudioCodec, options.Rules,
            fresh && check!.TenBitH264, drmHeader || (fresh && check!.DrmHeader));
    }

    /// <summary>True when the file has a check result for its current size (a thorough one, if asked).</summary>
    public static bool Fresh(IReadOnlyDictionary<int, CheckResult> checks, FileRow row, bool thorough)
        => checks.TryGetValue(row.FileId, out var check) && check.Size == row.Size && (check.Thorough || !thorough);

    /// <summary>Why the file is damaged: Cove's own verdict from generating its covers, a file check, or missing numbers.</summary>
    public static string? Damage(FileRow row, IReadOnlyDictionary<int, CheckResult> checks)
    {
        if (row.Unreadable is { } cove)
            return cove;
        if (checks.TryGetValue(row.FileId, out var check) && check.Size == row.Size && check.Health == Health.Damaged)
            return check.Note ?? "The file check found it damaged.";
        if (string.IsNullOrWhiteSpace(row.VideoCodec) || row.Width <= 0 || row.Height <= 0)
            return "Cove found no picture in it when it scanned the file.";
        if (row.Duration <= 0)
            return "Cove found no length for it when it scanned the file.";
        return null;
    }

    public static object Summarize(IReadOnlyList<FileRow> rows, IReadOnlyDictionary<int, CheckResult> checks, Options options)
    {
        var convert = new List<VideoView>();
        var damaged = new List<VideoView>();
        var low = new List<VideoView>();
        var warnings = new List<VideoView>();
        var counts = new Dictionary<Fix, int>();
        var checkedFiles = 0;
        foreach (var row in rows)
        {
            var verdict = Judge(row, checks, options);
            var damage = Damage(row, checks);
            var fresh = checks.TryGetValue(row.FileId, out var check) && check.Size == row.Size;
            if (fresh)
                checkedFiles++;
            if (damage is not null)
            {
                damaged.Add(View(row, verdict, damage));
                continue;
            }
            if (fresh && check!.Health == Health.Warning)
                warnings.Add(View(row, verdict, check.Note));
            var quality = Quality.Problems(row.Width, row.Height, row.BitRate, row.FrameRate, row.Duration, row.VideoCodec, options.QualityRules);
            if (quality.Count > 0)
                low.Add(View(row, verdict, string.Join("; ", quality)));
            counts[verdict.Fix] = counts.GetValueOrDefault(verdict.Fix) + 1;
            if (verdict.Fix != Fix.None && !row.InZip)
                convert.Add(View(row, verdict, row.OtherFile is { } other ? $"Also has {other}; converting tries that file first." : null));
        }

        return new
        {
            videos = rows.Count,
            playable = counts.GetValueOrDefault(Fix.None),
            remux = counts.GetValueOrDefault(Fix.Remux),
            audio = counts.GetValueOrDefault(Fix.Audio),
            video = counts.GetValueOrDefault(Fix.Video),
            @checked = checkedFiles,
            convert = convert.OrderBy(v => v.Fix).ThenBy(v => v.Path, StringComparer.OrdinalIgnoreCase),
            damaged = damaged.OrderBy(v => v.Path, StringComparer.OrdinalIgnoreCase),
            warnings = warnings.OrderBy(v => v.Path, StringComparer.OrdinalIgnoreCase),
            lowQuality = low.OrderBy(v => Math.Min(v.Width, v.Height)).ThenBy(v => v.Path, StringComparer.OrdinalIgnoreCase),
        };
    }

    private static VideoView View(FileRow row, Verdict verdict, string? problem) => new(
        row.VideoId, row.Title, row.Path, Playability.Normalize(row.Format), Playability.Label(row.VideoCodec ?? ""),
        string.IsNullOrWhiteSpace(row.AudioCodec) ? "none" : Playability.Label(row.AudioCodec), row.Width, row.Height, row.Duration,
        row.Size, row.BitRate, verdict.Fix, verdict.Reasons, problem);

    /// <summary>The toast after "Check and convert" on a video's page or a selection.</summary>
    public static string ActionMessage(int count, IReadOnlyList<FileRow> rows, IReadOnlyList<FileRow> needs,
        IReadOnlyDictionary<int, CheckResult> checks, Options options, bool deleteOriginal)
    {
        var replace = deleteOriginal ? " The original is deleted once the MP4 has replaced it." : " The original stays on the video as an extra file.";
        const string follow = " Follow it under Jobs.";
        if (count == 1)
        {
            if (rows.Count == 0)
                return "Video Check: this video has no file to check.";
            var row = rows[0];
            if (row.InZip)
                return "Video Check: the file is inside a zip, so it can't be converted.";
            if (Damage(row, checks) is { } damage)
                return $"Video Check is checking this video. It was already found damaged ({damage}), so it is converted only if it reads cleanly now.{follow}";
            if (needs.Count == 0)
                return $"Video Check is checking this video. It already plays in the browser, so it is converted only if the check finds a problem.{follow}";
            var verdict = Judge(row, checks, options);
            var what = verdict.Fix switch { Fix.Remux => "copying it into an MP4", Fix.Audio => "converting its sound", _ => "re-encoding it to H.264" };
            return $"Video Check is checking this video, then {what} ({string.Join(", ", verdict.Reasons)}).{replace}{follow}";
        }
        if (needs.Count == 0)
            return $"Video Check is checking {count} videos. They already play in the browser, so only those the check finds a problem in are converted.{follow}";
        var fixes = needs.Select(r => Judge(r, checks, options).Fix).ToList();
        var parts = new List<string>();
        void Part(Fix fix, string text) { var n = fixes.Count(f => f == fix); if (n > 0) parts.Add($"{n} {text}"); }
        Part(Fix.Remux, "copied into MP4");
        Part(Fix.Audio, "with their sound converted");
        Part(Fix.Video, "re-encoded");
        return $"Video Check is checking {count} videos, then converting {(needs.Count == 1 ? "the one that needs" : $"the {needs.Count} that need")} it ({string.Join(", ", parts)}).{replace}{follow}";
    }
}
