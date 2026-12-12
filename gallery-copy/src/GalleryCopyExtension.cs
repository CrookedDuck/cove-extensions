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

namespace GalleryCopy;

/// <summary>The bulk action and the gallery page's button send this: the selected galleries, or the one shown.</summary>
public sealed record ActionPayload(List<int>? EntityIds, List<int>? SelectedIds);

/// <summary>
/// Copy Gallery to Images: a button on a gallery and a bulk action on selected galleries that copy the
/// gallery's performers, tags, studio, date and other fields onto every image in it. By default it only
/// fills empty fields, adds tags and performers without removing any, and skips organized images.
/// </summary>
public sealed class GalleryCopyExtension : FullExtensionBase
{
    private const string SettingsTab = "gallery-copy";
    private const int MaxGalleries = 500;
    // The galleries list asks for bulk actions as "galleries" (Cove only singularizes videos and images).
    private static readonly string[] Galleries = ["gallery", "galleries"];

    private IEventBus? _events;

    private string RouteBase => "/api/extensions/" + Id;

    public override Task InitializeAsync(IServiceProvider services, CancellationToken ct = default)
    {
        _events = services.GetService<IEventBus>();
        return base.InitializeAsync(services, ct);
    }

    public override UIManifest GetUIManifest() => ManifestBuilder()
        // Gallery pages have no slot for toolbar actions, so the button is a component in the hero's actions.
        .AddSlot("gallery-detail-actions", "GalleryCopyButton", order: 60)
        .AddAction("copy-selected-to-images", "Copy to images", "bulk", Galleries,
            icon: "copy", apiEndpoint: RouteBase + "/copy", handlerName: null, order: 60, requiredPermission: Permissions.ImagesWrite)
        .AddSettingsTab(SettingsTab, "Copy Gallery to Images", order: 291, icon: "copy",
            description: "Which gallery fields Copy to images puts on the gallery's images.",
            searchKeywords: ["gallery", "images", "copy", "metadata", "performers", "tags", "studio"])
        .AddSettingsSection(SettingsTab, "Copy Gallery to Images", "GalleryCopySettings", id: "gallery-copy-settings")
        .Build();

    public override void MapEndpoints(IEndpointRouteBuilder endpoints)
    {
        endpoints.MapGet(RouteBase + "/options", async (CancellationToken ct) => Results.Json(await LoadOptionsAsync(ct), CopyOptions.Json))
            .RequireCovePermission(Permissions.GalleriesRead)
            .WithName("GalleryCopyGetOptions");

        endpoints.MapPut(RouteBase + "/options", async (HttpRequest request, CancellationToken ct) =>
            {
                CopyOptions? options;
                try
                {
                    options = await JsonSerializer.DeserializeAsync<CopyOptions>(request.Body, CopyOptions.Json, ct);
                }
                catch (JsonException ex)
                {
                    return Results.BadRequest(new { error = ex.Message });
                }
                if (options is null)
                    return Results.BadRequest(new { error = "Send the settings as JSON." });
                await Store.SetAsync(CopyOptions.StoreKey, JsonSerializer.Serialize(options, CopyOptions.Json), ct);
                return Results.Json(options, CopyOptions.Json);
            })
            .RequireCovePermission(Permissions.ExtensionsConfigure)
            .WithName("GalleryCopySaveOptions");

        endpoints.MapPost(RouteBase + "/copy", async (ActionPayload body, DbContext db, ICurrentPrincipalAccessor principal, CancellationToken ct) =>
            {
                if (principal.Current is { } current && !current.Has(Permissions.GalleriesRead))
                    return Results.StatusCode(StatusCodes.Status403Forbidden);
                var ids = (body.EntityIds ?? body.SelectedIds ?? []).Distinct().ToList();
                if (ids.Count == 0)
                    return Results.BadRequest(new { error = "Pick a gallery first." });
                if (ids.Count > MaxGalleries)
                    return Results.BadRequest(new { error = $"Select at most {MaxGalleries} galleries at a time." });

                var options = await LoadOptionsAsync(ct);
                var copier = new Copier(db, options);
                var changed = new List<int>();
                var results = new List<GalleryResult>();
                foreach (var id in ids)
                    if (await copier.CopyAsync(id, changed, ct) is { } result)
                        results.Add(result);
                Announce(changed);
                return Results.Json(new { message = Describe(results, options), galleries = results }, CopyOptions.Json);
            })
            .RequireCovePermission(Permissions.ImagesWrite)
            .WithName("GalleryCopyRun");
    }

    internal static string Describe(IReadOnlyList<GalleryResult> results, CopyOptions options)
    {
        if (results.Count == 0)
            return "The gallery no longer exists.";
        var images = results.Sum(result => result.Images);
        var updated = results.Sum(result => result.Updated);
        var where = results.Count == 1
            ? (string.IsNullOrWhiteSpace(results[0].Title) ? "the gallery" : $"“{results[0].Title}”")
            : $"{results.Count} galleries";
        if (images == 0)
            return $"There are no images in {where}.";
        var text = updated == 0
            ? $"Nothing to change on the {Count(images, "image")} in {where}."
            : $"Updated {updated} of {Count(images, "image")} in {where}.";
        if (options.SkipOrganized && updated < images)
            text += " Images marked organized are left alone.";
        return text;
    }

    private static string Count(int n, string word) => n == 1 ? $"1 {word}" : $"{n} {word}s";

    private async Task<CopyOptions> LoadOptionsAsync(CancellationToken ct)
        => CopyOptions.Parse(await Store.GetAsync(CopyOptions.StoreKey, ct));

    /// <summary>Tells the rest of Cove (lists, caches, other extensions) which images changed.</summary>
    private void Announce(IReadOnlyList<int> imageIds)
    {
        if (_events is null)
            return;
        foreach (var id in imageIds.Distinct())
            _events.Publish(new EntityEvent(EventType.ImageUpdated, "Image", id));
    }
}
