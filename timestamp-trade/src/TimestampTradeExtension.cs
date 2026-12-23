using System.Collections.Concurrent;
using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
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

namespace TimestampTrade;

/// <param name="VideoIds">The videos picked, or null for the library.</param>
/// <param name="All">For the library: also videos that have markers.</param>
public sealed record SyncRequest(List<int>? VideoIds, bool All = false);
/// <param name="What">markers, groups, eroscripts or galleries.</param>
/// <param name="Again">Also what was sent before and hasn't changed since.</param>
public sealed record SubmitRequest(string? What, List<int>? VideoIds, bool Again = false);

/// <summary>
/// Timestamp Trade: a port of the Stash plugin. Gets a video's markers from timestamp.trade by its StashDB (or other
/// metadata server) ID and saves them as segments, optionally with the site's URLs, groups and galleries. Sends the
/// user's own markers there only when asked.
/// </summary>
public sealed class TimestampTradeExtension : FullExtensionBase
{
    private const string SettingsTab = "timestamp-trade";
    private const string OptionsKey = "options";
    private const string SentKey = "sent";
    // For tests: a stand-in for timestamp.trade.
    private const string AddressVariable = "TIMESTAMP_TRADE_URL";
    private const int GiveUpAfter = 3;
    private const int PageSize = 24;
    private static readonly TimeSpan AutoDelay = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan PreviewLife = TimeSpan.FromMinutes(30);
    private static readonly string[] Videos = ["video"];
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private readonly Site _site = new(address: Environment.GetEnvironmentVariable(AddressVariable));
    private readonly SemaphoreSlim _sentLock = new(1, 1);
    private IServiceScopeFactory? _scopes;
    private IJobService? _jobs;
    private CoveConfiguration? _config;
    private ILogger _log = NullLogger.Instance;

    // What was just edited or added, looked up together once it goes quiet.
    private readonly ConcurrentDictionary<int, byte> _editedVideos = new();
    private readonly ConcurrentDictionary<int, byte> _newGalleries = new();
    // The IDs a video was last looked up with, so that editing its title doesn't ask the site again.
    private readonly ConcurrentDictionary<int, string> _lookedUp = new();
    private int _flushScheduled;

    // What a preview showed, so that saving from it doesn't ask the site again.
    private readonly ConcurrentDictionary<int, (SiteScene Scene, DateTime Until)> _previewed = new();

    private string RouteBase => "/api/extensions/" + Id;

    public override Task InitializeAsync(IServiceProvider services, CancellationToken ct = default)
    {
        _scopes = services.GetRequiredService<IServiceScopeFactory>();
        _jobs = services.GetService<IJobService>();
        _config = services.GetService<CoveConfiguration>();
        _log = services.GetService<ILoggerFactory>()?.CreateLogger("TimestampTrade") ?? NullLogger.Instance;
        return base.InitializeAsync(services, ct);
    }

    public override UIManifest GetUIManifest() => ManifestBuilder()
        .AddAction("get-markers", "Get markers", "toolbar", Videos, icon: "bookmark", apiEndpoint: null, handlerName: "getMarkers", order: 62,
            requiredPermission: Permissions.SegmentsWrite)
        .AddAction("get-markers-selected", "Get markers", "bulk", Videos, icon: "bookmark", apiEndpoint: null, handlerName: "getMarkers", order: 62,
            requiredPermission: Permissions.SegmentsWrite)
        .AddAction("pick-markers", "Pick markers…", "toolbar", Videos, icon: "bookmark", apiEndpoint: null, handlerName: "pickMarkers", order: 63,
            requiredPermission: Permissions.SegmentsWrite)
        .AddAction("pick-markers-selected", "Pick markers…", "bulk", Videos, icon: "bookmark", apiEndpoint: null, handlerName: "pickMarkers", order: 63,
            requiredPermission: Permissions.SegmentsWrite)
        .AddAction("submit-markers-selected", "Share markers", "bulk", Videos, icon: "upload", apiEndpoint: null, handlerName: "shareMarkers", order: 64,
            requiredPermission: Permissions.SegmentsWrite)
        .AddPage(new UIPageDefinition("timestamp-trade", "Timestamp Trade", Icon: "bookmark", NavOrder: 120,
            RequiredPermission: Permissions.SegmentsWrite, ComponentName: "TimestampTradeBrowser"))
        .AddSettingsTab(SettingsTab, "Timestamp Trade", icon: "bookmark", parentTabKey: "data-sources",
            description: "Get markers for videos from timestamp.trade, and share your own.",
            searchKeywords: ["markers", "segments", "timestamps", "stash", "stashdb", "timestamp.trade", "submit"])
        .AddSettingsSection(SettingsTab, "Timestamp Trade", "TimestampTradeSettings", id: "timestamp-trade-settings")
        .Build();

