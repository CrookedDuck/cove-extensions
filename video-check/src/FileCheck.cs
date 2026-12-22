namespace VideoCheck;

public enum Health
{
    Ok,
    /// <summary>A few decode errors: usually still watchable.</summary>
    Warning,
    /// <summary>Can't be read, has no picture, or breaks off before its end.</summary>
    Damaged,
}

/// <summary>What a file check found, recorded against the file's size so a replaced file is checked again.</summary>
public sealed record CheckResult(long Size, Health Health, string? Note, bool TenBitH264, bool Thorough, DateTime CheckedAt)
{
    /// <summary>The file carries a leftover DRM header (pssh box), which makes Firefox wait for a key forever.</summary>
    public bool DrmHeader { get; init; }
}

/// <summary>
/// Reads files the way the player will. The quick check probes the file and decodes a few seconds at the start,
/// the middle and just before the end, which catches files ffmpeg can't open, broken streams and downloads that
/// stop early while the header still claims the full length. The thorough check decodes every frame.
/// </summary>
public static class FileCheck
{
    // A handful of decode errors is common in files that play fine; this many in a few seconds is not.
    public const int DamagedErrorLines = 10;

    public static async Task<CheckResult> RunAsync(Ffmpeg ffmpeg, string path, long size, double knownDuration, bool thorough,
        Action<double>? progress, CancellationToken ct)
    {
        var drmHeader = Mp4Boxes.IsMp4Path(path) && Mp4Boxes.HasPssh(path);
        Probe probe;
        try
        {
            probe = await ffmpeg.ProbeAsync(path, ct);
        }
        catch (InvalidDataException ex)
        {
            return Result(Health.Damaged, "ffprobe can't read it: " + ex.Message);
        }
        var video = probe.Video;
        if (video is null)
            return Result(Health.Damaged, "There is no video stream.");
        var tenBit = Planner.IsUnplayableH264(video);
        var duration = probe.Duration > 0 ? probe.Duration : knownDuration;

        if (thorough)
        {
            var whole = await ffmpeg.DecodeAsync(path, null, null, audioToo: true,
                s => progress?.Invoke(duration > 0 ? Math.Min(1, s / duration) : 0), ct);
            if (whole.ExitCode != 0 && whole.Frames == 0)
                return Result(Health.Damaged, "ffmpeg can't decode it: " + (whole.FirstError ?? $"exit code {whole.ExitCode}"), tenBit);
            if (whole.Frames == 0)
                return Result(Health.Damaged, "Not a single frame decodes.", tenBit);
            if (duration > 10 && whole.Reached < duration - Math.Max(3, duration * 0.02))
                return Result(Health.Damaged, $"The picture stops at {Time(whole.Reached)} of {Time(duration)}.", tenBit);
            if (whole.ErrorLines > 0)
            {
                var perMinute = whole.ErrorLines / Math.Max(1, duration / 60);
                return Result(perMinute >= 5 || whole.ErrorLines >= 100 ? Health.Damaged : Health.Warning,
                    $"{whole.ErrorLines} decode error(s), first: {whole.FirstError}", tenBit);
            }
            return Result(Health.Ok, null, tenBit);
        }

        // Three short spots: the start, the middle, and just before the end.
        var spots = duration > 20 ? new[] { 0, duration * 0.5, duration - 8 } : [0d];
        var errors = 0;
        string? first = null;
        for (var i = 0; i < spots.Length; i++)
        {
            progress?.Invoke((double)i / spots.Length);
            var part = await ffmpeg.DecodeAsync(path, spots[i], 3, audioToo: true, null, ct);
            if (part.Frames == 0)
            {
                var where = i == 0 ? "at the start" : i == spots.Length - 1 ? $"near the end ({Time(spots[i])} of {Time(duration)})" : $"at {Time(spots[i])}";
                var why = part.FirstError is { } e ? $" ({e})" : i == spots.Length - 1 ? ". The file probably stops early" : "";
                return Result(Health.Damaged, $"No picture decodes {where}{why}.", tenBit);
            }
            errors += part.ErrorLines;
            first ??= part.FirstError;
        }
        return errors switch
        {
            0 => Result(Health.Ok, null, tenBit),
            >= DamagedErrorLines => Result(Health.Damaged, $"{errors} decode errors in a few seconds, first: {first}", tenBit),
            _ => Result(Health.Warning, $"{errors} decode error(s), first: {first}", tenBit),
        };

        CheckResult Result(Health health, string? note, bool tenBitH264 = false)
            => new(size, health, note, tenBitH264, thorough, DateTime.UtcNow) { DrmHeader = drmHeader };
    }

    public static string Time(double seconds)
    {
        var t = TimeSpan.FromSeconds(Math.Max(0, seconds));
        return t.TotalHours >= 1 ? t.ToString(@"h\:mm\:ss") : t.ToString(@"m\:ss");
    }
}
