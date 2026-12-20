using System.Collections.Concurrent;
using System.Text.Json;
using Cove.Core.Auth;
using Cove.Core.Events;
using Cove.Plugins;
using Cove.Sdk;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace PathParser;

public sealed record PreviewRequest(string Kind, int? Cursor, int? Limit);
public sealed record ApplyRequest(string Kind, List<int> Ids);
public sealed record TestRequest(string Path, string? Kind, PathParserOptions? Options);
public sealed record ApplyResult(string Kind, int Updated, int Scanned, int? NextCursor);

/// <summary>
/// Path Parser: fills in the title, date, studio and performers of images and galleries from where
/// they sit below IMAGE_ROOT/performers/PERFORMER/…. A folder with a .noscan file is left alone,
/// together with everything below it.
/// </summary>
public sealed class PathParserExtension : FullExtensionBase
{
    private const string SettingsTab = "path-parser";
    private static readonly TimeSpan AutoDelay = TimeSpan.FromSeconds(3);

    private IServiceScopeFactory? _scopes;
    private IEventBus? _events;
    private ILogger _log = NullLogger.Instance;

    // Images and galleries a scan just added, applied in batches once the scan goes quiet.
    private readonly ConcurrentQueue<(ItemKind Kind, int Id)> _created = new();
    private int _flushScheduled;

    private string RouteBase => "/api/extensions/" + Id;

    public override Task InitializeAsync(IServiceProvider services, CancellationToken ct = default)
    {
        _scopes = services.GetRequiredService<IServiceScopeFactory>();
        _events = services.GetService<IEventBus>();
        _log = services.GetService<ILoggerFactory>()?.CreateLogger("PathParser") ?? NullLogger.Instance;
        return base.InitializeAsync(services, ct);
    }

    public override UIManifest GetUIManifest() => ManifestBuilder()
        .AddSettingsTab(SettingsTab, "Path Parser", SettingsTabLayout.Page, order: 290, icon: "folder-tree", parentTabKey: "data-sources",
            description: "Fill in image and gallery titles, dates, studios and performers from their folders.",
            searchKeywords: ["path", "folder", "filename", "parser", "title", "performer", "gallery", "noscan"])
        .AddSettingsSection(SettingsTab, "Path Parser", "PathParserPage", id: "path-parser-page")
        .Build();

    // ── Jobs and events ─────────────────────────────────────────────────

    protected override void DefineJobs()
    {
        Job("apply-library", "Fill in images and galleries from their folders",
            RunLibraryJobAsync,
            description: "Reads every image and gallery below a performers folder and fills in what its path says.",
            supportsParameters: false,
            showInTaskList: true);
    }

    protected override void DefineEventHandlers()
    {
        OnCreated("image", (evt, _) => QueueCreated(ItemKind.Image, evt.EntityId));
        OnCreated("gallery", (evt, _) => QueueCreated(ItemKind.Gallery, evt.EntityId));
    }

    private Task QueueCreated(ItemKind kind, int id)
    {
        _created.Enqueue((kind, id));
        if (Interlocked.Exchange(ref _flushScheduled, 1) == 0)
            _ = Task.Run(FlushCreatedAsync);
        return Task.CompletedTask;
    }