    protected override void DefineJobs()
    {
        Job("sync-videos", "Get markers from timestamp.trade", async (_, progress, ct) =>
            {
                var (jobId, count) = await StartVideosAsync(CovePrincipal.System(), null, all: false, automatic: false, ct);
                progress.Report(100, jobId is null ? "No video with a metadata server ID is without markers." : $"Queued {VideoSync.Count(count, "video")}.");
            },
            description: "Looks up every video that has a StashDB or other metadata server ID and no markers, with Timestamp Trade's settings.",
            supportsParameters: false, showInTaskList: true);
        Job("sync-galleries", "Fill in galleries from timestamp.trade", async (_, progress, ct) =>
            {
                var (jobId, count) = await StartGalleriesAsync(CovePrincipal.System(), null, ct);
                progress.Report(100, jobId is null ? "No gallery without a URL has an MD5 to look it up by." : $"Queued {Galleries(count)}.");
            },
            description: "Looks up every gallery that has an MD5 and no URL, and fills in its title, date, studio, performers, tags and URLs.",
            supportsParameters: false, showInTaskList: true);
    }

    protected override void DefineEventHandlers()
    {
        OnUpdated("video", (evt, _) => Edited(_editedVideos, evt.EntityId));
        OnCreated("gallery", (evt, _) => Edited(_newGalleries, evt.EntityId));
    }

