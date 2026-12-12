using System.Text.Json;
using Cove.Core.Auth;
using Cove.Core.Entities;
using Cove.Core.Events;
using Cove.Plugins;
using Cove.Sdk;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using CoveConfiguration = Cove.Core.Interfaces.CoveConfiguration;

namespace GalleryFolders;

/// <summary>The bulk action and the gallery page's button send the selected galleries, or the one shown.
/// <c>Apply</c> moves even with Dry run turned on (the settings page sends it after a preview).</summary>
public sealed record MoveRequest(List<int>? EntityIds, List<int>? SelectedIds, bool? Apply);

public sealed record PreviewRequest(int? Cursor, int? Limit, List<int>? Ids);

public sealed record SampleRequest(FolderOptions? Options);

/// <summary>
/// Gallery Folders: moves each gallery's images (or its zip) into a folder named by a template such as
/// <c>$studio/$gallery</c>, keeping every file name. A button on gallery pages, a bulk action on selected
/// galleries, and a settings page with a preview of every gallery and Undo.
/// </summary>
public sealed class GalleryFoldersExtension : FullExtensionBase
{
    private const string SettingsTab = "gallery-folders";
    private const int MaxGalleries = 500;
    private static readonly string[] Galleries = ["gallery", "galleries"];

    private IEventBus? _events;
    private CoveConfiguration? _config;
    private readonly SemaphoreSlim _running = new(1, 1);

    private string RouteBase => "/api/extensions/" + Id;

    public override Task InitializeAsync(IServiceProvider services, CancellationToken ct = default)
    {
        _events = services.GetService<IEventBus>();
        _config = services.GetService<CoveConfiguration>();
        return base.InitializeAsync(services, ct);
    }

    public override UIManifest GetUIManifest() => ManifestBuilder()
        .AddSlot("gallery-detail-actions", "GalleryFoldersButton", order: 61)
        .AddAction("move-selected-to-folders", "Move to gallery folders", "bulk", Galleries,
            icon: "folder-input", apiEndpoint: RouteBase + "/move", handlerName: null, order: 61, requiredPermission: Permissions.FilesWrite)
        .AddSettingsTab(SettingsTab, "Gallery Folders", SettingsTabLayout.Page, order: 292, icon: "folder-input",
            description: "Move each gallery's images into a folder named after the gallery.",
            searchKeywords: ["gallery", "folder", "move", "organize", "rename", "images", "template"])
        .AddSettingsSection(SettingsTab, "Gallery Folders", "GalleryFoldersPage", id: "gallery-folders-page")
        .Build();

    /// <summary>Cove's library folders that hold images, in stored form (forward slashes).</summary>
    private IReadOnlyList<string> LibraryRoots()
        => (_config?.CovePaths ?? [])
            .Where(p => !p.ExcludeImage && !string.IsNullOrWhiteSpace(p.Path))
            .Select(p => PathText.Normalize(p.Path))
            .Distinct(PathText.Comparer)
            .ToList();

    private string? CheckOptions(FolderOptions options)
    {
        if (FolderTemplate.Validate(options.Template) is { } error)
            return error;
        var under = PathText.Normalize(options.Under);
        if (under.Length > 0 && !LibraryRoots().Contains(under, PathText.Comparer))
            return $"{options.Under} is not one of Cove's library folders.";
        if (options.PerformerLimit < 0 || options.TagLimit < 0 || options.KeepFolders < 0)
            return "The numbers can't be negative.";
        if (options.KeepFolders > 10)
            return "Keep at most 10 folders.";
        return null;
    }

