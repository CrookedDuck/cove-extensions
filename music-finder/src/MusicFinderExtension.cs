using System.Text.Json;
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

namespace MusicFinder;

/// <summary>Saved settings, read on the server.</summary>
public sealed record Options
{
    public bool SaveSegments { get; init; } = true;
    /// <summary>For many videos: listen all the way through instead of at a few spots.</summary>
    public bool WholeVideos { get; init; }
    public int Spots { get; init; } = 5;
    public int Interval { get; init; } = 30;

    public Options Checked() => this with { Spots = Math.Clamp(Spots, 1, 20), Interval = Math.Clamp(Interval, 15, 300) };
}

public sealed record ListenRequest(double At);
public sealed record SummaryRequest(List<Heard>? Heard);
public sealed record SaveRequest(Song? Song, List<Heard>? Heard);
public sealed record FindRequest(List<int>? VideoIds, bool Again = false);
public sealed record VideoSource(int Id, string? Path, double Duration, bool InZip, bool Clip);

/// <summary>
/// Music Finder: recognises the music in a video with Shazam and saves it as the TrackId and Genre custom fields, with a
/// segment per song when there are several. A Music tab on the video listens at the player's position or through the
/// whole video; a bulk action and a task do many videos.
/// </summary>
public sealed class MusicFinderExtension : FullExtensionBase
{
    private const string SettingsTab = "music-finder";
    private const string OptionsKey = "options";
    private const string MissesKey = "misses";
    // For tests: a stand-in for Shazam.
    private const string AddressVariable = "MUSIC_FINDER_SHAZAM_URL";
    private const int GiveUpAfter = 3;
    private static readonly string[] Videos = ["video"];
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private readonly Shazam _shazam = new(address: Environment.GetEnvironmentVariable(AddressVariable));
    private readonly SemaphoreSlim _missesLock = new(1, 1);
    private IServiceScopeFactory? _scopes;
    private IJobService? _jobs;
    private CoveConfiguration? _config;

    private string RouteBase => "/api/extensions/" + Id;

    public override Task InitializeAsync(IServiceProvider services, CancellationToken ct = default)
    {
        _scopes = services.GetRequiredService<IServiceScopeFactory>();
        _jobs = services.GetService<IJobService>();
        _config = services.GetService<CoveConfiguration>();
        return base.InitializeAsync(services, ct);
    }

    public override UIManifest GetUIManifest() => ManifestBuilder()
        .AddTab("video", "music", "Music", "MusicTab", order: 60, icon: "music")
        // Draws nothing: it tells the tab where the player is, also while Cove transcodes.
        .AddSlot("media-player-overlay", "PlayerClock")
        .AddAction("find-music", "Find music", "bulk", Videos, icon: "music", apiEndpoint: null, handlerName: "findMusic", order: 60,
            requiredPermission: Permissions.VideosWrite)
        .AddSettingsTab(SettingsTab, "Music Finder", icon: "music", parentTabKey: "data-sources",
            description: "Recognise the music in videos with Shazam and save the song and genre.",
            searchKeywords: ["shazam", "song", "track", "genre", "soundtrack", "audio"])
        .AddSettingsSection(SettingsTab, "Music Finder", "MusicSettings", id: "music-finder-settings")
        .Build();

    protected override void DefineJobs() => Job("find-music", "Find the music in videos", async (_, progress, ct) =>
        {
            var (jobId, count) = await StartAsync(CovePrincipal.System(), null, again: false, ct);
            progress.Report(100, jobId is null ? "Every video has a song or was listened to already." : $"Queued {Count(count)}.");
        },
        description: "Recognises the music in every video without a TrackId, with Music Finder's settings. Videos where nothing was found before are left out.",
        supportsParameters: false, showInTaskList: true);