    public override void MapEndpoints(IEndpointRouteBuilder endpoints)
    {
        endpoints.MapGet(RouteBase + "/options", async (CancellationToken ct) => Results.Json(await LoadOptionsAsync(ct), Json))
            .RequireCovePermission(Permissions.VideosRead).WithName("TimestampTradeOptions");

        // The settings name a folder on the server that files are written to.
        endpoints.MapPut(RouteBase + "/options", async (Options body, CancellationToken ct) =>
            {
                var options = body.Checked();
                if (options.DownloadFolder.Length > 0 && !InLibrary(options.DownloadFolder))
                    return Results.BadRequest(new { error = "The download folder has to be inside one of Cove's library folders." });
                await Store.SetAsync(OptionsKey, JsonSerializer.Serialize(options, Json), ct);
                return Results.Json(options, Json);
            })
            .RequireCovePermission(Permissions.SystemSettingsWrite).WithName("TimestampTradeSaveOptions");

        endpoints.MapGet(RouteBase + "/counts", async (DbContext db, CancellationToken ct) => Results.Json(new
            {
                withoutMarkers = await Lookups(db, all: false).CountAsync(ct),
                all = await Lookups(db, all: true).CountAsync(ct),
                galleries = await GallerySync.Candidates(db).CountAsync(ct),
                submit = new
                {
                    markers = await Submission.Videos(db, "markers")!.CountAsync(ct),
                    groups = await Submission.Videos(db, "groups")!.CountAsync(ct),
                    eroscripts = await Submission.Videos(db, "eroscripts")!.CountAsync(ct),
                    galleries = await Submission.Galleries(db).CountAsync(ct),
                },
            }, Json))
            .RequireCovePermission(Permissions.VideosRead).WithName("TimestampTradeCounts");

        endpoints.MapGet(RouteBase + "/browse", async (string? show, string? q, int? page, string? ids, DbContext db, CancellationToken ct) =>
            {
                var videos = Lookups(db, all: show is "with" or "all");
                if (show == "with")
                    videos = videos.Where(v => VideoSync.MarkersOf(db).Any(s => s.HostId == v.Id));
                if (ids is not null)
                {
                    var picked = ids.Split(',').Select(text => int.TryParse(text, CultureInfo.InvariantCulture, out var id) ? id : 0).ToList();
                    videos = videos.Where(v => picked.Contains(v.Id));
                }
                foreach (var word in (q ?? "").ToLowerInvariant().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Take(8))
                    videos = videos.Where(v => v.Title!.ToLower().Contains(word) || v.Files.Any(f => f.Basename.ToLower().Contains(word))
                        || v.Studio!.Name.ToLower().Contains(word) || v.VideoPerformers.Any(p => p.Performer!.Name.ToLower().Contains(word))
                        || v.VideoTags.Any(t => t.Tag!.Name.ToLower().Contains(word)));
                var total = await videos.CountAsync(ct);
                var pages = Math.Max(1, (total + PageSize - 1) / PageSize);
                var at = Math.Clamp(page ?? 1, 1, pages);
                var items = await videos.OrderByDescending(v => v.Id).Skip((at - 1) * PageSize).Take(PageSize).Select(v => new
                {
                    v.Id,
                    v.Title,
                    FileName = v.PrimaryFile != null ? v.PrimaryFile.Basename : null,
                    Duration = v.PrimaryFile != null ? v.PrimaryFile.Duration : 0,
                    Studio = v.Studio != null ? v.Studio.Name : null,
                    v.Date,
                    Performers = v.VideoPerformers.Select(p => p.Performer!.Name).ToList(),
                    Markers = VideoSync.MarkersOf(db).Count(s => s.HostId == v.Id),
                }).AsSplitQuery().ToListAsync(ct);
                return Results.Json(new { total, page = at, pages, items }, Json);
            })
            .RequireCovePermission(Permissions.VideosRead).RequireCovePermission(Permissions.SegmentsRead).WithName("TimestampTradeBrowse");

        endpoints.MapPost(RouteBase + "/videos/{id:int}/preview", async (int id, bool? cached, IServiceProvider services, CancellationToken ct) =>
            {
                try
                {
                    var (scene, preview) = await new VideoSync(services, _site, await LoadOptionsAsync(ct)).PreviewAsync(id, cached == true ? Previewed(id) : null, ct);
                    foreach (var (old, entry) in _previewed)
                        if (entry.Until < DateTime.UtcNow)
                            _previewed.TryRemove(old, out _);
                    if (scene is not null)
                        _previewed[id] = (scene, DateTime.UtcNow + PreviewLife);
                    return Results.Json(preview, Json);
                }
                catch (SiteUnavailableException ex)
                {
                    return Results.Json(new { error = ex.Message }, Json, statusCode: StatusCodes.Status502BadGateway);
                }
            })
            .RequireCovePermission(Permissions.VideosRead).RequireCovePermission(Permissions.SegmentsWrite).WithName("TimestampTradePreview");

        endpoints.MapPost(RouteBase + "/videos/{id:int}/save", async (int id, Choice body, HttpContext http, IServiceProvider services, CancellationToken ct) =>
            {
                var options = await LoadOptionsAsync(ct);
                var known = Previewed(id);
                try
                {
                    var result = await new VideoSync(services, _site, options).SaveAsync(id, known, body, ct);
                    // Pictures take a while, so they go to a job. The query makes sure this person can see the video.
                    var jobId = body.Pictures && await PickedAsync(services.GetRequiredService<DbContext>(), [id], ct) is { Count: > 0 }
                        ? Enqueue(Caller(http), "timestamp-trade-pictures", "Getting pictures from timestamp.trade", [id], VideoLabelsAsync,
                            (jobServices, videoId, token) => new VideoSync(jobServices, _site, options).SavePicturesAsync(videoId, known, token), "updated", "without news")
                        : null;
                    return Results.Json(new { result.Changed, result.Message, jobId }, Json);
                }
                catch (SiteUnavailableException ex)
                {
                    return Results.Json(new { error = ex.Message }, Json, statusCode: StatusCodes.Status502BadGateway);
                }
            })
            .RequireCovePermission(Permissions.VideosWrite).RequireCovePermission(Permissions.SegmentsWrite).RequireCovePermission(Permissions.JobsRun)
            .WithName("TimestampTradeSave");

        endpoints.MapPost(RouteBase + "/sync", async (SyncRequest body, HttpContext http, DbContext db, CancellationToken ct) =>
            {
                var ids = await PickedAsync(db, body.VideoIds, ct);
                if (ids is { Count: 0 })
                    return Results.BadRequest(new { error = "Pick at least one video." });
                var (jobId, count) = await StartVideosAsync(Caller(http), ids, body.All, automatic: false, ct);
                return Results.Json(new { jobId, count }, Json);
            })
            .RequireCovePermission(Permissions.VideosWrite).RequireCovePermission(Permissions.SegmentsWrite).RequireCovePermission(Permissions.JobsRun)
            .WithName("TimestampTradeSync");

        endpoints.MapPost(RouteBase + "/galleries/sync", async (HttpContext http, CancellationToken ct) =>
            {
                var (jobId, count) = await StartGalleriesAsync(Caller(http), null, ct);
                return Results.Json(new { jobId, count }, Json);
            })
            .RequireCovePermission(Permissions.GalleriesWrite).RequireCovePermission(Permissions.JobsRun).WithName("TimestampTradeSyncGalleries");

        endpoints.MapPost(RouteBase + "/submit", async (SubmitRequest body, HttpContext http, DbContext db, CancellationToken ct) =>
            {
                var what = body.What ?? "markers";
                List<int> ids;
                if (what == "galleries")
                    ids = await Submission.Galleries(db).OrderBy(g => g.Id).Select(g => g.Id).ToListAsync(ct);
                else if (Submission.Videos(db, what) is { } videos)
                {
                    if (body.VideoIds is { } picked)
                        videos = videos.Where(v => picked.Contains(v.Id));
                    ids = await videos.OrderBy(v => v.Id).Select(v => v.Id).ToListAsync(ct);
                }
                else
                    return Results.BadRequest(new { error = "There is nothing of that kind to send." });
                var options = (await LoadOptionsAsync(ct)).For(what);
                var jobId = ids.Count == 0 ? null : StartSubmit(Caller(http), what == "galleries", ids, body.Again, options);
                return Results.Json(new { jobId, count = ids.Count }, Json);
            })
            .RequireCovePermission(Permissions.VideosWrite).RequireCovePermission(Permissions.SegmentsWrite).RequireCovePermission(Permissions.JobsRun)
            .WithName("TimestampTradeSubmit");
    }