    public override void MapEndpoints(IEndpointRouteBuilder endpoints)
    {
        endpoints.MapGet(RouteBase + "/options", async (CancellationToken ct) => Results.Json(await LoadOptionsAsync(ct), FolderOptions.Json))
            .RequireCovePermission(Permissions.GalleriesRead)
            .WithName("GalleryFoldersGetOptions");

        endpoints.MapPut(RouteBase + "/options", async (HttpRequest request, CancellationToken ct) =>
            {
                FolderOptions? options;
                try
                {
                    options = await JsonSerializer.DeserializeAsync<FolderOptions>(request.Body, FolderOptions.Json, ct);
                }
                catch (JsonException ex)
                {
                    return Results.BadRequest(new { error = ex.Message });
                }
                if (options is null)
                    return Results.BadRequest(new { error = "Send the settings as JSON." });
                options.Under = PathText.Normalize(options.Under);
                if (CheckOptions(options) is { } error)
                    return Results.BadRequest(new { error });
                await Store.SetAsync(FolderOptions.StoreKey, JsonSerializer.Serialize(options, FolderOptions.Json), ct);
                return Results.Json(options, FolderOptions.Json);
            })
            .RequireCovePermission(Permissions.ExtensionsConfigure)
            .WithName("GalleryFoldersSaveOptions");

        endpoints.MapGet(RouteBase + "/info", () => Results.Json(new
            {
                libraries = LibraryRoots(),
                tokens = FolderTemplate.Tokens.Select(t => new { name = "$" + t.Name, help = t.Help }),
            }, FolderOptions.Json))
            .RequireCovePermission(Permissions.GalleriesRead)
            .WithName("GalleryFoldersInfo");

        // The live preview under the template: what it gives for a few galleries, with the settings on screen.
        endpoints.MapPost(RouteBase + "/sample", async (SampleRequest body, DbContext db, CancellationToken ct) =>
            {
                var options = body.Options ?? await LoadOptionsAsync(ct);
                if (FolderTemplate.Validate(options.Template) is { } error)
                    return Results.Json(new { error, samples = Array.Empty<object>() }, FolderOptions.Json);
                var ids = await db.Set<Gallery>().AsNoTracking()
                    .Where(g => g.ImageCount > 0 || g.Files.Any())
                    .OrderByDescending(g => g.UpdatedAt).Select(g => g.Id).Take(5).ToListAsync(ct);
                var mover = new Mover(db, options, LibraryRoots());
                var samples = new List<object>();
                foreach (var id in ids)
                    if (await mover.LoadAsync(id, ct) is { } source)
                    {
                        var plan = MovePlanner.Plan(source with { Organized = true }, options, LibraryRoots(), _ => false);
                        samples.Add(new { id, name = source.Values.Name, folder = plan.TargetFolder ?? plan.RelativeFolder, problem = plan.Problem });
                    }
                return Results.Json(new { error = (string?)null, samples }, FolderOptions.Json);
            })
            .RequireCovePermission(Permissions.GalleriesRead)
            .WithName("GalleryFoldersSample");

        // A dry run over every gallery, a page at a time, with the saved settings.
        endpoints.MapPost(RouteBase + "/preview", async (PreviewRequest body, DbContext db, CancellationToken ct) =>
            {
                var options = await LoadOptionsAsync(ct);
                var limit = Math.Clamp(body.Limit ?? 25, 1, 100);
                var query = db.Set<Gallery>().AsNoTracking().AsQueryable();
                if (body.Ids is { Count: > 0 } only)
                    query = query.Where(g => only.Contains(g.Id));
                var ids = await query.Where(g => g.Id > (body.Cursor ?? 0)).OrderBy(g => g.Id)
                    .Select(g => g.Id).Take(limit + 1).ToListAsync(ct);
                var next = ids.Count > limit ? ids[limit - 1] : (int?)null;
                var mover = new Mover(db, options, LibraryRoots());
                var plans = new List<GalleryPlan>();
                foreach (var id in ids.Take(limit))
                    if (await mover.RunAsync(id, dryRun: true, ct) is { } plan)
                        plans.Add(plan);
                return Results.Json(new { galleries = plans.Select(View), nextCursor = next }, FolderOptions.Json);
            })
            .RequireCovePermission(Permissions.GalleriesRead)
            .WithName("GalleryFoldersPreview");

        endpoints.MapPost(RouteBase + "/move", async (MoveRequest body, DbContext db, ICurrentPrincipalAccessor principal, CancellationToken ct) =>
            {
                if (principal.Current is { } current && !(current.Has(Permissions.GalleriesWrite) && current.Has(Permissions.ImagesWrite)))
                    return Results.StatusCode(StatusCodes.Status403Forbidden);
                var ids = (body.EntityIds ?? body.SelectedIds ?? []).Distinct().ToList();
                if (ids.Count == 0)
                    return Results.BadRequest(new { error = "Pick a gallery first." });
                if (ids.Count > MaxGalleries)
                    return Results.BadRequest(new { error = $"Select at most {MaxGalleries} galleries at a time." });

                var options = await LoadOptionsAsync(ct);
                if (CheckOptions(options) is { } error)
                    return Results.BadRequest(new { error = error + " Fix it under Settings → Extensions → Gallery Folders." });
                var dryRun = options.DryRun && body.Apply != true;
                if (!await _running.WaitAsync(0, ct))
                    return Results.Conflict(new { error = "Gallery Folders is already moving files. Try again when it's done." });
                try
                {
                    var mover = new Mover(db, options, LibraryRoots());
                    var plans = new List<GalleryPlan>();
                    foreach (var id in ids)
                        if (await mover.RunAsync(id, dryRun, ct) is { } plan)
                            plans.Add(plan);
                    if (!dryRun && mover.Journal.Moves.Count + mover.Journal.Links.Count > 0)
                    {
                        var runs = JournalStore.Parse(await Store.GetAsync(JournalStore.StoreKey, ct));
                        runs.Add(mover.Journal);
                        await Store.SetAsync(JournalStore.StoreKey, JournalStore.Serialize(runs), ct);
                        Announce(mover);
                    }
                    return Results.Json(new { message = Summary.Describe(plans, dryRun), dryRun, galleries = plans.Select(View) }, FolderOptions.Json);
                }
                finally
                {
                    _running.Release();
                }
            })
            .RequireCovePermission(Permissions.FilesWrite)
            .WithName("GalleryFoldersMove");

        endpoints.MapGet(RouteBase + "/runs", async (CancellationToken ct) =>
            {
                var runs = JournalStore.Parse(await Store.GetAsync(JournalStore.StoreKey, ct));
                return Results.Json(Enumerable.Reverse(runs).Select(r => new { r.At, r.Galleries, files = r.Moves.Count }), FolderOptions.Json);
            })
            .RequireCovePermission(Permissions.GalleriesRead)
            .WithName("GalleryFoldersRuns");

        endpoints.MapPost(RouteBase + "/undo", async (DbContext db, CancellationToken ct) =>
            {
                if (!await _running.WaitAsync(0, ct))
                    return Results.Conflict(new { error = "Gallery Folders is already moving files. Try again when it's done." });
                try
                {
                    var runs = JournalStore.Parse(await Store.GetAsync(JournalStore.StoreKey, ct));
                    if (runs.Count == 0)
                        return Results.BadRequest(new { error = "There is nothing to undo." });
                    var run = runs[^1];
                    var mover = new Mover(db, await LoadOptionsAsync(ct), LibraryRoots());
                    var (moved, problems) = await mover.UndoAsync(run, ct);
                    runs.RemoveAt(runs.Count - 1);
                    await Store.SetAsync(JournalStore.StoreKey, JournalStore.Serialize(runs), ct);
                    Announce(mover);
                    var message = $"Moved {moved} of {run.Moves.Count} files back.";
                    if (problems.Count > 0)
                        message += $" {problems.Count} couldn't be moved back: " + string.Join("; ", problems.Take(5)) + (problems.Count > 5 ? "; …" : ".");
                    return Results.Json(new { message, moved, problems }, FolderOptions.Json);
                }
                finally
                {
                    _running.Release();
                }
            })
            .RequireCovePermission(Permissions.FilesWrite)
            .WithName("GalleryFoldersUndo");
    }