    public override void MapEndpoints(IEndpointRouteBuilder endpoints)
    {
        endpoints.MapGet(RouteBase + "/options", async (CancellationToken ct) =>
                Results.Json(new { options = await LoadOptionsAsync(ct), misses = (await LoadMissesAsync(ct)).Count }, Json))
            .RequireCovePermission(Permissions.VideosRead).WithName("MusicFinderOptions");

        endpoints.MapPut(RouteBase + "/options", async (Options body, CancellationToken ct) =>
            {
                var options = body.Checked();
                await Store.SetAsync(OptionsKey, JsonSerializer.Serialize(options, Json), ct);
                return Results.Json(options, Json);
            })
            .RequireCovePermission(Permissions.VideosWrite).WithName("MusicFinderSaveOptions");

        endpoints.MapDelete(RouteBase + "/misses", async (CancellationToken ct) =>
            {
                await ChangeMissesAsync(misses => misses.Clear(), ct);
                return Results.NoContent();
            })
            .RequireCovePermission(Permissions.VideosWrite).WithName("MusicFinderForgetMisses");

        endpoints.MapGet(RouteBase + "/videos/{id:int}", async (int id, DbContext db, CancellationToken ct) =>
            {
                if (await SourceAsync(db, id, ct) is not { } source)
                    return Results.NotFound(new { error = "The video is gone." });
                var options = await LoadOptionsAsync(ct);
                return Results.Json(new
                {
                    saved = await Metadata.ReadAsync(db, id, ct),
                    problem = Problem(source),
                    positions = Listening.Whole(source.Duration, options.Interval),
                }, Json);
            })
            .RequireCovePermission(Permissions.VideosRead).WithName("MusicFinderVideo");

        endpoints.MapPost(RouteBase + "/videos/{id:int}/listen", async (int id, ListenRequest body, DbContext db, CancellationToken ct) =>
            {
                if (await SourceAsync(db, id, ct) is not { } source)
                    return Results.NotFound(new { error = "The video is gone." });
                if (Problem(source) is { } problem)
                    return Results.BadRequest(new { error = problem });
                if (!double.IsFinite(body.At))
                    return Results.BadRequest(new { error = "That is not a position in the video." });
                try
                {
                    // Near the end there may be too little left to recognise, so listen to the last seconds.
                    var last = Math.Max(0, source.Duration - Listening.ClipSeconds);
                    return Results.Json(await ListenAsync(source, Math.Clamp(body.At, 0, last), ct), Json);
                }
                catch (Exception ex) when (ex is ShazamUnavailableException or InvalidDataException or InvalidOperationException)
                {
                    return Results.Json(new { error = ex.Message }, statusCode: StatusCodes.Status502BadGateway);
                }
            })
            .RequireCovePermission(Permissions.VideosWrite).WithName("MusicFinderListen");

        endpoints.MapPost(RouteBase + "/summary", (SummaryRequest body) => Results.Json(Listening.Summarize(Clean(body.Heard)), Json))
            .RequireCovePermission(Permissions.VideosRead).WithName("MusicFinderSummary");

        endpoints.MapPost(RouteBase + "/videos/{id:int}/save", async (int id, SaveRequest body, HttpContext http, DbContext db, CancellationToken ct) =>
            {
                if (await SourceAsync(db, id, ct) is null)
                    return Results.NotFound(new { error = "The video is gone." });
                if (body.Song is not { Title.Length: > 0 } song || song.Artist is null)
                    return Results.BadRequest(new { error = "There is no song to save." });
                var options = await LoadOptionsAsync(ct);
                var principal = http.RequestServices.GetService<ICurrentPrincipalAccessor>()?.Current;
                // Segments only after listening to the whole video, and only for people who may edit them.
                var spans = options.SaveSegments && body.Heard is { Count: > 0 } && principal?.Has(Permissions.SegmentsWrite) == true
                    ? Listening.Summarize(Clean(body.Heard)).Spans : null;
                try
                {
                    var note = await Metadata.SaveAsync(http.RequestServices, id, song, spans, replaceGenre: true, ct);
                    await ChangeMissesAsync(misses => misses.Remove(id), ct);
                    return Results.Json(new { saved = await Metadata.ReadAsync(db, id, ct), segments = spans?.Count > 1 ? spans.Count : 0, note }, Json);
                }
                catch (InvalidOperationException ex)
                {
                    return Results.BadRequest(new { error = ex.Message });
                }
            })
            .RequireCovePermission(Permissions.VideosWrite).WithName("MusicFinderSave");

        endpoints.MapPost(RouteBase + "/find", async (FindRequest body, HttpContext http, CancellationToken ct) =>
            {
                var principal = http.RequestServices.GetService<ICurrentPrincipalAccessor>()?.Current;
                var ids = body.VideoIds?.Where(id => id > 0).Distinct().ToList();
                if (ids is { Count: 0 })
                    return Results.BadRequest(new { error = "Pick at least one video." });
                if (ids is not null)
                {
                    // The job runs with Cove's own rights, so only pass on videos this person can see.
                    var db = http.RequestServices.GetRequiredService<DbContext>();
                    ids = await db.Set<Video>().AsNoTracking().Where(v => ids.Contains(v.Id)).Select(v => v.Id).ToListAsync(ct);
                }
                var (jobId, count) = await StartAsync(principal, ids, body.Again, ct);
                return Results.Json(new { jobId, count }, Json);
            })
            .RequireCovePermission(Permissions.VideosWrite).RequireCovePermission(Permissions.JobsRun).WithName("MusicFinderFind");
    }