    private async Task FlushCreatedAsync()
    {
        try
        {
            // Wait until no new item has arrived for a few seconds, so a scan is handled in batches.
            var seen = -1;
            while (seen != _created.Count)
            {
                seen = _created.Count;
                await Task.Delay(AutoDelay);
            }

            var batch = new List<(ItemKind Kind, int Id)>();
            while (_created.TryDequeue(out var item))
                batch.Add(item);

            var options = await LoadOptionsAsync(CancellationToken.None);
            if (!options.AutoOnScan || batch.Count == 0)
                return;

            await InSystemScopeAsync(async services =>
            {
                var planner = new Planner(services.GetRequiredService<DbContext>(), options);
                var updated = 0;
                foreach (var group in batch.GroupBy(item => item.Kind))
                {
                    if ((group.Key == ItemKind.Image && !options.Images) || (group.Key == ItemKind.Gallery && !options.Galleries))
                        continue;
                    foreach (var chunk in group.Select(item => item.Id).Distinct().Chunk(Planner.MaxPageSize))
                    {
                        var page = await planner.PlanIdsAsync(group.Key, chunk, CancellationToken.None);
                        var changed = await planner.ApplyAsync(group.Key, page.Rows, CancellationToken.None);
                        Announce(group.Key, changed);
                        updated += changed.Count;
                    }
                }
                if (updated > 0)
                    _log.LogInformation("Path Parser filled in {Count} new images and galleries", updated);
            });
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "Path Parser could not fill in newly scanned items");
        }
        finally
        {
            Volatile.Write(ref _flushScheduled, 0);
            if (!_created.IsEmpty && Interlocked.Exchange(ref _flushScheduled, 1) == 0)
                _ = Task.Run(FlushCreatedAsync);
        }
    }

    private async Task RunLibraryJobAsync(IReadOnlyDictionary<string, string>? _, IJobProgress progress, CancellationToken ct)
    {
        var options = await LoadOptionsAsync(ct);
        await InSystemScopeAsync(async services =>
        {
            var planner = new Planner(services.GetRequiredService<DbContext>(), options);
            var kinds = new List<ItemKind>();
            if (options.Images) kinds.Add(ItemKind.Image);
            if (options.Galleries) kinds.Add(ItemKind.Gallery);
            var updated = 0;
            for (var index = 0; index < kinds.Count; index++)
            {
                var kind = kinds[index];
                int? cursor = 0;
                var scanned = 0;
                while (cursor is { } after)
                {
                    ct.ThrowIfCancellationRequested();
                    var page = await planner.PlanPageAsync(kind, after, 200, ct);
                    var changed = await planner.ApplyAsync(kind, page.Rows, ct);
                    Announce(kind, changed);
                    updated += changed.Count;
                    scanned += page.Scanned;
                    cursor = page.NextCursor;
                    progress.Report(100.0 * index / kinds.Count,
                        $"{(kind == ItemKind.Image ? "Images" : "Galleries")}: {scanned} read, {updated} updated so far");
                }
            }
            progress.Report(100, $"{updated} images and galleries updated");
        });
    }

    // ── HTTP API ────────────────────────────────────────────────────────

    public override void MapEndpoints(IEndpointRouteBuilder endpoints)
    {
        endpoints.MapGet(RouteBase + "/options", async (CancellationToken ct) => Results.Json(await LoadOptionsAsync(ct), PathParserOptions.Json))
            .RequireCovePermission(PermissionMode.Any, Permissions.ImagesRead, Permissions.GalleriesRead)
            .WithName("PathParserGetOptions");

        endpoints.MapPut(RouteBase + "/options", async (HttpRequest request, CancellationToken ct) =>
            {
                PathParserOptions? options;
                try
                {
                    options = await JsonSerializer.DeserializeAsync<PathParserOptions>(request.Body, PathParserOptions.Json, ct);
                }
                catch (JsonException ex)
                {
                    return Results.BadRequest(new { error = ex.Message });
                }
                if (options is null)
                    return Results.BadRequest(new { error = "Send the settings as JSON." });
                options.Normalized();
                if (options.RuleError() is { } ruleError)
                    return Results.BadRequest(new { error = ruleError });
                await Store.SetAsync(PathParserOptions.StoreKey, JsonSerializer.Serialize(options, PathParserOptions.Json), ct);
                return Results.Json(options, PathParserOptions.Json);
            })
            .RequireCovePermission(Permissions.ExtensionsConfigure)
            .WithName("PathParserSaveOptions");

        // Reads a typed path with the settings on screen, saved or not, so a rule can be tried before saving.
        endpoints.MapPost(RouteBase + "/test", async (TestRequest body, DbContext db, CancellationToken ct) =>
            {
                ItemKind kind;
                try
                {
                    kind = Planner.ParseKind(body.Kind ?? "image");
                }
                catch (ArgumentException ex)
                {
                    return Results.BadRequest(new { error = ex.Message });
                }
                var options = body.Options?.Normalized() ?? await LoadOptionsAsync(ct);
                if (options.RuleError() is { } ruleError)
                    return Results.BadRequest(new { error = ruleError });
                var result = await new Planner(db, options).TestAsync(body.Path ?? string.Empty, kind, ct);
                return Results.Json(result, PathParserOptions.Json);
            })
            .RequireCovePermission(PermissionMode.Any, Permissions.ImagesRead, Permissions.GalleriesRead)
            .WithName("PathParserTest");

        endpoints.MapPost(RouteBase + "/preview", async (PreviewRequest body, DbContext db, ICurrentPrincipalAccessor principal, CancellationToken ct) =>
            {
                if (!TryKind(body.Kind, principal, write: false, out var kind, out var refusal))
                    return refusal;
                var options = await LoadOptionsAsync(ct);
                var planner = new Planner(db, options);
                var cursor = body.Cursor ?? 0;
                var page = await planner.PlanPageAsync(kind, cursor, body.Limit ?? 200, ct);
                // The first page also says how many items the whole preview will read, for its progress bar.
                int? total = cursor == 0 ? await planner.CountAsync(kind, ct) : null;
                return Results.Json(new
                {
                    page.Kind,
                    total,
                    items = page.Items.Select(View),
                    page.NextCursor,
                    page.Scanned,
                    page.SkippedNoScan,
                    page.SkippedOrganized,
                    page.Unchanged,
                    page.UnknownPerformers,
                }, PathParserOptions.Json);
            })
            .RequireCovePermission(PermissionMode.Any, Permissions.ImagesRead, Permissions.GalleriesRead)
            .WithName("PathParserPreview");

        endpoints.MapPost(RouteBase + "/apply", async (ApplyRequest body, DbContext db, ICurrentPrincipalAccessor principal, CancellationToken ct) =>
            {
                if (!TryKind(body.Kind, principal, write: true, out var kind, out var refusal))
                    return refusal;
                var ids = (body.Ids ?? []).Distinct().Take(Planner.MaxPageSize).ToList();
                var options = await LoadOptionsAsync(ct);
                var planner = new Planner(db, options);
                var page = await planner.PlanIdsAsync(kind, ids, ct);
                var changed = await planner.ApplyAsync(kind, page.Rows, ct);
                Announce(kind, changed);
                return Results.Json(new ApplyResult(Planner.KindName(kind), changed.Count, page.Scanned, null), PathParserOptions.Json);
            })
            .RequireCovePermission(PermissionMode.Any, Permissions.ImagesWrite, Permissions.GalleriesWrite)
            .WithName("PathParserApply");

        endpoints.MapPost(RouteBase + "/apply-page", async (PreviewRequest body, DbContext db, ICurrentPrincipalAccessor principal, CancellationToken ct) =>
            {
                if (!TryKind(body.Kind, principal, write: true, out var kind, out var refusal))
                    return refusal;
                var options = await LoadOptionsAsync(ct);
                var planner = new Planner(db, options);
                var page = await planner.PlanPageAsync(kind, body.Cursor ?? 0, body.Limit ?? 200, ct);
                var changed = await planner.ApplyAsync(kind, page.Rows, ct);
                Announce(kind, changed);
                return Results.Json(new ApplyResult(Planner.KindName(kind), changed.Count, page.Scanned, page.NextCursor), PathParserOptions.Json);
            })
            .RequireCovePermission(PermissionMode.Any, Permissions.ImagesWrite, Permissions.GalleriesWrite)
            .WithName("PathParserApplyPage");
    }

    /// <summary>One preview row: the item, its status, and each field before and after.</summary>
    private static object View(ItemPlan plan) => new
    {
        id = plan.Id,
        kind = plan.Kind,
        path = plan.Path,
        title = plan.CurrentTitle,
        status = plan.Status,
        unknownPerformer = plan.UnknownPerformer,
        changes = plan.Changes,
    };

    private static bool TryKind(string? value, ICurrentPrincipalAccessor principal, bool write, out ItemKind kind, out IResult refusal)
    {
        refusal = Results.Empty;
        try
        {
            kind = Planner.ParseKind(value);
        }
        catch (ArgumentException ex)
        {
            kind = default;
            refusal = Results.BadRequest(new { error = ex.Message });
            return false;
        }
        var permission = (kind, write) switch
        {
            (ItemKind.Image, false) => Permissions.ImagesRead,
            (ItemKind.Image, true) => Permissions.ImagesWrite,
            (ItemKind.Gallery, false) => Permissions.GalleriesRead,
            _ => Permissions.GalleriesWrite,
        };
        if (principal.Current is { } current && !current.Has(permission))
        {
            refusal = Results.StatusCode(StatusCodes.Status403Forbidden);
            return false;
        }
        return true;
    }

    // ── Helpers ─────────────────────────────────────────────────────────

    private async Task<PathParserOptions> LoadOptionsAsync(CancellationToken ct)
        => PathParserOptions.Parse(await Store.GetAsync(PathParserOptions.StoreKey, ct));

    /// <summary>Tells the rest of Cove (lists, caches, other extensions) which items changed.</summary>
    private void Announce(ItemKind kind, IReadOnlyList<int> ids)
    {
        if (_events is null)
            return;
        var (type, name) = kind == ItemKind.Image ? (EventType.ImageUpdated, "Image") : (EventType.GalleryUpdated, "Gallery");
        foreach (var id in ids)
            _events.Publish(new EntityEvent(type, name, id));
    }

    /// <summary>Runs work as Cove's system principal, for jobs and scan events that have no caller.</summary>
    private async Task InSystemScopeAsync(Func<IServiceProvider, Task> body)
    {
        var scopes = _scopes ?? throw new InvalidOperationException("Path Parser was used before Cove initialized it.");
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