    private static object View(GalleryPlan plan) => new
    {
        id = plan.GalleryId,
        name = plan.Name,
        problem = plan.Problem,
        missing = plan.MissingTokens,
        folder = plan.TargetFolder,
        relativeFolder = plan.RelativeFolder,
        moves = plan.Moved,
        zip = plan.Moves.Any(m => m.IsZip),
        alreadyThere = plan.AlreadyThere,
        // A few examples are enough for the preview; the counts cover the rest.
        examples = plan.Moves.Take(3).Select(m => new { from = m.From, to = m.To }),
        skipped = plan.Skipped.Take(20).Select(s => new { path = s.Path, reason = s.Reason }),
        skippedCount = plan.Skipped.Count,
    };

    private async Task<FolderOptions> LoadOptionsAsync(CancellationToken ct)
        => FolderOptions.Parse(await Store.GetAsync(FolderOptions.StoreKey, ct));

    /// <summary>Tells the rest of Cove (lists, caches, other extensions) which images and galleries changed.</summary>
    private void Announce(Mover mover)
    {
        if (_events is null)
            return;
        foreach (var id in mover.ChangedImages)
            _events.Publish(new EntityEvent(EventType.ImageUpdated, "Image", id));
        foreach (var id in mover.ChangedGalleries)
            _events.Publish(new EntityEvent(EventType.GalleryUpdated, "Gallery", id));
    }
}