    private static IEnumerable<Heard> Clean(List<Heard>? heard)
        => (heard ?? []).Where(clip => clip is not null && double.IsFinite(clip.At) && clip.At >= 0 && clip.Song is not { Title: null or "" } and not { Artist: null })
            .Take(Listening.MaxClips);

    private static string Count(int videos) => $"{videos} video{(videos == 1 ? "" : "s")}";

    // ── Listening ───────────────────────────────────────────────────────

    private static Task<VideoSource?> SourceAsync(DbContext db, int id, CancellationToken ct)
        => db.Set<Video>().AsNoTracking().Where(v => v.Id == id).Select(v => new VideoSource(
                v.Id, v.PrimaryFile != null ? v.PrimaryFile.Path : null, v.PrimaryFile != null ? v.PrimaryFile.Duration : 0,
                v.PrimaryFile != null && v.PrimaryFile.ZipFileId != null, v.ParentVideoId != null))
            .SingleOrDefaultAsync(ct)!;

    private static string? Problem(VideoSource source)
        => source.Clip ? "This is a clip of another video. Open the whole video to find its music."
            : source.Path is null ? "This video has no file."
            : source.InZip ? "The file is inside a zip, so its sound can't be read."
            : null;

    private async Task<Heard> ListenAsync(VideoSource source, double at, CancellationToken ct)
    {
        var path = FilesystemPaths.ToNativePath(source.Path!);
        if (!File.Exists(path))
            throw new InvalidDataException("The file is missing from the disk.");
        var samples = await Sound.ReadAsync(Sound.Locate(_config?.FfmpegPath), path, at, Listening.ClipSeconds, ct);
        var signature = Signature.From(samples);
        // Nothing to hear: don't bother Shazam.
        return signature.PeakCount == 0 ? new Heard(at, null) : await _shazam.RecognizeAsync(signature, at, ct);
    }

    // ── Many videos ─────────────────────────────────────────────────────

    /// <param name="ids">The videos picked, or null for the whole library.</param>
    /// <param name="again">Also videos that have a TrackId.</param>
    private async Task<(string? JobId, int Count)> StartAsync(CovePrincipal? principal, List<int>? ids, bool again, CancellationToken ct)
    {
        var jobs = _jobs ?? throw new InvalidOperationException("Cove's job service is not available to Music Finder.");
        var options = await LoadOptionsAsync(ct);
        var labels = new Dictionary<int, string>();
        await InSystemScopeAsync(async services =>
        {
            var db = services.GetRequiredService<DbContext>();
            var done = again ? [] : await Metadata.WithTrackAsync(db, ct);
            // Picked videos are listened to again even when nothing was found before.
            if (ids is null)
                done.UnionWith((await LoadMissesAsync(ct)).Keys);
            var videos = db.Set<Video>().AsNoTracking().Where(v => v.ParentVideoId == null && v.PrimaryFile != null && v.PrimaryFile.ZipFileId == null);
            if (ids is not null)
                videos = videos.Where(v => ids.Contains(v.Id));
            foreach (var v in await videos.OrderBy(v => v.Id).Select(v => new { v.Id, v.Title, v.PrimaryFile!.Basename }).ToListAsync(ct))
                if (!done.Contains(v.Id))
                    labels[v.Id] = string.IsNullOrWhiteSpace(v.Title) ? v.Basename : v.Title;
        });
        if (labels.Count == 0)
            return (null, 0);

        var jobId = jobs.EnqueueFor(principal is null ? null : JobOwner.FromPrincipal(principal), "music-finder", $"Finding the music in {Count(labels.Count)}", async (progress, token) =>
        {
            var finished = 0;
            var failures = 0;
            string? stopped = null;
            var result = await jobs.RunBatchAsync(labels.Keys.ToList(), 1, async (id, unit, unitToken) =>
                {
                    try
                    {
                        if (stopped is not null)
                        {
                            unit.Complete(JobUnitOutcome.Skipped, "Not tried: " + stopped);
                            return;
                        }
                        await FindAsync(id, options, again, unit, unitToken);
                        failures = 0;
                    }
                    catch (ShazamUnavailableException ex)
                    {
                        unit.Complete(JobUnitOutcome.Failed, ex.Message);
                        if (++failures >= GiveUpAfter)
                            stopped = ex.Message;
                    }
                    catch (Exception ex) when (ex is InvalidDataException or InvalidOperationException)
                    {
                        unit.Complete(JobUnitOutcome.Failed, ex.Message);
                    }
                    finally
                    {
                        progress.Report((double)++finished / labels.Count, $"{finished} of {labels.Count}");
                    }
                }, progress, (id, _) => id.ToString(System.Globalization.CultureInfo.InvariantCulture), id => labels[id], token);
            progress.SetSummary($"{result.SucceededUnits} found, {result.SkippedUnits} without a song, {result.FailedUnits} failed."
                + (stopped is null ? "" : " Stopped early: " + stopped));
        });
        return (jobId, labels.Count);
    }

