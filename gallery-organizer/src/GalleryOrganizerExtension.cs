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

namespace GalleryOrganizer;

/// <summary>The bulk action and the gallery page's button send the selected galleries, or the one shown.
/// <c>Apply</c> changes files even with Dry run turned on (the settings page sends it after a preview).
/// <c>ContinueRun</c> adds the moves to that earlier run of the settings page, so one Undo takes them all back.</summary>
public sealed record RunRequest(List<int>? EntityIds, List<int>? SelectedIds, bool? Apply, string? ContinueRun);

public sealed record PreviewRequest(int? Cursor, int? Limit, List<int>? Ids);

public sealed record SampleRequest(FolderOptions? Options);

/// <summary>
/// Gallery Organizer: for each gallery (by default only organized ones), copies the gallery's performers, tags,
/// studio and other details to its images, then moves its image files (or its zip) into a folder named by a
/// template such as <c>$studio/$gallery</c>, keeping every file name. A button on gallery pages, a bulk action
/// on selected galleries, and a settings page with a preview of every matching gallery and Undo.
/// </summary>
public sealed class GalleryOrganizerExtension : FullExtensionBase
{
    private const string SettingsTab = "gallery-organizer";
    private const int MaxGalleries = 500;
    // The galleries list asks for bulk actions as "galleries" (Cove only singularizes videos and images).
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
        // Gallery pages have no slot for toolbar actions, so the button is a component in the hero's actions.
        .AddSlot("gallery-detail-actions", "GalleryOrganizerButton", order: 60)
        .AddAction("organize-selected-galleries", "Copy to images and move", "bulk", Galleries,
            icon: "folder-input", apiEndpoint: RouteBase + "/run", handlerName: null, order: 60, requiredPermission: Permissions.FilesWrite)
        .AddSettingsTab(SettingsTab, "Gallery Organizer", SettingsTabLayout.Page, order: 291, icon: "folder-input", parentTabKey: "library",
            description: "Copy each gallery's details to its images and move the images into a folder named after the gallery.",
            searchKeywords: ["gallery", "folder", "move", "organize", "copy", "metadata", "performers", "tags", "studio", "images", "template"])
        .AddSettingsSection(SettingsTab, "Gallery Organizer", "GalleryOrganizerPage", id: "gallery-organizer-page")
        .Build();

    /// <summary>Cove's library folders that hold images, in stored form (forward slashes).</summary>
    private IReadOnlyList<string> LibraryRoots()
        => (_config?.CovePaths ?? [])
            .Where(p => !p.ExcludeImage && !string.IsNullOrWhiteSpace(p.Path))
            .Select(p => PathText.Normalize(p.Path))
            .Distinct(PathText.Comparer)
            .ToList();

