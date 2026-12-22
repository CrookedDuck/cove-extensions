using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.Json.Serialization;
using Cove.Core.Auth;
using Cove.Core.Common;
using Cove.Core.Entities;
using Cove.Core.Interfaces;
using Cove.Plugins;
using Cove.Sdk;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using HostProgress = Cove.Core.Interfaces.IJobProgress;

namespace VideoCheck;

/// <summary>Saved settings. The convert job and the after-scan conversion read them on the server.</summary>
public sealed record Options
{
    public bool HevcPlays { get; init; }
    public bool MkvPlays { get; init; }
    public string Encoder { get; init; } = "libx264";
    public int Quality { get; init; } = 21;
    public string Preset { get; init; } = "medium";
    public bool DeleteOriginal { get; init; } = true;
    public bool AutoConvert { get; init; }
    public int MinHeight { get; init; } = 360;
    public double MinBitsPerPixel { get; init; } = 0.02;

    [JsonIgnore]
    public PlayRules Rules => new(HevcPlays, MkvPlays);
    [JsonIgnore]
    public EncodeOptions Encode => new(Planner.Encoders.Contains(Encoder) ? Encoder : "libx264", Math.Clamp(Quality, 10, 40), Preset);
    [JsonIgnore]
    public QualityRules QualityRules => new(Math.Clamp(MinHeight, 0, 4320), Math.Clamp(MinBitsPerPixel, 0, 1));
}

public sealed record ScanRequest(string? Under);
public sealed record ConvertRequest(List<int>? VideoIds, bool? DeleteOriginal);
public sealed record CheckRequest(List<int>? VideoIds, bool? Thorough, bool? OnlyUnchecked);

/// <summary>
/// Video Check: finds videos the browser can't play on Direct (Windows Media, AVI, DivX, MPEG-2, AC-3 and DTS
/// sound, and optionally HEVC and MKV) and converts them to MP4 files that play, like Stash's transcode task.
/// A remux or an audio-only conversion keeps the picture as it is; only a picture the browser can't decode is
/// re-encoded to H.264. The converted file is added to the same video and made primary once Cove has checked it
/// shows the same footage, so covers, previews, markers and segments stay as they are; then the original is deleted.
/// It also finds damaged and very low quality files so they can be removed from Cove and the disk.
/// </summary>
public sealed class VideoCheckExtension : FullExtensionBase
{
    private const string SettingsTab = "video-check";
    private const string OptionsKey = "options";
    private const string ChecksKey = "checks";
    private const string PartialSuffix = ".video-check-partial";
    private static readonly TimeSpan AutoDelay = TimeSpan.FromSeconds(20);