    private SiteScene? Previewed(int id) => _previewed.TryGetValue(id, out var entry) && entry.Until > DateTime.UtcNow ? entry.Scene : null;

    private static CovePrincipal? Caller(HttpContext http) => http.RequestServices.GetService<ICurrentPrincipalAccessor>()?.Current;

    /// <summary>The job runs with Cove's own rights, so only pass on videos this person can see.</summary>
    private static async Task<List<int>?> PickedAsync(DbContext db, List<int>? ids, CancellationToken ct)
        => ids is null ? null : await db.Set<Video>().AsNoTracking().Where(v => ids.Contains(v.Id)).Select(v => v.Id).ToListAsync(ct);

    private bool InLibrary(string folder)
    {
        if (!Path.IsPathFullyQualified(folder))
            return false;
        var path = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder));
        return (_config?.CovePaths ?? []).Any(root =>
        {
            var parent = Path.TrimEndingDirectorySeparator(Path.GetFullPath(FilesystemPaths.ToNativePath(root.Path)));
            return string.Equals(path, parent, FilesystemPaths.PathComparison)
                || path.StartsWith(parent + Path.DirectorySeparatorChar, FilesystemPaths.PathComparison);
        });
    }

    private static string Galleries(int count) => $"{count} {(count == 1 ? "gallery" : "galleries")}";

    // ── Getting ─────────────────────────────────────────────────────────

    /// <summary>The library's videos that can be looked up.</summary>
    private static IQueryable<Video> Lookups(DbContext db, bool all)
    {
        var videos = db.Set<Video>().AsNoTracking().Where(v => v.ParentVideoId == null
            && (v.RemoteIds.Any() || v.Urls.Any(u => u.Url.StartsWith(Site.ScenePrefix)))
            && !v.VideoTags.Any(t => t.Tag!.Name == ControlTags.SkipSync));
        return all ? videos : videos.Where(v => !VideoSync.MarkersOf(db).Any(s => s.HostId == v.Id));
    }

    private async Task<(string? JobId, int Count)> StartVideosAsync(CovePrincipal? principal, List<int>? ids, bool all, bool automatic, CancellationToken ct)
    {
        if (ids is null)
            await InSystemScopeAsync(async services =>
                ids = await Lookups(services.GetRequiredService<DbContext>(), all).OrderBy(v => v.Id).Select(v => v.Id).ToListAsync(ct));
        if (ids!.Count == 0)
            return (null, 0);
        var options = await LoadOptionsAsync(ct);
        var jobId = Enqueue(principal, "timestamp-trade-sync", $"Getting markers for {VideoSync.Count(ids.Count, "video")} from timestamp.trade", ids, VideoLabelsAsync,
            (services, id, token) => new VideoSync(services, _site, options).RunAsync(id, automatic, token), "updated", "without news");
        return (jobId, ids.Count);
    }

    private async Task<(string? JobId, int Count)> StartGalleriesAsync(CovePrincipal? principal, List<int>? ids, CancellationToken ct)
    {
        await InSystemScopeAsync(async services =>
        {
            var galleries = GallerySync.Candidates(services.GetRequiredService<DbContext>());
            if (ids is not null)
                galleries = galleries.Where(g => ids.Contains(g.Id));
            ids = await galleries.OrderBy(g => g.Id).Select(g => g.Id).ToListAsync(ct);
        });
        if (ids!.Count == 0)
            return (null, 0);
        var jobId = Enqueue(principal, "timestamp-trade-galleries", $"Looking up {Galleries(ids.Count)} on timestamp.trade", ids, GalleryLabelsAsync,
            (services, id, token) => new GallerySync(services, _site).RunAsync(id, token), "filled in", "without news");
        return (jobId, ids.Count);
    }

    // ── Sharing ─────────────────────────────────────────────────────────

    private string StartSubmit(CovePrincipal? principal, bool galleries, List<int> ids, bool again, Options options)
        => Enqueue(principal, "timestamp-trade-submit", $"Sending {(galleries ? Galleries(ids.Count) : VideoSync.Count(ids.Count, "video"))} to timestamp.trade", ids,
            galleries ? GalleryLabelsAsync : VideoLabelsAsync, async (services, id, ct) =>
            {
                var submission = new Submission(services.GetRequiredService<DbContext>(), options);
                var body = galleries ? await submission.GalleryAsync(id, ct) : await submission.VideoAsync(id, ct);
                if (body is null)
                    return new SyncResult(false, "It is gone.");
                var key = (galleries ? "g" : "v") + id.ToString(CultureInfo.InvariantCulture);
                var print = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(body)))[..16];
                if (!again && (await LoadSentAsync(ct)).GetValueOrDefault(key) == print)
                    return new SyncResult(false, "Sent before, and nothing changed since.");
                await (galleries ? _site.SubmitGalleryAsync(body, ct) : _site.SubmitVideoAsync(body, ct));
                await SaveSentAsync(key, print);
                return new SyncResult(true, galleries ? "Sent." : $"Sent with {VideoSync.Count(((JsonArray)body["scene_markers"]!).Count, "marker")}.");
            }, "sent", "not sent");

    // ── Jobs ────────────────────────────────────────────────────────────

    private string Enqueue(CovePrincipal? principal, string type, string description, List<int> ids,
        Func<DbContext, IReadOnlyCollection<int>, CancellationToken, Task<Dictionary<int, string>>> label,
        Func<IServiceProvider, int, CancellationToken, Task<SyncResult>> work, string succeeded, string skipped)
    {
        var jobs = _jobs ?? throw new InvalidOperationException("Cove's job service is not available to Timestamp Trade.");
        return jobs.EnqueueFor(principal is null ? null : JobOwner.FromPrincipal(principal), type, description, async (progress, ct) =>
        {
            var labels = new Dictionary<int, string>();
            await InSystemScopeAsync(async services =>
            {
                foreach (var chunk in ids.Chunk(2000))
                    foreach (var (id, name) in await label(services.GetRequiredService<DbContext>(), chunk, ct))
                        labels[id] = name;
            });
            var (finished, failures) = (0, 0);
            string? stopped = null;
            var result = await jobs.RunBatchAsync(ids, 1, async (id, unit, token) =>
                {
                    if (stopped is not null)
                    {
                        unit.Complete(JobUnitOutcome.Skipped, "Not tried: " + stopped);
                        return;
                    }
                    try
                    {
                        SyncResult? done = null;
                        await InSystemScopeAsync(async services => done = await work(services, id, token));
                        unit.Complete(done!.Changed ? JobUnitOutcome.Succeeded : JobUnitOutcome.Skipped, done.Message);
                        failures = 0;
                    }
                    catch (SiteUnavailableException ex)
                    {
                        unit.Complete(JobUnitOutcome.Failed, ex.Message);
                        _lookedUp.TryRemove(id, out _);
                        if (++failures >= GiveUpAfter)
                            stopped = ex.Message;
                    }
                    finally
                    {
                        progress.Report((double)++finished / ids.Count, $"{finished} of {ids.Count}");
                    }
                }, progress, (id, _) => id.ToString(CultureInfo.InvariantCulture), id => labels.GetValueOrDefault(id, "#" + id), ct);
            progress.SetSummary($"{result.SucceededUnits} {succeeded}, {result.SkippedUnits} {skipped}, {result.FailedUnits} failed."
                + (stopped is null ? "" : " Stopped early: " + stopped));
        });
    }

    private static async Task<Dictionary<int, string>> VideoLabelsAsync(DbContext db, IReadOnlyCollection<int> ids, CancellationToken ct)
        => (await db.Set<Video>().AsNoTracking().Where(v => ids.Contains(v.Id))
                .Select(v => new { v.Id, v.Title, Name = v.PrimaryFile != null ? v.PrimaryFile.Basename : null }).ToListAsync(ct))
            .ToDictionary(v => v.Id, v => !string.IsNullOrWhiteSpace(v.Title) ? v.Title : v.Name ?? $"Video {v.Id}");

    private static async Task<Dictionary<int, string>> GalleryLabelsAsync(DbContext db, IReadOnlyCollection<int> ids, CancellationToken ct)
        => (await db.Set<Gallery>().AsNoTracking().Where(g => ids.Contains(g.Id))
                .Select(g => new { g.Id, g.Title, Name = g.Files.Select(f => f.Basename).FirstOrDefault() }).ToListAsync(ct))
            .ToDictionary(g => g.Id, g => !string.IsNullOrWhiteSpace(g.Title) ? g.Title : g.Name ?? $"Gallery {g.Id}");

    // ── After an edit ───────────────────────────────────────────────────

    private Task Edited(ConcurrentDictionary<int, byte> queue, int id)
    {
        if (id <= 0)
            return Task.CompletedTask;
        queue[id] = 0;
        if (Interlocked.Exchange(ref _flushScheduled, 1) == 0)
            _ = Task.Run(FlushEditedAsync);
        return Task.CompletedTask;
    }

    private async Task FlushEditedAsync()
    {
        try
        {
            // Identifying a library edits one video after another: wait until no more come in, for at most five minutes.
            for (var (before, waited) = (-1, TimeSpan.Zero); before != _editedVideos.Count + _newGalleries.Count && waited < TimeSpan.FromMinutes(5); waited += AutoDelay)
            {
                before = _editedVideos.Count + _newGalleries.Count;
                await Task.Delay(AutoDelay);
            }
            Interlocked.Exchange(ref _flushScheduled, 0);
            var videoIds = Take(_editedVideos);
            var galleryIds = Take(_newGalleries);
            var options = await LoadOptionsAsync(CancellationToken.None);
            if (options.AutoVideos && videoIds.Count > 0)
            {
                var due = new List<int>();
                await InSystemScopeAsync(async services =>
                {
                    foreach (var chunk in videoIds.Chunk(2000))
                        foreach (var v in await Lookups(services.GetRequiredService<DbContext>(), all: true).Where(v => chunk.Contains(v.Id)).Select(v => new
                                 {
                                     v.Id,
                                     RemoteIds = v.RemoteIds.OrderBy(r => r.RemoteId).Select(r => r.RemoteId).ToList(),
                                     SiteUrls = v.Urls.Where(u => u.Url.StartsWith(Site.ScenePrefix)).Select(u => u.Url).ToList(),
                                     Gallery = v.VideoTags.Any(t => t.Tag!.Name == ControlTags.AutoGallery),
                                 }).AsSplitQuery().ToListAsync())
                        {
                            var ids = $"{string.Join(',', v.RemoteIds)}|{string.Join(',', v.SiteUrls)}|{v.Gallery}";
                            if (_lookedUp.TryGetValue(v.Id, out var last) && last == ids)
                                continue;
                            _lookedUp[v.Id] = ids;
                            due.Add(v.Id);
                        }
                });
                await StartVideosAsync(CovePrincipal.System(), due, all: true, automatic: true, CancellationToken.None);
            }
            if (options.AutoGalleries && galleryIds.Count > 0)
                await StartGalleriesAsync(CovePrincipal.System(), galleryIds, CancellationToken.None);
        }
        catch (Exception ex)
        {
            Interlocked.Exchange(ref _flushScheduled, 0);
            _log.LogWarning(ex, "Timestamp Trade could not look up what was just edited");
        }
    }

    private static List<int> Take(ConcurrentDictionary<int, byte> queue) => [.. queue.Keys.Where(id => queue.TryRemove(id, out _)).Order()];

    // ── Storage ─────────────────────────────────────────────────────────

    private async Task<Options> LoadOptionsAsync(CancellationToken ct) => (await ReadStoreAsync<Options>(OptionsKey, ct) ?? new Options()).Checked();

    /// <summary>A fingerprint of what was last sent for each video and gallery.</summary>
    private async Task<Dictionary<string, string>> LoadSentAsync(CancellationToken ct) => await ReadStoreAsync<Dictionary<string, string>>(SentKey, ct) ?? [];

    private async Task SaveSentAsync(string key, string print)
    {
        await _sentLock.WaitAsync();
        try
        {
            var sent = await LoadSentAsync(CancellationToken.None);
            sent[key] = print;
            await Store.SetAsync(SentKey, JsonSerializer.Serialize(sent, Json), CancellationToken.None);
        }
        finally
        {
            _sentLock.Release();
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
        var scopes = _scopes ?? throw new InvalidOperationException("Timestamp Trade was used before Cove initialized it.");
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
