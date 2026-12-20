using System.Text.Json;
using System.Text.Json.Serialization;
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

namespace ImageDuplicates;

public sealed record SearchRequest(int? Distance, string? Under, bool? CheckPixels);
public sealed record ResolveRequest(List<GroupChoice>? Groups, bool? AttachFiles);
public sealed record IgnoreRequest(List<int>? Ids);

/// <summary>
/// Image Duplicates: finds images that look the same, using the perceptual hashes Cove already computes
/// (Generate → Image perceptual hashes), and keeps the best copy of each. The settings page shows every group
/// with the copy the rules would keep; resolving merges the others' tags, performers, galleries and empty fields
/// into it, then Cove removes them.
/// </summary>
public sealed class ImageDuplicatesExtension : FullExtensionBase
{
    private const string SettingsTab = "image-duplicates";
    private const string IgnoredKey = "not-duplicates";
    private const int MaxGroupsPerResolve = 500;

    internal static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.Never,
    };

    private IEventBus? _events;
    private Cove.Core.Interfaces.CoveConfiguration? _config;

    private readonly SemaphoreSlim _resolving = new(1, 1);

    private string RouteBase => "/api/extensions/" + Id;

    public override Task InitializeAsync(IServiceProvider services, CancellationToken ct = default)
    {
        _events = services.GetService<IEventBus>();
        _config = services.GetService<Cove.Core.Interfaces.CoveConfiguration>();
        return base.InitializeAsync(services, ct);
    }

    public override UIManifest GetUIManifest() => ManifestBuilder()
        .AddSettingsTab(SettingsTab, "Image Duplicates", SettingsTabLayout.Page, order: 292, icon: "copy", parentTabKey: "operations-duplicates",
            description: "Find images that look the same and keep the best copy.",
            searchKeywords: ["duplicate", "duplicates", "dedupe", "phash", "perceptual", "similar", "images", "copies"])
        .AddSettingsSection(SettingsTab, "Image Duplicates", "ImageDuplicatesPage", id: "image-duplicates-page")
        .Build();

    public override void MapEndpoints(IEndpointRouteBuilder endpoints)
    {
        // Every group at the given distance, with what the page needs to compare the copies.
        endpoints.MapPost(RouteBase + "/search", async (SearchRequest body, DbContext db, CancellationToken ct) =>
            {
                var distance = Math.Clamp(body.Distance ?? 4, 0, DuplicateFinder.MaxDistance);
                var under = (body.Under ?? "").Replace('\\', '/').Trim().TrimEnd('/');
                var started = DateTime.UtcNow;

                var imageFiles = db.Set<ImageFile>().AsNoTracking().Where(f => f.ImageId != null);
                if (under.Length > 0)
                    imageFiles = imageFiles.Where(f => f.Path.StartsWith(under + "/"));
                var rows = await imageFiles
                    .SelectMany(f => f.Fingerprints.Where(fp => fp.Type == "phash" && fp.Value != "")
                        .Select(fp => new { ImageId = f.ImageId!.Value, FileId = f.Id, fp.Value, f.Width, f.Height, f.Size, f.Format, f.Path, InZip = f.ZipFileId != null }))
                    .ToListAsync(ct);
                var files = new List<HashedFile>(rows.Count);
                var inZip = new HashSet<int>();
                foreach (var row in rows)
                    if (DuplicateFinder.TryParse(row.Value, out var hash))
                    {
                        files.Add(new HashedFile(row.ImageId, row.FileId, hash, row.Width, row.Height, row.Size, row.Format, row.Path));
                        if (row.InZip)
                            inZip.Add(row.FileId);
                    }

                var hashedImages = files.Select(f => f.ImageId).ToHashSet();
                var withFiles = await imageFiles.Select(f => f.ImageId!.Value).Distinct().CountAsync(ct);

                // The keeper rules also weigh how much is filled in, so read that for images that have a twin.
                var clusters = DuplicateFinder.Cluster(files, distance);
                var inClusters = clusters.SelectMany(ids => ids).ToHashSet();
                files = files.Where(f => inClusters.Contains(f.ImageId)).ToList();
                var facts = await LoadFactsAsync(db, inClusters.ToList(), ct);
                var factsById = facts.ToDictionary(f => f.Key, f => f.Value.Facts);
                var ignoredSets = await LoadIgnoredAsync(ct);
                var rejected = 0;
                var unreadable = new HashSet<int>();
                Func<int, int, bool>? same = null;
                if (body.CheckPixels != false)
                {
                    // Read every candidate's pixels once, in parallel, before grouping.
                    var best = files.GroupBy(f => f.ImageId).ToDictionary(g => g.Key, g => DuplicateFinder.Best(g));
                    var looks = new System.Collections.Concurrent.ConcurrentDictionary<int, Signature?>();
                    await Parallel.ForEachAsync(best.Values, new ParallelOptions { MaxDegreeOfParallelism = Math.Max(2, Environment.ProcessorCount / 2), CancellationToken = ct },
                        (file, _) =>
                        {
                            looks[file.ImageId] = inZip.Contains(file.FileId) ? null : PixelCheck.Load(file.Path, _config?.FfmpegPath);
                            return ValueTask.CompletedTask;
                        });
                    var tolerance = PixelCheck.Tolerance(distance);
                    same = (keeper, other) =>
                    {
                        var (a, b) = (looks.GetValueOrDefault(keeper), looks.GetValueOrDefault(other));
                        if (a is null || b is null)
                        {
                            // Files inside a zip, or ones that can't be read, are matched by their hash alone.
                            if (a is null) unreadable.Add(keeper);
                            if (b is null) unreadable.Add(other);
                            return true;
                        }
                        if (PixelCheck.Difference(a, b) <= tolerance)
                            return true;
                        rejected++;
                        return false;
                    };
                }
                var groups = DuplicateFinder.Group(files, clusters, factsById, ignoredSets, distance, same);
                var bytes = DuplicateFinder.BytesByImage(files);
                var filesByImage = files.GroupBy(f => f.ImageId).ToDictionary(g => g.Key, g => g.GroupBy(f => f.FileId).Select(x => x.First()).ToList());

                return Results.Json(new
                {
                    distance,
                    images = withFiles,
                    hashed = hashedImages.Count,
                    unhashed = Math.Max(0, withFiles - hashedImages.Count),
                    pixelChecked = body.CheckPixels != false,
                    rejected,
                    @unchecked = unreadable.Count,
                    seconds = Math.Round((DateTime.UtcNow - started).TotalSeconds, 1),
                    groups = groups.Select(g => new
                    {
                        keeper = g.Keeper,
                        maxDistance = g.MaxDistance,
                        freed = DuplicateFinder.FreedBytes(g, bytes),
                        images = g.ImageIds.Select(id => View(id, filesByImage[id], facts.GetValueOrDefault(id), g.Distances[id])),
                    }),
                }, Json);
            })
            .RequireCovePermission(Permissions.ImagesRead)
            .WithName("ImageDuplicatesSearch");

        // Merges each group into its kept image. The page then asks Cove to delete the copies, so Cove's own
        // delete cleans up their files, thumbnails and history as it would from the images page.
        endpoints.MapPost(RouteBase + "/merge", async (ResolveRequest body, DbContext db, CancellationToken ct) =>
            {
                var groups = body.Groups ?? [];
                if (groups.Count == 0)
                    return Results.BadRequest(new { error = "Pick at least one group." });
                if (groups.Count > MaxGroupsPerResolve)
                    return Results.BadRequest(new { error = $"Send at most {MaxGroupsPerResolve} groups at a time." });
                if (!await _resolving.WaitAsync(0, ct))
                    return Results.Conflict(new { error = "Image Duplicates is already resolving groups. Try again when it's done." });
                try
                {
                    var result = await new Merger(db).MergeAsync(groups, body.AttachFiles == true, ct);
                    Announce(result);
                    return Results.Json(result, Json);
                }
                finally
                {
                    _resolving.Release();
                }
            })
            .RequireCovePermission(Permissions.ImagesWrite)
            .WithName("ImageDuplicatesMerge");

        endpoints.MapPost(RouteBase + "/not-duplicates", async (IgnoreRequest body, CancellationToken ct) =>
            {
                var ids = (body.Ids ?? []).Distinct().Order().ToList();
                if (ids.Count < 2)
                    return Results.BadRequest(new { error = "Send the group's images." });
                var ignored = await LoadIgnoredAsync(ct);
                ignored.Add(ids);
                await Store.SetAsync(IgnoredKey, JsonSerializer.Serialize(ignored, Json), ct);
                return Results.Json(new { count = ignored.Count }, Json);
            })
            .RequireCovePermission(Permissions.ImagesWrite)
            .WithName("ImageDuplicatesIgnore");

        endpoints.MapGet(RouteBase + "/not-duplicates", async (CancellationToken ct) => Results.Json(new { count = (await LoadIgnoredAsync(ct)).Count }, Json))
            .RequireCovePermission(Permissions.ImagesRead)
            .WithName("ImageDuplicatesIgnored");

        endpoints.MapDelete(RouteBase + "/not-duplicates", async (CancellationToken ct) =>
            {
                await Store.SetAsync(IgnoredKey, "[]", ct);
                return Results.Json(new { count = 0 }, Json);
            })
            .RequireCovePermission(Permissions.ImagesWrite)
            .WithName("ImageDuplicatesForget");
    }

    private sealed record ImageInfo(ImageFacts Facts, string? Title, int Tags, int Performers, int Galleries, int Files);

    private static async Task<Dictionary<int, ImageInfo>> LoadFactsAsync(DbContext db, List<int> ids, CancellationToken ct)
    {
        var result = new Dictionary<int, ImageInfo>();
        foreach (var chunk in ids.Chunk(5000))
        {
            var rows = await db.Set<Image>().AsNoTracking().Where(i => chunk.Contains(i.Id))
                .Select(i => new
                {
                    i.Id, i.Title, i.Organized, i.TagCount, i.PerformerCount, i.GalleryCount, i.FileCount,
                    Filled = (i.StudioId != null ? 1 : 0) + (i.Date != null ? 1 : 0) + (i.Details != null && i.Details != "" ? 1 : 0)
                        + (i.Title != null && i.Title != "" ? 1 : 0),
                })
                .ToListAsync(ct);
            foreach (var r in rows)
                result[r.Id] = new ImageInfo(new ImageFacts(r.Id, r.TagCount + r.PerformerCount + r.GalleryCount + r.Filled, r.Organized),
                    r.Title, r.TagCount, r.PerformerCount, r.GalleryCount, r.FileCount);
        }
        return result;
    }

    private static object View(int id, List<HashedFile> files, ImageInfo? info, int distance)
    {
        var best = files.OrderByDescending(f => (long)f.Width * f.Height).ThenByDescending(f => f.Size).First();
        return new
        {
            id,
            title = info?.Title,
            path = best.Path,
            width = best.Width,
            height = best.Height,
            size = files.Sum(f => f.Size),
            format = best.Format,
            files = info?.Files ?? files.Count,
            tags = info?.Tags ?? 0,
            performers = info?.Performers ?? 0,
            galleries = info?.Galleries ?? 0,
            organized = info?.Facts.Organized ?? false,
            distance,
        };
    }

    private async Task<List<List<int>>> LoadIgnoredAsync(CancellationToken ct)
    {
        var text = await Store.GetAsync(IgnoredKey, ct);
        if (string.IsNullOrWhiteSpace(text))
            return [];
        try
        {
            return JsonSerializer.Deserialize<List<List<int>>>(text, Json) ?? [];
        }
        catch (JsonException)
        {
            return [];
        }
    }

    /// <summary>Tells the rest of Cove (lists, caches, other extensions) which images and galleries changed.</summary>
    private void Announce(MergeResult result)
    {
        if (_events is null)
            return;
        foreach (var id in result.Kept)
            _events.Publish(new EntityEvent(EventType.ImageUpdated, "Image", id));
        foreach (var id in result.ChangedGalleries)
            _events.Publish(new EntityEvent(EventType.GalleryUpdated, "Gallery", id));
    }
}