    private string? CheckOptions(GalleryOptions all)
    {
        if (!all.MoveToFolders)
            return null;
        var options = all.Folders;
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

    /// <summary>The galleries the preview and the settings page work on: those with images, and only
    /// organized ones when that is turned on.</summary>
    private static IQueryable<Gallery> InScope(DbContext db, GalleryOptions options)
    {
        var query = db.Set<Gallery>().AsNoTracking().Where(g => g.ImageCount > 0 || g.Files.Any());
        return options.OnlyOrganizedGalleries ? query.Where(g => g.Organized) : query;
    }

    public override void MapEndpoints(IEndpointRouteBuilder endpoints)
    {
        endpoints.MapGet(RouteBase + "/options", async (CancellationToken ct) => Results.Json(await LoadOptionsAsync(ct), GalleryOptions.Json))
            .RequireCovePermission(Permissions.GalleriesRead)
            .WithName("GalleryOrganizerGetOptions");

        endpoints.MapPut(RouteBase + "/options", async (HttpRequest request, CancellationToken ct) =>
            {
                GalleryOptions? options;
                try
                {
                    options = await JsonSerializer.DeserializeAsync<GalleryOptions>(request.Body, GalleryOptions.Json, ct);
                }
                catch (JsonException ex)
                {
                    return Results.BadRequest(new { error = ex.Message });
                }
                if (options is null)
                    return Results.BadRequest(new { error = "Send the settings as JSON." });
                options.Normalized();
                options.Folders.Under = PathText.Normalize(options.Folders.Under);
                if (CheckOptions(options) is { } error)
                    return Results.BadRequest(new { error });
                await Store.SetAsync(GalleryOptions.StoreKey, JsonSerializer.Serialize(options, GalleryOptions.Json), ct);
                return Results.Json(options, GalleryOptions.Json);
            })
            .RequireCovePermission(Permissions.ExtensionsConfigure)
            .WithName("GalleryOrganizerSaveOptions");

        endpoints.MapGet(RouteBase + "/info", () => Results.Json(new
            {
                libraries = LibraryRoots(),
                tokens = FolderTemplate.Tokens.Select(t => new { name = "$" + t.Name, help = t.Help }),
                cases = TokenCase.Options.Select(c => new { name = c.Name, label = c.Label, example = c.Example }),
            }, GalleryOptions.Json))
            .RequireCovePermission(Permissions.GalleriesRead)
            .WithName("GalleryOrganizerInfo");

        // The live sample under the template: what it gives for a few galleries, with the settings on screen.
        endpoints.MapPost(RouteBase + "/sample", async (SampleRequest body, DbContext db, CancellationToken ct) =>
            {
                var saved = await LoadOptionsAsync(ct);
                var options = body.Options ?? saved.Folders;
                options.TokenCase = TokenCase.Normalize(options.TokenCase);
                options.Separator ??= ", ";
                if (FolderTemplate.Validate(options.Template) is { } error)
                    return Results.Json(new { error, samples = Array.Empty<object>() }, GalleryOptions.Json);
                var ids = await db.Set<Gallery>().AsNoTracking()
                    .Where(g => g.ImageCount > 0 || g.Files.Any())
                    .OrderByDescending(g => g.Organized).ThenByDescending(g => g.UpdatedAt).Select(g => g.Id).Take(5).ToListAsync(ct);
                var mover = new Mover(db, options, LibraryRoots());
                var samples = new List<object>();
                foreach (var id in ids)
                    if (await mover.LoadAsync(id, ct) is { } source)
                    {
                        var plan = MovePlanner.Plan(source with { Organized = true }, options, LibraryRoots(), _ => false);
                        samples.Add(new { id, name = source.Values.Name, current = plan.CurrentFolder, folder = plan.TargetFolder ?? plan.RelativeFolder, problem = plan.Problem });
                    }
                return Results.Json(new { error = (string?)null, samples }, GalleryOptions.Json);
            })
            .RequireCovePermission(Permissions.GalleriesRead)
            .WithName("GalleryOrganizerSample");

        // A dry run over every gallery in scope, a page at a time, with the saved settings. Every page
        // carries the totals, so the settings page can show how many galleries matched and its progress.
        endpoints.MapPost(RouteBase + "/preview", async (PreviewRequest body, DbContext db, CancellationToken ct) =>
            {
                var options = await LoadOptionsAsync(ct);
                var limit = Math.Clamp(body.Limit ?? 50, 1, 200);
                var query = body.Ids is { Count: > 0 } only
                    ? db.Set<Gallery>().AsNoTracking().Where(g => only.Contains(g.Id))
                    : InScope(db, options);
                var total = await query.CountAsync(ct);
                var libraryTotal = await db.Set<Gallery>().CountAsync(ct);
                var ids = await query.Where(g => g.Id > (body.Cursor ?? 0)).OrderBy(g => g.Id)
                    .Select(g => g.Id).Take(limit + 1).ToListAsync(ct);
                var next = ids.Count > limit ? ids[limit - 1] : (int?)null;
                var runner = new Runner(db, options, LibraryRoots());
                var runs = new List<GalleryRun>();
                foreach (var id in ids.Take(limit))
                    if (await runner.RunAsync(id, dryRun: true, ct) is { } run)
                        runs.Add(run);
                return Results.Json(new { total, libraryTotal, galleries = runs.Select(View), nextCursor = next }, GalleryOptions.Json);
            })
            .RequireCovePermission(Permissions.GalleriesRead)
            .WithName("GalleryOrganizerPreview");

        endpoints.MapPost(RouteBase + "/run", async (RunRequest body, DbContext db, ICurrentPrincipalAccessor principal, CancellationToken ct) =>
            {
                if (principal.Current is { } current
                    && !(current.Has(Permissions.GalleriesRead) && current.Has(Permissions.GalleriesWrite) && current.Has(Permissions.ImagesWrite)))
                    return Results.StatusCode(StatusCodes.Status403Forbidden);
                var ids = (body.EntityIds ?? body.SelectedIds ?? []).Distinct().ToList();
                if (ids.Count == 0)
                    return Results.BadRequest(new { error = "Pick a gallery first." });
                if (ids.Count > MaxGalleries)
                    return Results.BadRequest(new { error = $"Select at most {MaxGalleries} galleries at a time." });

                var options = await LoadOptionsAsync(ct);
                if (CheckOptions(options) is { } error)
                    return Results.BadRequest(new { error = error + " Fix it under Settings → Extensions → Gallery Organizer." });
                var dryRun = options.DryRun && body.Apply != true;
                if (!await _running.WaitAsync(0, ct))
                    return Results.Conflict(new { error = "Gallery Organizer is already changing files. Try again when it's done." });
                try
                {
                    var runner = new Runner(db, options, LibraryRoots());
                    var runs = new List<GalleryRun>();
                    foreach (var id in ids)
                        if (await runner.RunAsync(id, dryRun, ct) is { } run)
                            runs.Add(run);
                    var journal = runner.Mover.Journal;
                    string? runId = null;
                    if (!dryRun && journal.Moves.Count + journal.Links.Count > 0)
                    {
                        var saved = JournalStore.Parse(await Store.GetAsync(JournalStore.StoreKey, ct));
                        JournalStore.Add(saved, journal, body.ContinueRun);
                        runId = saved[^1].Id;
                        await Store.SetAsync(JournalStore.StoreKey, JournalStore.Serialize(saved), ct);
                    }
                    if (!dryRun)
                        Announce(runner);
                    return Results.Json(new
                    {
                        message = Summary.Describe(runs, options, dryRun),
                        dryRun,
                        runId = runId ?? body.ContinueRun,
                        galleries = runs.Select(View),
                    }, GalleryOptions.Json);
                }
                finally
                {
                    _running.Release();
                }
            })
            .RequireCovePermission(Permissions.FilesWrite)
            .WithName("GalleryOrganizerRun");

        endpoints.MapGet(RouteBase + "/runs", async (CancellationToken ct) =>
            {
                var runs = JournalStore.Parse(await Store.GetAsync(JournalStore.StoreKey, ct));
                return Results.Json(Enumerable.Reverse(runs).Select(r => new { r.At, r.Galleries, files = r.Moves.Count }), GalleryOptions.Json);
            })
            .RequireCovePermission(Permissions.GalleriesRead)
            .WithName("GalleryOrganizerRuns");

        endpoints.MapPost(RouteBase + "/undo", async (DbContext db, CancellationToken ct) =>
            {
                if (!await _running.WaitAsync(0, ct))
                    return Results.Conflict(new { error = "Gallery Organizer is already changing files. Try again when it's done." });
                try
                {
                    var runs = JournalStore.Parse(await Store.GetAsync(JournalStore.StoreKey, ct));
                    if (runs.Count == 0)
                        return Results.BadRequest(new { error = "There is nothing to undo." });
                    var run = runs[^1];
                    var mover = new Mover(db, (await LoadOptionsAsync(ct)).Folders, LibraryRoots());
                    var (moved, problems) = await mover.UndoAsync(run, ct);
                    runs.RemoveAt(runs.Count - 1);
                    await Store.SetAsync(JournalStore.StoreKey, JournalStore.Serialize(runs), ct);
                    Announce(mover, []);
                    var message = $"Moved {moved} of {run.Moves.Count} files back.";
                    if (problems.Count > 0)
                        message += $" {problems.Count} couldn't be moved back: " + string.Join("; ", problems.Take(5)) + (problems.Count > 5 ? "; …" : ".");
                    return Results.Json(new { message, moved, problems }, GalleryOptions.Json);
                }
                finally
                {
                    _running.Release();
                }
            })
            .RequireCovePermission(Permissions.FilesWrite)
            .WithName("GalleryOrganizerUndo");
    }

    private static object View(GalleryRun run) => new
    {
        id = run.GalleryId,
        name = run.Name,
        skippedUnorganized = run.SkippedUnorganized,
        copy = run.Copy is not { } copy ? null : new { images = copy.Images, updated = copy.Updated, fields = copy.Fields },
        move = run.Move is not { } plan ? null : View(plan),
    };

    private static object View(GalleryPlan plan) => new
    {
        problem = plan.Problem,
        missing = plan.MissingTokens,
        currentFolder = plan.CurrentFolder,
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

    private async Task<GalleryOptions> LoadOptionsAsync(CancellationToken ct)
        => GalleryOptions.Parse(await Store.GetAsync(GalleryOptions.StoreKey, ct));

    /// <summary>Tells the rest of Cove (lists, caches, other extensions) which images and galleries changed.</summary>
    private void Announce(Runner runner) => Announce(runner.Mover, runner.CopiedImages);

    private void Announce(Mover mover, IEnumerable<int> copiedImages)
    {
        if (_events is null)
            return;
        foreach (var id in mover.ChangedImages.Concat(copiedImages).Distinct())
            _events.Publish(new EntityEvent(EventType.ImageUpdated, "Image", id));
        foreach (var id in mover.ChangedGalleries)
            _events.Publish(new EntityEvent(EventType.GalleryUpdated, "Gallery", id));
    }
}
