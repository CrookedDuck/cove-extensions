using System.Text.Json;
using System.Text.Json.Nodes;
using Cove.Core.Auth;
using Cove.Core.Entities;
using Cove.Core.Interfaces;
using Cove.Plugins;
using Cove.Sdk;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using CoveConfiguration = Cove.Core.Interfaces.CoveConfiguration;

namespace TagThumbnails;

public sealed record IdsRequest(List<int>? Ids);

/// <summary>
/// Tag Thumbnails: finds a picture for every tag that has none, from the tag's best videos and images (best rated,
/// most played, most liked…): the frame where the tag happens when the video has a segment for it, else the cover.
/// The server ranks the candidates; the page shows them for review and sets the pictures through Cove's own tag
/// image API, so Cove stores and cleans up the images. Each run is kept here so it can be undone.
/// </summary>
public sealed class TagThumbnailsExtension : FullExtensionBase
{
    private const string SettingsTab = "tag-thumbnails";
    private const string SettingsKey = "settings";
    private const string RunsKey = "runs";
    
    private CoveConfiguration? _config;

    private string RouteBase => "/api/extensions/" + Id;

    public override Task InitializeAsync(IServiceProvider services, CancellationToken ct = default)
    {
        _config = services.GetService<CoveConfiguration>();
        return base.InitializeAsync(services, ct);
    }

    public override UIManifest GetUIManifest() => ManifestBuilder()
        .AddSettingsTab(SettingsTab, "Tag Thumbnails", SettingsTabLayout.Page, order: 293, icon: "image", parentTabKey: "data-sources",
            description: "Give every tag without a picture one from its best rated, most played or most liked video or image.",
            searchKeywords: ["tags", "thumbnails", "pictures", "images", "covers", "tag images", "frames"])
        .AddSettingsSection(SettingsTab, "Tag Thumbnails", "TagThumbnailsPage", id: "tag-thumbnails-page")
        .AddSlot("tag-detail-actions", "TagThumbnailButton")
        .Build();

    public override void MapEndpoints(IEndpointRouteBuilder endpoints)
    {
        endpoints.MapGet(RouteBase + "/state", async (CancellationToken ct) =>
                Results.Json(new { settings = await LoadAsync(SettingsKey, ct) ?? new JsonObject(), runs = RunStore.Runs(await Store.GetAsync(RunsKey, ct)) }, Json.Options))
            .RequireCovePermission(Permissions.TagsRead)
            .WithName("TagThumbnailsState");

        endpoints.MapPut(RouteBase + "/settings", async (HttpRequest request, CancellationToken ct) =>
            {
                if (await ReadObjectAsync(request, ct) is not { } settings)
                    return Results.BadRequest(new { error = "Send the settings as a JSON object." });
                await Store.SetAsync(SettingsKey, settings.ToJsonString(), ct);
                return Results.Json(new { saved = true }, Json.Options);
            })
            .RequireCovePermission(Permissions.TagsRead)
            .WithName("TagThumbnailsSaveSettings");

        endpoints.MapPost(RouteBase + "/candidates", async (CandidateRequest body, DbContext db, IUserEngagementService engagement, CancellationToken ct) =>
            {
                var ours = RunStore.OurBlobs(RunStore.Runs(await Store.GetAsync(RunsKey, ct)));
                var (tags, counts) = await Candidates.FindAsync(db, engagement, body, ours, ct);
                return Results.Json(new { tags, counts }, Json.Options);
            })
            .RequireCovePermission(Permissions.TagsRead, Permissions.VideosRead)
            .WithName("TagThumbnailsCandidates");

        // The frame where a segment starts, at the video's full resolution, for the page to upload as the tag picture.
        // With max, the frame is scaled down to fit (for the preview). 404 when there is no file to read (VR, inside a zip, missing) or ffmpeg fails; the page then uses Cove's picture.
        endpoints.MapGet(RouteBase + "/frame/{segmentId:int}", async (int segmentId, int? max, DbContext db, CancellationToken ct) =>
            {
                if (await Frames.FindAsync(db, segmentId, ct) is not { } found)
                    return Results.NotFound(new { error = "No video file to take the frame from." });
                var source = found with { Max = Math.Clamp(max ?? 0, 0, 8192) };
                var jpeg = await Frames.GrabAsync(Frames.Locate(_config?.FfmpegPath), source, ct);
                return jpeg is null ? Results.NotFound(new { error = "ffmpeg could not take the frame." }) : Results.File(jpeg, "image/jpeg");
            })
            .RequireCovePermission(Permissions.SegmentsRead, Permissions.VideosRead)
            .WithName("TagThumbnailsFrame");

        // The picture each tag has now, so Undo only takes away pictures that are still the ones it set.
        endpoints.MapPost(RouteBase + "/current", async (IdsRequest body, DbContext db, CancellationToken ct) =>
            {
                var ids = (body.Ids ?? []).Where(id => id > 0).Distinct().Take(10_000).ToList();
                var rows = await db.Set<Tag>().AsNoTracking().Where(t => ids.Contains(t.Id))
                    .Select(t => new { t.Id, t.ImageOverrideBlobId }).ToListAsync(ct);
                return Results.Json(new { tags = rows.ToDictionary(r => r.Id.ToString(), r => r.ImageOverrideBlobId) }, Json.Options);
            })
            .RequireCovePermission(Permissions.TagsRead)
            .WithName("TagThumbnailsCurrent");

        endpoints.MapPut(RouteBase + "/runs", async (HttpRequest request, CancellationToken ct) =>
            {
                if (await ReadObjectAsync(request, ct) is not { } run || run["id"]?.GetValue<string>() is not { Length: > 0 })
                    return Results.BadRequest(new { error = "A run needs an id." });
                var runs = RunStore.SaveRun(RunStore.Runs(await Store.GetAsync(RunsKey, ct)), run);
                await Store.SetAsync(RunsKey, runs.ToJsonString(), ct);
                return Results.Json(new { runs }, Json.Options);
            })
            .RequireCovePermission(Permissions.TagsWrite)
            .WithName("TagThumbnailsSaveRun");
    }

    private static async Task<JsonObject?> ReadObjectAsync(HttpRequest request, CancellationToken ct)
    {
        try
        {
            return await JsonNode.ParseAsync(request.Body, cancellationToken: ct) as JsonObject;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private async Task<JsonObject?> LoadAsync(string key, CancellationToken ct)
    {
        var json = await Store.GetAsync(key, ct);
        if (string.IsNullOrWhiteSpace(json))
            return null;
        try
        {
            return JsonNode.Parse(json) as JsonObject;
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