    internal static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.Never,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
    };

    private IServiceScopeFactory? _scopes;
    private IJobService? _jobs;
    private CoveConfiguration? _config;
    private ILogger _log = NullLogger.Instance;
    private readonly SemaphoreSlim _checksLock = new(1, 1);

    // Videos a scan just added, converted together once the scan goes quiet.
    private readonly ConcurrentQueue<int> _created = new();
    private int _flushScheduled;

    private string RouteBase => "/api/extensions/" + Id;

    public override Task InitializeAsync(IServiceProvider services, CancellationToken ct = default)
    {
        _scopes = services.GetRequiredService<IServiceScopeFactory>();
        _jobs = services.GetService<IJobService>();
        _config = services.GetService<CoveConfiguration>();
        _log = services.GetService<ILoggerFactory>()?.CreateLogger("VideoCheck") ?? NullLogger.Instance;
        return base.InitializeAsync(services, ct);
    }

    public override UIManifest GetUIManifest() => ManifestBuilder()
        .AddSettingsTab(SettingsTab, "Video Check", SettingsTabLayout.Page, order: 285, icon: "film", parentTabKey: "operations-maintenance",
            description: "Find videos the browser can't play and convert them to MP4. Find damaged and very low quality files.",
            searchKeywords: ["transcode", "convert", "playable", "codec", "mp4", "browser", "direct", "damaged", "corrupt", "broken", "quality", "remux"])
        .AddSettingsSection(SettingsTab, "Video Check", "VideoCheckPage", id: "video-check-page")
        // On a video's page and for videos selected in a list: check the file, then convert it if it needs it.
        .AddAction("check-and-convert", "Check and convert", "toolbar", Videos,
            icon: "film", handlerName: "checkAndConvert", order: 60)
        .AddAction("check-and-convert-selected", "Check and convert", "bulk", Videos,
            icon: "film", handlerName: "checkAndConvert", order: 60)
        .Build();

    private static readonly string[] Videos = ["video"];

    protected override void DefineJobs()
    {
        Job("convert-library", "Convert videos the browser can't play",
            (_, progress, ct) => QueueLibraryAsync(convert: true, progress, ct),
            description: "Converts every video that doesn't play on Direct to a browser-friendly MP4, with Video Check's settings.",
            supportsParameters: false, showInTaskList: true);
        Job("check-library", "Check video files for damage",
            (_, progress, ct) => QueueLibraryAsync(convert: false, progress, ct),
            description: "Decodes a few seconds at the start, middle and end of every video file not checked yet.",
            supportsParameters: false, showInTaskList: true);
    }

    protected override void DefineEventHandlers() => OnCreated("video", (evt, ct) =>
    {
        _created.Enqueue(evt.EntityId);
        if (Interlocked.Exchange(ref _flushScheduled, 1) == 0)
            _ = Task.Run(FlushCreatedAsync);
        return Task.CompletedTask;
    });

    public override void MapEndpoints(IEndpointRouteBuilder endpoints)
    {
        endpoints.MapGet(RouteBase + "/options", async (CancellationToken ct) => Results.Json(await LoadOptionsAsync(ct), Json))
            .RequireCovePermission(Permissions.VideosRead)
            .WithName("VideoCheckOptions");

        endpoints.MapPut(RouteBase + "/options", async (Options body, CancellationToken ct) =>
            {
                await Store.SetAsync(OptionsKey, JsonSerializer.Serialize(body, Json), ct);
                return Results.Json(body, Json);
            })
            .RequireCovePermission(Permissions.VideosWrite)
            .WithName("VideoCheckSaveOptions");

        endpoints.MapPost(RouteBase + "/scan", async (ScanRequest body, DbContext db, CancellationToken ct) =>
            {
                var options = await LoadOptionsAsync(ct);
                var checks = await LoadChecksAsync(ct);
                var rows = await LoadRowsAsync(db, body.Under, null, ct);
                return Results.Json(Library.Summarize(rows, checks, options), Json);
            })
            .RequireCovePermission(Permissions.VideosRead)
            .WithName("VideoCheckScan");

        endpoints.MapPost(RouteBase + "/convert", async (ConvertRequest body, HttpContext http, CancellationToken ct) =>
            {
                var ids = (body.VideoIds ?? []).Where(id => id > 0).Distinct().ToList();
                if (ids.Count == 0)
                    return Results.BadRequest(new { error = "Pick at least one video." });
                var principal = http.RequestServices.GetService<ICurrentPrincipalAccessor>()?.Current;
                var options = await LoadOptionsAsync(ct);
                var delete = body.DeleteOriginal ?? options.DeleteOriginal;
                if (delete && principal?.Has(Permissions.VideosDeleteFile) != true)
                    return Results.Json(new { error = "Deleting the originals needs permission to delete video files." }, statusCode: 403);
                return Results.Json(new { jobId = StartConvert(principal, ids, options, delete), count = ids.Count }, Json);
            })
            .RequireCovePermission(Permissions.VideosWrite)
            .RequireCovePermission(Permissions.JobsRun)
            .WithName("VideoCheckConvert");

        endpoints.MapPost(RouteBase + "/check-and-convert", async (ConvertRequest body, HttpContext http, DbContext db, CancellationToken ct) =>
            {
                var ids = (body.VideoIds ?? []).Where(id => id > 0).Distinct().ToList();
                if (ids.Count == 0)
                    return Results.BadRequest(new { error = "Pick at least one video." });
                var principal = http.RequestServices.GetService<ICurrentPrincipalAccessor>()?.Current;
                var options = await LoadOptionsAsync(ct);
                var delete = body.DeleteOriginal ?? options.DeleteOriginal;
                if (delete && principal?.Has(Permissions.VideosDeleteFile) != true)
                    return Results.Json(new { error = "Deleting the originals needs permission to delete video files. Turn off \"Delete the original after converting\" in Video Check's settings, or ask an admin." }, statusCode: 403);
                // What Cove's scan recorded, so the message can say what will happen before the file check confirms it.
                var rows = await LoadRowsAsync(db, null, ids, ct);
                var checks = await LoadChecksAsync(ct);
                var needs = rows.Where(r => !r.InZip && Library.Damage(r, checks) is null && Library.Judge(r, checks, options).Fix != Fix.None).ToList();
                var jobId = StartCheckAndConvert(principal, ids, options, delete);
                return Results.Json(new { jobId, count = ids.Count, convert = needs.Count, message = Library.ActionMessage(ids.Count, rows, needs, checks, options, delete) }, Json);
            })
            .RequireCovePermission(Permissions.VideosWrite)
            .RequireCovePermission(Permissions.JobsRun)
            .WithName("VideoCheckCheckAndConvert");

        endpoints.MapPost(RouteBase + "/check-files", async (CheckRequest body, HttpContext http, DbContext db, CancellationToken ct) =>
            {
                var principal = http.RequestServices.GetService<ICurrentPrincipalAccessor>()?.Current;
                var ids = (body.VideoIds ?? []).Where(id => id > 0).Distinct().ToList();
                var rows = await LoadRowsAsync(db, null, ids.Count > 0 ? ids : null, ct);
                if (body.OnlyUnchecked == true)
                {
                    var checks = await LoadChecksAsync(ct);
                    rows = rows.Where(r => !Library.Fresh(checks, r, body.Thorough == true)).ToList();
                }
                if (rows.Count == 0)
                    return Results.Json(new { jobId = (string?)null, count = 0 }, Json);
                return Results.Json(new { jobId = StartCheck(principal, rows.Select(r => r.VideoId).ToList(), body.Thorough == true), count = rows.Count }, Json);
            })
            .RequireCovePermission(Permissions.VideosRead)
            .RequireCovePermission(Permissions.JobsRun)
            .WithName("VideoCheckCheckFiles");

        endpoints.MapDelete(RouteBase + "/checks", async (CancellationToken ct) =>
            {
                await ForgetChecksAsync(ct);
                return Results.Json(new { cleared = true }, Json);
            })
            .RequireCovePermission(Permissions.VideosWrite)
            .WithName("VideoCheckForgetChecks");
    }

    // ── Library ─────────────────────────────────────────────────────────

    private static async Task<List<FileRow>> LoadRowsAsync(DbContext db, string? under, List<int>? ids, CancellationToken ct)
    {
        // Clips share their parent's file, so only whole videos are listed.
        var videos = db.Set<Video>().AsNoTracking().Where(v => v.ParentVideoId == null && v.PrimaryFile != null);
        if (ids is not null)
            videos = videos.Where(v => ids.Contains(v.Id));
        var folder = (under ?? "").Replace('\\', '/').Trim().TrimEnd('/');
        if (folder.Length > 0)
            videos = videos.Where(v => v.PrimaryFile!.Path.StartsWith(folder + "/"));
        return await videos.Select(v => new FileRow(
                v.Id, v.Title, v.PrimaryFile!.Id, v.PrimaryFile.Path, v.PrimaryFile.Format, v.PrimaryFile.VideoCodec, v.PrimaryFile.AudioCodec,
                v.PrimaryFile.Width, v.PrimaryFile.Height, v.PrimaryFile.Duration, v.PrimaryFile.FrameRate, v.PrimaryFile.BitRate,
                v.PrimaryFile.Size, v.PrimaryFile.ZipFileId != null,
                v.Files.Where(f => f.Id != v.PrimaryFileId).Select(f => f.Basename).FirstOrDefault(),
                v.PrimaryFile.SourceUnreadableAt != null && v.PrimaryFile.SourceUnreadableSize == v.PrimaryFile.Size ? v.PrimaryFile.SourceUnreadableReason ?? "Cove couldn't read it" : null))
            .ToListAsync(ct);
    }

    private async Task QueueLibraryAsync(bool convert, Cove.Plugins.IJobProgress progress, CancellationToken ct)
    {
        var options = await LoadOptionsAsync(ct);
        List<int> ids = [];
        await InSystemScopeAsync(async services =>
        {
            var rows = await LoadRowsAsync(services.GetRequiredService<DbContext>(), null, null, ct);
            var checks = await LoadChecksAsync(ct);
            ids = convert
                ? rows.Where(r => !r.InZip && Library.Judge(r, checks, options).Fix != Fix.None).Select(r => r.VideoId).ToList()
                : rows.Where(r => !r.InZip && !Library.Fresh(checks, r, thorough: false)).Select(r => r.VideoId).ToList();
        });
        if (ids.Count == 0)
        {
            progress.Report(100, convert ? "Every video already plays in the browser." : "Every video file has been checked.");
            return;
        }
        var system = CovePrincipal.System();
        _ = convert ? StartConvert(system, ids, options, options.DeleteOriginal) : StartCheck(system, ids, thorough: false);
        progress.Report(100, $"Queued {(convert ? "the conversion" : "a check")} of {ids.Count} video{(ids.Count == 1 ? "" : "s")}.");
    }

    private static bool HasDrmHeader(FileRow row)
    {
        var path = FilesystemPaths.ToNativePath(row.Path);
        return Mp4Boxes.IsMp4Path(path) && Mp4Boxes.HasPssh(path);
    }

    private async Task FlushCreatedAsync()
    {
        try
        {
            var seen = -1;
            while (seen != _created.Count)
            {
                seen = _created.Count;
                await Task.Delay(AutoDelay);
            }
            var batch = new List<int>();
            while (_created.TryDequeue(out var id))
                batch.Add(id);
            var options = await LoadOptionsAsync(CancellationToken.None);
            if (!options.AutoConvert || batch.Count == 0)
                return;
            List<int> ids = [];
            await InSystemScopeAsync(async services =>
            {
                var rows = await LoadRowsAsync(services.GetRequiredService<DbContext>(), null, batch.Distinct().ToList(), CancellationToken.None);
                var checks = await LoadChecksAsync(CancellationToken.None);
                // New files have no file check yet, so their MP4 headers are read here for a leftover DRM header.
                ids = rows.Where(r => !r.InZip && Library.Judge(r, checks, options, HasDrmHeader(r)).Fix != Fix.None)
                    .Select(r => r.VideoId).ToList();
            });
            if (ids.Count > 0)
            {
                // The job queue runs one exclusive job at a time, so this starts after the scan has finished.
                StartConvert(CovePrincipal.System(), ids, options, options.DeleteOriginal);
                _log.LogInformation("Video Check queued the conversion of {Count} new videos", ids.Count);
            }
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "Video Check could not convert newly scanned videos");
        }
        finally
        {
            Volatile.Write(ref _flushScheduled, 0);
            if (!_created.IsEmpty && Interlocked.Exchange(ref _flushScheduled, 1) == 0)
                _ = Task.Run(FlushCreatedAsync);
        }
    }

    // ── Jobs ────────────────────────────────────────────────────────────

    private IJobService JobQueue => _jobs ?? throw new InvalidOperationException("Cove's job service is not available to Video Check.");

    private Ffmpeg Tools => Ffmpeg.Locate(_config?.FfmpegPath, _config?.FfprobePath);

    private string StartConvert(CovePrincipal? principal, List<int> ids, Options options, bool deleteOriginal)
    {
        var description = $"Converting {ids.Count} video{(ids.Count == 1 ? "" : "s")} to play in the browser{(deleteOriginal ? " (replacing originals)" : "")}";
        return JobQueue.EnqueueFor(principal is null ? null : JobOwner.FromPrincipal(principal), "video-check-convert", description,
            (progress, ct) => RunUnitsAsync(ids, progress, (id, unit, token) => ConvertAsync(id, options, deleteOriginal, unit, token), ct));
    }

    private string StartCheck(CovePrincipal? principal, List<int> ids, bool thorough)
    {
        var description = $"Checking {ids.Count} video file{(ids.Count == 1 ? "" : "s")} for damage{(thorough ? " (every frame)" : "")}";
        return JobQueue.EnqueueFor(principal is null ? null : JobOwner.FromPrincipal(principal), "video-check-files", description,
            async (progress, ct) =>
            {
                try
                {
                    await RunUnitsAsync(ids, progress, (id, unit, token) => CheckAsync(id, thorough, unit, token), ct,
                        parallel: thorough ? 1 : Math.Clamp(Environment.ProcessorCount / 2, 1, 4));
                }
                finally
                {
                    await FlushChecksAsync();
                }
            }, exclusive: true);
    }

    private string StartCheckAndConvert(CovePrincipal? principal, List<int> ids, Options options, bool deleteOriginal)
    {
        var description = $"Checking and converting {ids.Count} video{(ids.Count == 1 ? "" : "s")} to play in the browser{(deleteOriginal ? " (replacing originals)" : "")}";
        return JobQueue.EnqueueFor(principal is null ? null : JobOwner.FromPrincipal(principal), "video-check-convert", description,
            async (progress, ct) =>
            {
                try
                {
                    await RunUnitsAsync(ids, progress, (id, unit, token) => CheckThenConvertAsync(id, options, deleteOriginal, unit, token), ct);
                }
                finally
                {
                    await FlushChecksAsync();
                }
            });
    }

    /// <summary>
    /// The quick file check, then the conversion. A damaged file is left alone, because converting it would only
    /// copy the damage; the settings page lists it for removal.
    /// </summary>
    private async Task CheckThenConvertAsync(int videoId, Options options, bool deleteOriginal, IJobUnit unit, CancellationToken ct)
    {
        unit.Report(0, "Checking the file...");
        var (row, result, skip) = await CheckFileAsync(videoId, thorough: false, p => unit.Report(p * 0.1, "Checking the file..."), ct);
        if (skip is not null)
        {
            unit.Complete(JobUnitOutcome.Skipped, skip);
            return;
        }
        if (result!.Health == Health.Damaged)
        {
            unit.Complete(JobUnitOutcome.Failed, $"Damaged: {result.Note} It was not converted. Video Check's settings page lists it under Damaged, where you can delete it.");
            return;
        }
        await ConvertAsync(videoId, options, deleteOriginal, new OffsetUnit(unit, 0.1), ct);
    }

    /// <summary>Maps a conversion's progress into the part of the bar left after the file check.</summary>
    private sealed class OffsetUnit(IJobUnit inner, double start) : IJobUnit
    {
        public JobUnitOutcome? Outcome => inner.Outcome;
        public void Report(double progress, string? message = null) => inner.Report(start + ((1 - start) * progress), message);
        public void Complete(JobUnitOutcome outcome, string? message = null) => inner.Complete(outcome, message);
        public void Dispose() { }
    }

    private async Task RunUnitsAsync(List<int> ids, HostProgress progress, Func<int, IJobUnit, CancellationToken, Task> work, CancellationToken ct, int parallel = 1)
    {
        var labels = new Dictionary<int, string>();
        await InSystemScopeAsync(async services =>
        {
            var db = services.GetRequiredService<DbContext>();
            foreach (var chunk in ids.Chunk(2000))
                foreach (var v in await db.Set<Video>().AsNoTracking().Where(v => chunk.Contains(v.Id))
                             .Select(v => new { v.Id, v.Title, Name = v.PrimaryFile != null ? v.PrimaryFile.Basename : null }).ToListAsync(ct))
                    labels[v.Id] = !string.IsNullOrWhiteSpace(v.Title) ? v.Title! : v.Name ?? $"Video {v.Id}";
        });
        var done = 0;
        var result = await JobQueue.RunBatchAsync(ids, parallel, async (id, unit, token) =>
            {
                try
                {
                    await work(id, unit, token);
                }
                finally
                {
                    var n = Interlocked.Increment(ref done);
                    progress.Report((double)n / ids.Count, $"{n} of {ids.Count}");
                }
            }, progress,
            (id, _) => id.ToString(System.Globalization.CultureInfo.InvariantCulture),
            id => labels.GetValueOrDefault(id, $"Video {id}"), ct);
        progress.SetSummary($"{result.SucceededUnits} done, {result.SkippedUnits} skipped, {result.FailedUnits} failed.");
    }

    private async Task CheckAsync(int videoId, bool thorough, IJobUnit unit, CancellationToken ct)
    {
        var (_, result, skip) = await CheckFileAsync(videoId, thorough, p => unit.Report(p, null), ct);
        if (skip is not null)
        {
            unit.Complete(JobUnitOutcome.Skipped, skip);
            return;
        }
        unit.Complete(result!.Health == Health.Damaged ? JobUnitOutcome.Failed : JobUnitOutcome.Succeeded,
            result.Health switch { Health.Ok => "Plays cleanly.", Health.Warning => result.Note, _ => "Damaged: " + result.Note });
    }

    /// <summary>Checks a video's primary file and records the result. Returns why it was skipped instead, when it was.</summary>
    private async Task<(FileRow? Row, CheckResult? Result, string? Skip)> CheckFileAsync(int videoId, bool thorough, Action<double> progress, CancellationToken ct)
    {
        FileRow? row = null;
        await InSystemScopeAsync(async services =>
            row = (await LoadRowsAsync(services.GetRequiredService<DbContext>(), null, [videoId], ct)).FirstOrDefault());
        if (row is null)
            return (null, null, "The video or its file is gone.");
        if (row.InZip)
            return (row, null, "The file is inside a zip.");
        var path = FilesystemPaths.ToNativePath(row.Path);
        CheckResult result;
        if (!File.Exists(path))
            result = new CheckResult(row.Size, Health.Damaged, "The file is missing from the disk.", false, thorough, DateTime.UtcNow);
        else
            result = await FileCheck.RunAsync(Tools, path, row.Size, row.Duration, thorough, progress, ct);
        await SaveCheckAsync(row.FileId, result, CancellationToken.None);
        return (row, result, null);
    }

    private async Task ConvertAsync(int videoId, Options options, bool deleteOriginal, IJobUnit unit, CancellationToken ct)
    {
        await InSystemScopeAsync(async services =>
        {
            var db = services.GetRequiredService<DbContext>();
            var video = await db.Set<Video>().AsNoTracking().Where(v => v.Id == videoId)
                .Select(v => new { v.Title, v.PrimaryFileId, File = v.PrimaryFile }).SingleOrDefaultAsync(ct);
            if (video?.File is not { } original)
            {
                unit.Complete(JobUnitOutcome.Skipped, "The video or its file is gone.");
                return;
            }
            if (original.ZipFileId != null)
            {
                unit.Complete(JobUnitOutcome.Skipped, "The file is inside a zip, so it can't be converted in place.");
                return;
            }
            var source = FilesystemPaths.ToNativePath(original.Path);
            if (!File.Exists(source))
            {
                unit.Complete(JobUnitOutcome.Failed, "The file is missing from the disk.");
                return;
            }

            // A conversion whose file Cove would not make primary stays on the video. Converting again would
            // only add another copy, so try that file first.
            var rules = options.Rules;
            var extras = await db.Set<VideoFile>().AsNoTracking()
                .Where(f => f.VideoId == videoId && f.Id != original.Id && f.ZipFileId == null)
                .Select(f => new { f.Id, f.Basename, f.Format, f.VideoCodec, f.AudioCodec }).ToListAsync(ct);
            var playable = extras.FirstOrDefault(f => Playability.Judge(f.Format, f.VideoCodec, f.AudioCodec, rules).Fix == Fix.None);
            if (playable is not null)
            {
                var maintenance = services.GetRequiredService<IVideoFileMaintenanceService>();
                var swapped = await maintenance.MakePrimaryWhenSameContentAsync(videoId, playable.Id, ct);
                if (!swapped.Applied)
                {
                    unit.Complete(JobUnitOutcome.Failed, $"{playable.Basename} is already on this video and plays in the browser, but Cove did not make it primary: {swapped.Reason} "
                        + "If it is the same video, make it primary on the video's Files tab.");
                    return;
                }
                if (!deleteOriginal)
                {
                    unit.Complete(JobUnitOutcome.Succeeded, $"{playable.Basename}, already on this video, is now its primary file.");
                    return;
                }
                var removed = await maintenance.DeleteFileAsync(original.Id, deleteFromDisk: true, ct);
                unit.Complete(removed.Applied ? JobUnitOutcome.Succeeded : JobUnitOutcome.Failed, removed.Applied
                    ? $"{playable.Basename}, already on this video, is now its primary file; the original was deleted."
                    : $"{playable.Basename} is now primary, but the original could not be deleted: {removed.Reason}");
                return;
            }

            var tools = Tools;
            unit.Report(0, "Reading the file...");
            Probe probe;
            try
            {
                probe = await tools.ProbeAsync(source, ct);
            }
            catch (InvalidDataException ex)
            {
                unit.Complete(JobUnitOutcome.Failed, "ffprobe can't read the file: " + ex.Message);
                return;
            }
            if (probe.Video is null)
            {
                unit.Complete(JobUnitOutcome.Failed, "The file has no video stream.");
                return;
            }

            var known = await db.Set<VideoFile>().AsNoTracking()
                .Where(f => f.ParentFolderId == original.ParentFolderId).Select(f => f.Basename).ToListAsync(ct);
            var output = Planner.OutputPath(source, p => File.Exists(p) || File.Exists(p + PartialSuffix)
                || known.Contains(Path.GetFileName(p), StringComparer.OrdinalIgnoreCase));
            var partial = output + PartialSuffix;
            var drmHeader = Mp4Boxes.IsMp4Path(source) && Mp4Boxes.HasPssh(source);
            var plan = Planner.Build(probe, Path.GetExtension(source), source, partial, options.Rules, options.Encode, drmHeader);
            if (plan is null)
            {
                unit.Complete(JobUnitOutcome.Skipped, "Already plays in the browser.");
                return;
            }

            var verb = plan.Fix switch { Fix.Remux => "Copying into an MP4", Fix.Audio => "Converting the audio", _ => "Re-encoding to H.264" };
            unit.Report(0.02, verb + "...");
            var published = false;
            try
            {
                var duration = probe.Duration > 0 ? probe.Duration : original.Duration;
                var run = await tools.RunAsync(tools.FfmpegPath, plan.Arguments, TimeSpan.FromHours(12), line =>
                {
                    if (Ffmpeg.ProgressSeconds(line) is { } s && duration > 0)
                        unit.Report(0.02 + 0.83 * Math.Min(1, s / duration), verb + "...");
                }, ct);
                if (run.ExitCode != 0 || !File.Exists(partial))
                {
                    var why = run.TimedOut ? "ffmpeg took longer than 12 hours." : Ffmpeg.FirstLine(run.Errors) ?? $"ffmpeg stopped with exit code {run.ExitCode}.";
                    unit.Complete(JobUnitOutcome.Failed, $"{verb} failed: {why}");
                    return;
                }

                // ffmpeg can carry a DRM header into the new file (newer versions copy it as stream side data).
                // Every converted file is checked, because the header also turns up in files not flagged for it.
                Mp4Boxes.Neutralize(partial);
                unit.Report(0.87, "Checking the converted file...");
                var converted = await tools.ProbeAsync(partial, ct);
                if (Planner.Verify(probe, converted, plan) is { } problem)
                {
                    unit.Complete(JobUnitOutcome.Failed, problem + " The original was kept.");
                    return;
                }

                File.Move(partial, output);
                published = true;
                unit.Report(0.9, "Adding the converted file to the video...");
                await services.GetRequiredService<IScanService>().ImportDownloadedVideoAsync(output, videoId, ct);
                var name = Path.GetFileName(output);
                var added = await db.Set<VideoFile>().AsNoTracking()
                    .Where(f => f.VideoId == videoId && f.ParentFolderId == original.ParentFolderId && f.Basename == name)
                    .OrderByDescending(f => f.Id).Select(f => new { f.Id, f.Size }).FirstOrDefaultAsync(ct);
                if (added is null)
                {
                    unit.Complete(JobUnitOutcome.Failed, $"Converted to {name}, but Cove did not add it to the video. Run a scan to pick it up.");
                    return;
                }
                // Importing names an untitled video after the new file; keep it as it was.
                if (string.IsNullOrWhiteSpace(video.Title))
                    await db.Set<Video>().Where(v => v.Id == videoId)
                        .ExecuteUpdateAsync(s => s.SetProperty(v => v.Title, video.Title), ct);

                var summary = $"{(plan.Fix == Fix.Remux ? "Copied" : plan.Fix == Fix.Audio ? "Audio converted" : "Re-encoded")} to {name} ({Size(original.Size)} → {Size(added.Size)})";
                var notes = plan.Notes.Count > 0 ? " " + string.Join(" ", plan.Notes) : "";

                unit.Report(0.94, "Making the converted file primary...");
                var maintenance = services.GetRequiredService<IVideoFileMaintenanceService>();
                var swap = await maintenance.MakePrimaryWhenSameContentAsync(videoId, added.Id, ct);
                if (!swap.Applied)
                {
                    unit.Complete(JobUnitOutcome.Failed, $"{summary}, but it was not made primary: {swap.Reason} Both files are on the video.{notes}");
                    return;
                }
                if (!deleteOriginal)
                {
                    unit.Complete(JobUnitOutcome.Succeeded, $"{summary}; it now plays, and the original stays as an extra file.{notes}");
                    return;
                }
                var removal = await maintenance.DeleteFileAsync(original.Id, deleteFromDisk: true, ct);
                unit.Complete(removal.Applied ? JobUnitOutcome.Succeeded : JobUnitOutcome.Failed, removal.Applied
                    ? $"{summary}; it replaced the original, which was deleted.{notes}"
                    : $"{summary} and made primary, but the original could not be deleted: {removal.Reason}{notes}");
            }
            finally
            {
                if (!published)
                    try { File.Delete(partial); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            }
        });
    }

    private static string Size(long bytes) => bytes switch
    {
        >= 1L << 30 => $"{bytes / (double)(1L << 30):0.0} GB",
        >= 1L << 20 => $"{bytes / (double)(1L << 20):0} MB",
        _ => $"{bytes / 1024d:0} KB",
    };

    // ── Storage ─────────────────────────────────────────────────────────

    private async Task<Options> LoadOptionsAsync(CancellationToken ct)
    {
        var text = await Store.GetAsync(OptionsKey, ct);
        if (string.IsNullOrWhiteSpace(text))
            return new Options();
        try { return JsonSerializer.Deserialize<Options>(text, Json) ?? new Options(); }
        catch (JsonException) { return new Options(); }
    }

    // The check results, read from the store once and written back in batches: a library check records thousands.
    private Dictionary<int, CheckResult>? _checks;
    private int _unsaved;

    private async Task<Dictionary<int, CheckResult>> LoadChecksAsync(CancellationToken ct)
    {
        await _checksLock.WaitAsync(ct);
        try
        {
            if (_checks is null)
            {
                var text = await Store.GetAsync(ChecksKey, ct);
                try { _checks = string.IsNullOrWhiteSpace(text) ? [] : JsonSerializer.Deserialize<Dictionary<int, CheckResult>>(text, Json) ?? []; }
                catch (JsonException) { _checks = []; }
            }
            return new Dictionary<int, CheckResult>(_checks);
        }
        finally
        {
            _checksLock.Release();
        }
    }

    private async Task SaveCheckAsync(int fileId, CheckResult result, CancellationToken ct)
    {
        await LoadChecksAsync(ct);
        await _checksLock.WaitAsync(ct);
        try
        {
            _checks![fileId] = result;
            if (++_unsaved >= 25)
                await FlushChecksLockedAsync(ct);
        }
        finally
        {
            _checksLock.Release();
        }
    }

    private async Task FlushChecksAsync()
    {
        await _checksLock.WaitAsync();
        try { await FlushChecksLockedAsync(CancellationToken.None); }
        finally { _checksLock.Release(); }
    }

    private async Task FlushChecksLockedAsync(CancellationToken ct)
    {
        if (_checks is null || _unsaved == 0)
            return;
        await Store.SetAsync(ChecksKey, JsonSerializer.Serialize(_checks, Json), ct);
        _unsaved = 0;
    }

    private async Task ForgetChecksAsync(CancellationToken ct)
    {
        await _checksLock.WaitAsync(ct);
        try
        {
            _checks = [];
            _unsaved = 0;
            await Store.SetAsync(ChecksKey, "{}", ct);
        }
        finally
        {
            _checksLock.Release();
        }
    }

    /// <summary>Runs work as Cove's system principal: jobs have no caller, and the caller's rights were checked when the job was queued.</summary>
    private async Task InSystemScopeAsync(Func<IServiceProvider, Task> body)
    {
        var scopes = _scopes ?? throw new InvalidOperationException("Video Check was used before Cove initialized it.");
        await using var scope = scopes.CreateAsyncScope();
        var principals = scope.ServiceProvider.GetService<ICurrentPrincipalAccessor>();
        var previous = principals?.Current;
        principals?.Set(CovePrincipal.System());
        try
        {
            await body(scope.ServiceProvider);
        }
        finally
        {
            principals?.Set(previous);
        }
    }
}
