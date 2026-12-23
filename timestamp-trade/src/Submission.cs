using System.Globalization;
using System.Text.Json.Nodes;
using Cove.Core.Entities;
using Microsoft.EntityFrameworkCore;

namespace TimestampTrade;

/// <summary>
/// What is sent to timestamp.trade, in the shape the Stash plugin sends. Only markers a person made are sent, never the
/// ones that came from the site or that another extension detected. Files go by name, size and fingerprints, without their folder.
/// </summary>
public sealed class Submission(DbContext db, Options options)
{
    public const string TitlePrefix = "[TsTrade]";

    /// <summary>Markers that are the user's own to share.</summary>
    private static IQueryable<Segment> OwnMarkers(DbContext db) => VideoSync.MarkersOf(db)
        .Where(s => s.SourceKey == "user" && (s.Title == null || !s.Title.StartsWith(TitlePrefix)));

    /// <summary>The videos that can be sent. Null when <paramref name="what"/> is unknown.</summary>
    public static IQueryable<Video>? Videos(DbContext db, string what)
    {
        var videos = db.Set<Video>().AsNoTracking()
            .Where(v => v.ParentVideoId == null && !v.VideoTags.Any(t => t.Tag!.Name == ControlTags.SkipSubmit));
        return what switch
        {
            "markers" => videos.Where(v => OwnMarkers(db).Any(s => s.HostId == v.Id)),
            "groups" => videos.Where(v => v.GroupItems.Any(i => i.Kind == GroupItemKind.Video && i.Group!.Kind == GroupKind.Static && i.Group.Urls.Any())),
            "eroscripts" => videos.Where(v => v.Urls.Any(u => u.Url.Contains("eroscripts.com"))),
            _ => null,
        };
    }

    public static IQueryable<Gallery> Galleries(DbContext db) => db.Set<Gallery>().AsNoTracking()
        .Where(g => g.Urls.Any() && !g.GalleryTags.Any(t => t.Tag!.Name == ControlTags.SkipSubmit));

    public async Task<JsonObject?> VideoAsync(int id, CancellationToken ct)
    {
        var video = await Load(db.Set<Video>().AsNoTracking().Where(v => v.Id == id))
            .Include(v => v.Files).ThenInclude(f => f.Fingerprints).SingleOrDefaultAsync(ct);
        if (video is null)
            return null;
        var markers = await OwnMarkers(db).AsNoTracking().Where(s => s.HostId == id).OrderBy(s => s.StartSec)
            .Select(s => new { s.Title, s.StartSec, Tag = s.Tag!.Name }).ToListAsync(ct);
        var galleryIds = await db.Set<VideoGallery>().AsNoTracking().Where(l => l.VideoId == id
            && !l.Gallery!.GalleryTags.Any(t => t.Tag!.Name == ControlTags.SkipSubmit)).Select(l => l.GalleryId).ToListAsync(ct);
        var galleries = await LoadGalleries(db.Set<Gallery>().AsNoTracking().Where(g => galleryIds.Contains(g.Id))).OrderBy(g => g.Id).ToListAsync(ct);
        var items = await db.Set<GroupItem>().AsNoTracking()
            // A group without a URL is a private list such as Save for Later, not a movie.
            .Where(i => i.VideoId == id && i.Kind == GroupItemKind.Video && i.Group!.Kind == GroupKind.Static && i.Group.Urls.Any())
            .Include(i => i.Group!.Urls).Include(i => i.Group!.Studio!.RemoteIds).AsSplitQuery().OrderBy(i => i.Id).ToListAsync(ct);

        var body = Describe(video);
        body["scene_markers"] = List(markers, m => new JsonObject
        {
            ["title"] = m.Title ?? "",
            ["seconds"] = m.StartSec,
            ["primary_tag"] = new JsonObject { ["name"] = m.Tag },
        });
        body["files"] = List(video.Files.OrderBy(f => f.Id).Where(_ => options.ShareFiles), f =>
        {
            var file = FileOf(f);
            file["duration"] = f.Duration;
            return file;
        });
        body["galleries"] = List(galleries.Where(_ => options.ShareGalleries), Describe);
        body["groups"] = List(items.Where(_ => options.ShareGroups), i => new JsonObject
        {
            ["scene_index"] = i.OrderIndex,
            ["group"] = new JsonObject
            {
                ["name"] = i.Group!.Name,
                ["urls"] = List(i.Group.Urls.OrderBy(u => u.Id), u => JsonValue.Create(u.Url)),
                ["date"] = Date(i.Group.Date),
                ["director"] = i.Group.Director,
                ["synopsis"] = i.Group.Synopsis,
                ["studio"] = StudioOf(i.Group.Studio),
            },
        });
        return body;
    }

