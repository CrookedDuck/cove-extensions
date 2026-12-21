using System.Diagnostics;
using System.Globalization;
using Cove.Core.Entities;
using Microsoft.EntityFrameworkCore;

namespace TagThumbnails;

/// <summary>
/// Takes the frame where a segment starts at the video's full resolution. Cove's own segment picture is the frame Generate
/// made, and without one a small sprite tile, so a tag picture taken from it can be blurry; this reads the video file instead.
/// </summary>
public static class Frames
{
    public sealed record Source(string Path, double At, int Max = 0);

    /// <summary>The sharpest file of the segment's video (the source video for a clip, whose timeline segments use) and the
    /// moment to take. Null when the video is VR (Cove's own picture shows one eye), its files are inside a zip, or it is gone.</summary>
    public static async Task<Source?> FindAsync(DbContext db, int segmentId, CancellationToken ct)
    {
        var segment = await db.Set<Segment>().AsNoTracking()
            .Where(s => s.Id == segmentId && s.HostType == SegmentHostType.Video)
            .Select(s => new { s.HostId, s.StartSec })
            .FirstOrDefaultAsync(ct);
        if (segment is null)
            return null;
        var video = await db.Set<Video>().AsNoTracking().Where(v => v.Id == segment.HostId)
            .Select(v => new { v.Id, v.ParentVideoId, v.IsVr }).FirstOrDefaultAsync(ct);
        if (video is null || video.IsVr)
            return null;
        var sourceId = video.ParentVideoId ?? video.Id;
        var files = await db.Set<VideoFile>().AsNoTracking()
            .Where(f => f.VideoId == sourceId && f.ZipFileId == null)
            .Select(f => new { f.Path, f.Width, f.Height })
            .ToListAsync(ct);
        var best = files.Where(f => File.Exists(f.Path))
            .OrderByDescending(f => Resolution.ShortSide(f.Width, f.Height))
            .FirstOrDefault();
        return best is null ? null : new Source(best.Path, Math.Max(0, segment.StartSec));
    }

    public static IReadOnlyList<string> Arguments(Source source) =>
    [
        "-hide_banner", "-nostdin", "-v", "error",
        "-ss", source.At.ToString("0.######", CultureInfo.InvariantCulture), "-i", source.Path,
        .. source.Max > 0 ? ["-vf", $"scale='min(iw,{source.Max})':'min(ih,{source.Max})':force_original_aspect_ratio=decrease"] : Array.Empty<string>(),
        "-frames:v", "1", "-q:v", "2", "-pix_fmt", "yuvj420p", "-f", "image2", "-c:v", "mjpeg", "pipe:1",
    ];

    /// <summary>The JPEG, or null when ffmpeg can't make one.</summary>
    public static async Task<byte[]?> GrabAsync(string ffmpeg, Source source, CancellationToken ct)
    {
        var start = new ProcessStartInfo(ffmpeg)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        foreach (var arg in Arguments(source))
            start.ArgumentList.Add(arg);

        using var process = new Process { StartInfo = start };
        try
        {
            if (!process.Start())
                return null;
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            return null;
        }

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(60));
        using var output = new MemoryStream();
        var errors = process.StandardError.ReadToEndAsync(timeout.Token);
        try
        {
            await process.StandardOutput.BaseStream.CopyToAsync(output, timeout.Token);
            await process.WaitForExitAsync(timeout.Token);
            await errors;
        }
        catch (OperationCanceledException)
        {
            try { process.Kill(entireProcessTree: true); } catch (InvalidOperationException) { }
            if (ct.IsCancellationRequested)
                throw;
            return null;
        }
        return process.ExitCode == 0 && output.Length > 0 ? output.ToArray() : null;
    }

    /// <summary>The configured ffmpeg, else the one on PATH.</summary>
    public static string Locate(string? configured)
    {
        if (File.Exists(configured))
            return configured!;
        var name = OperatingSystem.IsWindows() ? "ffmpeg.exe" : "ffmpeg";
        foreach (var directory in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            try
            {
                var candidate = Path.Combine(directory, name);
                if (File.Exists(candidate))
                    return candidate;
            }
            catch (ArgumentException) { }
        }
        return name;
    }
}