    private Task FindAsync(int id, Options options, bool again, IJobUnit unit, CancellationToken ct) => InSystemScopeAsync(async services =>
    {
        var db = services.GetRequiredService<DbContext>();
        if (await SourceAsync(db, id, ct) is not { } source || Problem(source) is not null)
        {
            unit.Complete(JobUnitOutcome.Skipped, "The video or its file is gone.");
            return;
        }
        var positions = options.WholeVideos ? Listening.Whole(source.Duration, options.Interval) : Listening.Spots(source.Duration, options.Spots);
        var heard = new List<Heard>();
        foreach (var at in positions)
        {
            unit.Report((double)heard.Count / positions.Count, $"Listening at {TimeSpan.FromSeconds(at):h\\:mm\\:ss}...");
            heard.Add(await ListenAsync(source, at, ct));
        }
        var found = Listening.Summarize(heard);
        if (found.Best is not { } song || !found.Sure)
        {
            await ChangeMissesAsync(misses => misses[id] = DateTime.UtcNow, ct);
            unit.Complete(JobUnitOutcome.Skipped, found.Best is null ? "No song recognised."
                : $"Not saved, heard only once and not an exact match: {found.Best.TrackId}");
            return;
        }
        var spans = options.SaveSegments && options.WholeVideos ? found.Spans : null;
        var note = await Metadata.SaveAsync(services, id, song, spans, replaceGenre: again, ct);
        await ChangeMissesAsync(misses => misses.Remove(id), ct);
        unit.Complete(JobUnitOutcome.Succeeded, $"{song.TrackId}, heard at {found.BestClips} of {found.Clips} positions.{(note is null ? "" : " " + note)}");
    });

    // ── Stored settings ─────────────────────────────────────────────────

    private async Task<Options> LoadOptionsAsync(CancellationToken ct)
        => (await ReadStoreAsync<Options>(OptionsKey, ct) ?? new Options()).Checked();

    /// <summary>Videos where nothing was found, so the task doesn't ask Shazam about them every time.</summary>
    private async Task<Dictionary<int, DateTime>> LoadMissesAsync(CancellationToken ct)
        => await ReadStoreAsync<Dictionary<int, DateTime>>(MissesKey, ct) ?? [];

    private async Task ChangeMissesAsync(Action<Dictionary<int, DateTime>> change, CancellationToken ct)
    {
        await _missesLock.WaitAsync(ct);
        try
        {
            var misses = await LoadMissesAsync(ct);
            change(misses);
            await Store.SetAsync(MissesKey, JsonSerializer.Serialize(misses, Json), ct);
        }
        finally
        {
            _missesLock.Release();
        }
    }

    private async Task<T?> ReadStoreAsync<T>(string key, CancellationToken ct) where T : class
    {
        try
        {
            return await Store.GetAsync(key, ct) is { Length: > 0 } text ? JsonSerializer.Deserialize<T>(text, Json) : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>Runs work as Cove's system principal: jobs have no caller, and the caller's rights were checked when the job was queued.</summary>
    private async Task InSystemScopeAsync(Func<IServiceProvider, Task> body)
    {
        var scopes = _scopes ?? throw new InvalidOperationException("Music Finder was used before Cove initialized it.");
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