    public async Task<JsonObject?> GalleryAsync(int id, CancellationToken ct)
    {
        var gallery = await LoadGalleries(db.Set<Gallery>().AsNoTracking().Where(g => g.Id == id)).SingleOrDefaultAsync(ct);
        if (gallery is null)
            return null;
        var videoIds = await db.Set<VideoGallery>().AsNoTracking().Where(l => l.GalleryId == id
            && !l.Video!.VideoTags.Any(t => t.Tag!.Name == ControlTags.SkipSubmit)).Select(l => l.VideoId).ToListAsync(ct);
        var videos = await Load(db.Set<Video>().AsNoTracking().Where(v => videoIds.Contains(v.Id))).OrderBy(v => v.Id).ToListAsync(ct);
        var body = Describe(gallery);
        // This address of the site still takes the older single URL.
        body["url"] = gallery.Urls.OrderBy(u => u.Id).FirstOrDefault()?.Url;
        body["scenes"] = List(videos, v =>
        {
            var video = Describe(v);
            video["url"] = v.Urls.OrderBy(u => u.Id).FirstOrDefault()?.Url;
            return video;
        });
        return body;
    }

    private static IQueryable<Video> Load(IQueryable<Video> videos) => videos
        .Include(v => v.Urls).Include(v => v.RemoteIds).Include(v => v.Studio!.RemoteIds)
        .Include(v => v.VideoTags).ThenInclude(t => t.Tag).Include(v => v.VideoPerformers).ThenInclude(p => p.Performer!.RemoteIds).AsSplitQuery();

    private static IQueryable<Gallery> LoadGalleries(IQueryable<Gallery> galleries) => galleries
        .Include(g => g.Urls).Include(g => g.Studio!.RemoteIds).Include(g => g.Files).ThenInclude(f => f.Fingerprints)
        .Include(g => g.GalleryTags).ThenInclude(t => t.Tag).Include(g => g.GalleryPerformers).ThenInclude(p => p.Performer!.RemoteIds).AsSplitQuery();

    private JsonObject Describe(Video video) => new()
    {
        ["title"] = video.Title ?? "",
        ["details"] = options.ShareDetails ? video.Details ?? "" : "",
        ["urls"] = List(video.Urls.OrderBy(u => u.Id), u => JsonValue.Create(u.Url)),
        ["date"] = Date(video.Date),
        ["performers"] = List(video.VideoPerformers.Select(p => p.Performer!).OrderBy(p => p.Id).Where(_ => options.SharePerformers), PerformerOf),
        ["tags"] = Tags(video.VideoTags.Select(t => t.Tag!.Name)),
        ["studio"] = StudioOf(video.Studio),
        ["stash_ids"] = List(video.RemoteIds.OrderBy(r => r.Id), r => RemoteId(r.Endpoint, r.RemoteId)),
    };

    private JsonObject Describe(Gallery gallery) => new()
    {
        ["title"] = gallery.Title ?? "",
        ["urls"] = List(gallery.Urls.OrderBy(u => u.Id), u => JsonValue.Create(u.Url)),
        ["date"] = Date(gallery.Date),
        ["details"] = options.ShareDetails ? gallery.Details ?? "" : "",
        ["tags"] = Tags(gallery.GalleryTags.Select(t => t.Tag!.Name)),
        ["studio"] = StudioOf(gallery.Studio),
        ["performers"] = List(gallery.GalleryPerformers.Select(p => p.Performer!).OrderBy(p => p.Id).Where(_ => options.SharePerformers), PerformerOf),
        ["files"] = List(gallery.Files.OrderBy(f => f.Id).Where(_ => options.ShareFiles), FileOf),
    };

    private static JsonObject FileOf(BaseFileEntity file) => new()
    {
        ["basename"] = file.Basename,
        ["size"] = file.Size,
        ["fingerprints"] = List(file.Fingerprints.Where(p => p.Type is "md5" or "oshash" or "phash").OrderBy(p => p.Type, StringComparer.Ordinal),
            p => new JsonObject { ["type"] = p.Type, ["value"] = p.Value }),
    };

    private static JsonObject PerformerOf(Performer performer) => new()
    {
        ["name"] = performer.Name,
        ["stash_ids"] = List(performer.RemoteIds.OrderBy(r => r.Id), r => RemoteId(r.Endpoint, r.RemoteId)),
    };

    private static JsonObject? StudioOf(Studio? studio) => studio is null ? null : new()
    {
        ["name"] = studio.Name,
        ["stash_ids"] = List(studio.RemoteIds.OrderBy(r => r.Id), r => RemoteId(r.Endpoint, r.RemoteId)),
    };

    private static JsonObject RemoteId(string endpoint, string id) => new() { ["endpoint"] = endpoint, ["stash_id"] = id };

    private JsonArray Tags(IEnumerable<string> names)
        => List(names.Where(name => options.ShareTags && !ControlTags.IsControl(name)).Order(StringComparer.OrdinalIgnoreCase), name => new JsonObject { ["name"] = name });

    private static string? Date(DateOnly? date) => date?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    private static JsonArray List<T>(IEnumerable<T> items, Func<T, JsonNode?> write) => new([.. items.Select(write)]);
}
