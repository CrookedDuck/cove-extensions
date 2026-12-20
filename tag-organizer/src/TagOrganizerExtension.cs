using System.Text.Json;
using System.Text.Json.Nodes;
using Cove.Core.Auth;
using Cove.Plugins;
using Cove.Sdk;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using CoveConfiguration = Cove.Core.Interfaces.CoveConfiguration;

namespace TagOrganizer;

public sealed record ScanRequest(bool? RefreshStash);
public sealed record SnapshotRequest(List<int>? Ids);
public sealed record TraitRequest(int TagId, string? Target);

/// <summary>
/// Tag Organizer: a settings page that sorts the library's tags into groups (Acts, Positions, Location…).
/// The server reads the tags, fetches StashDB's categories, makes a suggestion for every tag and keeps the
/// plan and the history of runs. The page applies the plan through Cove's own tag API, so Cove's rules
/// apply (name checks, saved filters rewritten on merge), and saves each run here for Undo.
/// </summary>
public sealed class TagOrganizerExtension : FullExtensionBase
{
    private const string SettingsTab = "tag-organizer";
    private static readonly TimeSpan StashMaxAge = TimeSpan.FromDays(1);
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(60) };

    private CoveConfiguration? _config;
    private ILogger _log = NullLogger.Instance;
    private readonly SemaphoreSlim _scanning = new(1, 1);

    private string RouteBase => "/api/extensions/" + Id;

    public override Task InitializeAsync(IServiceProvider services, CancellationToken ct = default)
    {
        _config = services.GetService<CoveConfiguration>();
        _log = services.GetService<ILoggerFactory>()?.CreateLogger("TagOrganizer") ?? NullLogger.Instance;
        return base.InitializeAsync(services, ct);
    }

    public override UIManifest GetUIManifest() => ManifestBuilder()
        .AddSettingsTab(SettingsTab, "Tag Organizer", SettingsTabLayout.Page, order: 292, icon: "tags", parentTabKey: "data-sources",
            description: "Sort your tags into groups such as Acts, Positions and Location, merge spellings, and move performer traits to performers.",
            searchKeywords: ["tags", "tag groups", "organize", "merge", "aliases", "stashdb", "categories", "parents", "hierarchy"])
        .AddSettingsSection(SettingsTab, "Tag Organizer", "TagOrganizerPage", id: "tag-organizer-page")
        .Build();

    /// <summary>The StashDB server set up under Cove's metadata servers, if any.</summary>
    private (string Endpoint, string ApiKey)? StashServer()
    {
        var server = _config?.Scraping?.MetadataServers?.FirstOrDefault(s => StashDbClient.IsStashDb(s.Endpoint) && !string.IsNullOrWhiteSpace(s.ApiKey));
        return server is null ? null : (server.Endpoint, server.ApiKey);
    }

    public override void MapEndpoints(IEndpointRouteBuilder endpoints)
    {
        // Everything the page shows: the plan, the last scan, fresh suggestions for it, and StashDB's state.
        endpoints.MapGet(RouteBase + "/state", async (CancellationToken ct) =>
            {
                var plan = await LoadPlanAsync(ct);
                var scan = await LoadAsync<ScanResult>(ScanResult.StoreKey, ct);
                var stash = await LoadAsync<StashCache>(StashCache.StoreKey, ct);
                return Results.Json(State(plan, scan, stash), Json.Options);
            })
            .RequireCovePermission(Permissions.TagsRead)
            .WithName("TagOrganizerState");

        endpoints.MapPut(RouteBase + "/plan", async (HttpRequest request, CancellationToken ct) =>
            {
                Plan? plan;
                try
                {
                    plan = await JsonSerializer.DeserializeAsync<Plan>(request.Body, Json.Options, ct);
                }
                catch (JsonException ex)
                {
                    return Results.BadRequest(new { error = ex.Message });
                }
                if (plan is null)
                    return Results.BadRequest(new { error = "Send the plan as JSON." });
                plan = Plan.Parse(JsonSerializer.Serialize(plan, Json.Options));
                if (plan.Check() is { } error)
                    return Results.BadRequest(new { error });
                await Store.SetAsync(Plan.StoreKey, JsonSerializer.Serialize(plan, Json.Options), ct);
                var scan = await LoadAsync<ScanResult>(ScanResult.StoreKey, ct);
                var stash = await LoadAsync<StashCache>(StashCache.StoreKey, ct);
                return Results.Json(new { plan, suggestions = scan is null ? null : Suggester.SuggestAll(scan.Tags, plan, stash) }, Json.Options);
            })
            .RequireCovePermission(Permissions.TagsWrite)
            .WithName("TagOrganizerSavePlan");

        // Reads every tag again. StashDB is fetched when it is set up and the copy is older than a day
        // (or on request); if StashDB can't be reached the scan still runs, without categories.
        endpoints.MapPost(RouteBase + "/scan", async (ScanRequest body, DbContext db, CancellationToken ct) =>
            {
                if (!await _scanning.WaitAsync(0, ct))
                    return Results.Conflict(new { error = "A scan is already running." });
                try
                {
                    var stash = await LoadAsync<StashCache>(StashCache.StoreKey, ct);
                    string? stashProblem = null;
                    if (StashServer() is { } server)
                    {
                        if (stash is null || body.RefreshStash == true || DateTime.UtcNow - stash.FetchedAt > StashMaxAge || stash.Endpoint != server.Endpoint)
                        {
                            try
                            {
                                stash = await new StashDbClient(Http, server.Endpoint, server.ApiKey).FetchAsync(ct);
                                await Store.SetAsync(StashCache.StoreKey, JsonSerializer.Serialize(stash, Json.Options), ct);
                            }
                            catch (Exception ex) when (ex is HttpRequestException or StashDbException or TaskCanceledException or JsonException or KeyNotFoundException or InvalidOperationException)
                            {
                                _log.LogWarning(ex, "Tag Organizer could not read StashDB");
                                stashProblem = ex is StashDbException ? ex.Message : "StashDB could not be reached: " + ex.Message;
                            }
                        }
                    }
                    else
                    {
                        stashProblem = "No StashDB server with an API key is set up under Settings → Metadata servers, so StashDB categories are left out.";
                    }

                    var rows = await Scanner.ScanAsync(db, stash, ct);
                    var scan = new ScanResult { ScannedAt = DateTime.UtcNow, Tags = rows, StashProblem = stashProblem };
                    await Store.SetAsync(ScanResult.StoreKey, JsonSerializer.Serialize(scan, Json.Options), ct);

                    // Decisions for tags that no longer exist are dropped.
                    var plan = await LoadPlanAsync(ct);
                    var ids = rows.Select(r => r.Id).ToHashSet();
                    if (plan.Decisions.Keys.Any(id => !ids.Contains(id)))
                    {
                        plan.Decisions = plan.Decisions.Where(d => ids.Contains(d.Key)).ToDictionary();
                        await Store.SetAsync(Plan.StoreKey, JsonSerializer.Serialize(plan, Json.Options), ct);
                    }
                    return Results.Json(State(plan, scan, stash), Json.Options);
                }
                finally
                {
                    _scanning.Release();
                }
            })
            .RequireCovePermission(Permissions.TagsRead)
            .WithName("TagOrganizerScan");

        // What a merge or delete takes away, saved by the page in the run before it merges or deletes.
        endpoints.MapPost(RouteBase + "/snapshot", async (SnapshotRequest body, DbContext db, CancellationToken ct) =>
            {
                var ids = (body.Ids ?? []).Where(id => id > 0).Distinct().Take(500).ToList();
                return Results.Json(new { tags = await Snapshots.TakeAsync(db, ids, ct) }, Json.Options);
            })
            .RequireCovePermission(Permissions.TagsRead, Permissions.VideosRead)
            .WithName("TagOrganizerSnapshot");

        // The video segments a split re-tags: those whose main or extra tags include one of the tags.
        endpoints.MapPost(RouteBase + "/segments", async (SnapshotRequest body, DbContext db, CancellationToken ct) =>
            {
                var ids = (body.Ids ?? []).Where(id => id > 0).Distinct().Take(500).ToList();
                return Results.Json(new { segments = await SegmentCopies.TakeAsync(db, ids, ct) }, Json.Options);
            })
            .RequireCovePermission(Permissions.TagsRead, Permissions.SegmentsRead)
            .WithName("TagOrganizerSegments");

        endpoints.MapPost(RouteBase + "/traits", async (TraitRequest body, DbContext db, CancellationToken ct) =>
            {
                var target = Traits.Targets.Contains(body.Target) ? body.Target! : "one-female";
                return Results.Json(await Traits.PlanAsync(db, body.TagId, target, ct), Json.Options);
            })
            .RequireCovePermission(Permissions.TagsRead, Permissions.VideosRead, Permissions.PerformersRead)
            .WithName("TagOrganizerTraits");

        endpoints.MapGet(RouteBase + "/runs", async (CancellationToken ct) =>
                Results.Content(RunStore.Parse(await Store.GetAsync(RunStore.StoreKey, ct)).ToJsonString(), "application/json"))
            .RequireCovePermission(Permissions.TagsRead)
            .WithName("TagOrganizerRuns");

        endpoints.MapPut(RouteBase + "/runs", async (HttpRequest request, CancellationToken ct) =>
            {
                JsonObject? run;
                try
                {
                    run = await JsonNode.ParseAsync(request.Body, cancellationToken: ct) as JsonObject;
                }
                catch (JsonException ex)
                {
                    return Results.BadRequest(new { error = ex.Message });
                }
                if (run?["id"] is null)
                    return Results.BadRequest(new { error = "A run needs an id." });
                var runs = RunStore.Save(RunStore.Parse(await Store.GetAsync(RunStore.StoreKey, ct)), run);
                await Store.SetAsync(RunStore.StoreKey, runs.ToJsonString(), ct);
                return Results.Json(new { saved = runs.Count }, Json.Options);
            })
            .RequireCovePermission(Permissions.TagsWrite)
            .WithName("TagOrganizerSaveRun");
    }

    private object State(Plan plan, ScanResult? scan, StashCache? stash)
    {
        var stashByCategory = stash?.Tags.Where(t => t.Category is { Length: > 0 }).ToLookup(t => t.Category!, t => t.Name, StringComparer.OrdinalIgnoreCase);
        return StateOf(plan, scan, stash, stashByCategory);
    }

    private object StateOf(Plan plan, ScanResult? scan, StashCache? stash, ILookup<string, string>? stashByCategory) => new
    {
        plan,
        scan = scan is null ? null : new { scan.ScannedAt, scan.StashProblem, tags = scan.Tags },
        // By stage: merge (merges and StashDB names), split, group.
        suggestions = scan is null ? null : Suggester.SuggestAll(scan.Tags, plan, stash),
        stash = new
        {
            configured = StashServer() is not null,
            fetchedAt = stash?.FetchedAt,
            tags = stash?.Tags.Count ?? 0,
            categories = (stash?.Categories ?? []).OrderBy(c => c.Name, StringComparer.OrdinalIgnoreCase)
                .Select(c => new
                {
                    c.Name, c.Group, suggested = Defaults.GroupForCategory(c, plan.Groups),
                    // The category's tag names, which also serve as keywords for the group it goes to.
                    tags = (stashByCategory?[c.Name] ?? []).Order(StringComparer.OrdinalIgnoreCase).ToList(),
                }),
        },
    };

    private async Task<Plan> LoadPlanAsync(CancellationToken ct) => Plan.Parse(await Store.GetAsync(Plan.StoreKey, ct));

    private async Task<T?> LoadAsync<T>(string key, CancellationToken ct) where T : class
    {
        var json = await Store.GetAsync(key, ct);
        if (string.IsNullOrWhiteSpace(json))
            return null;
        try
        {
            return JsonSerializer.Deserialize<T>(json, Json.Options);
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
