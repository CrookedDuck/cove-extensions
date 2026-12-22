using Cove.Core.Entities;
using Cove.Core.Interfaces;
using Microsoft.EntityFrameworkCore;

namespace TagThumbnails;

/// <summary>What the preview asks for. Picture: "frame" (the frame where the tag happens, else the cover),
/// "cover" or "frame-only". Which: "missing" (tags with no picture) or "scraped" (also tags whose only picture
/// came from a scraper or StashDB). TagIds, when given, are taken whatever picture they have. MinResolution leaves out
/// videos and images whose sharpest file has a shorter side below it (720 for 720p); files Cove has no size for stay in.
/// ImageSlots keeps room for that many of the tag's images among its candidates, so videos with many plays don't push
/// every image out.</summary>
public sealed record CandidateRequest(
    string? Rank, int? Seed, string? Picture, bool? Images, bool? Children, string? Which, List<int>? TagIds, int? PerTag, int? MinResolution = null, int? ImageSlots = null);

public sealed record Candidate(
    string Kind, int Id, int VideoId, string Title, double? At, int? Rating, int Plays, int Likes, double Watched, string? Via, int Resolution = 0);

public sealed record TagCandidates(
    int Id, string Name, string Picture, int Videos, int Images, List<Candidate> Candidates, int BelowQuality = 0);

public static class Candidates
{
    public const int MaxPerTag = 24;

    /// <summary>Picture of a tag: "none", "scraped" (only the scraped one), "own" (one you chose) or "ours" (set here).</summary>
    public static string PictureOf(string? overrideBlob, string? scrapedBlob, IReadOnlySet<string> ours) =>
        overrideBlob is not null ? (ours.Contains(overrideBlob) ? "ours" : "own") : scrapedBlob is not null ? "scraped" : "none";

    public static async Task<(List<TagCandidates> Tags, object Counts)> FindAsync(
        DbContext db, IUserEngagementService engagement, CandidateRequest request, IReadOnlySet<string> ours, CancellationToken ct)
    {
        var rank = Ranks.Normalize(request.Rank);
        var picture = request.Picture is "cover" or "frame-only" ? request.Picture : "frame";
        var perTag = Math.Clamp(request.PerTag ?? 8, 1, MaxPerTag);
        var explicitIds = request.TagIds?.Where(id => id > 0).Distinct().ToList();

        var allTags = await db.Set<Tag>().AsNoTracking()
            .Select(t => new { t.Id, t.Name, t.SortName, t.ImageOverrideBlobId, t.ImageBlobId, t.VideoCount, t.ImageCount })
            .ToListAsync(ct);
        var withPicture = allTags.Select(t => (t, picture: PictureOf(t.ImageOverrideBlobId, t.ImageBlobId, ours))).ToList();
        var counts = new
        {
            tags = allTags.Count,
            none = withPicture.Count(x => x.picture == "none"),
            scraped = withPicture.Count(x => x.picture == "scraped"),
            ours = withPicture.Count(x => x.picture == "ours"),
        };

        var targets = withPicture
            .Where(x => explicitIds is { Count: > 0 }
                ? explicitIds.Contains(x.t.Id)
                : x.picture == "none" || (request.Which == "scraped" && x.picture == "scraped"))
            .ToList();
        if (targets.Count == 0)
            return ([], counts);

        var targetIds = targets.Select(x => x.t.Id).ToList();
        var names = allTags.ToDictionary(t => t.Id, t => t.Name);

        // The tags whose media count for each target: itself, and everything below it when asked.
        var family = targetIds.ToDictionary(id => id, id => new HashSet<int> { id });
        if (request.Children == true)
        {
            var links = await db.Set<TagParent>().AsNoTracking().Select(p => new { p.ParentId, p.ChildId }).ToListAsync(ct);
            foreach (var (id, below) in Hierarchy.Descendants(links.Select(l => (l.ParentId, l.ChildId)), targetIds))
                family[id].UnionWith(below);
        }
        var wanted = family.Values.SelectMany(f => f).Distinct().ToList();

        var videoLinks = new List<(int TagId, int VideoId)>();
        foreach (var chunk in wanted.Chunk(2000))
            videoLinks.AddRange((await db.Set<VideoTag>().AsNoTracking().Where(l => chunk.Contains(l.TagId))
                .Select(l => new { l.TagId, l.VideoId }).ToListAsync(ct)).Select(l => (l.TagId, l.VideoId)));

        var segments = new List<TaggedSegment>();
        if (picture != "cover")
            foreach (var chunk in wanted.Chunk(2000))
                segments.AddRange((await db.Set<Segment>().AsNoTracking()
                        .Where(s => s.HostType == SegmentHostType.Video && s.TagId != null && chunk.Contains(s.TagId.Value))
                        .Select(s => new { s.Id, s.HostId, TagId = s.TagId!.Value, s.StartSec, s.EndSec, s.SourceKey, s.Confidence })
                        .ToListAsync(ct))
                    .Select(s => new TaggedSegment(s.Id, s.HostId, s.TagId, s.StartSec, s.EndSec, s.SourceKey, s.Confidence)));

        var imageLinks = new List<(int TagId, int ImageId)>();
        if (request.Images != false)
            foreach (var chunk in wanted.Chunk(2000))
                imageLinks.AddRange((await db.Set<ImageTag>().AsNoTracking().Where(l => chunk.Contains(l.TagId))
                    .Select(l => new { l.TagId, l.ImageId }).ToListAsync(ct)).Select(l => (l.TagId, l.ImageId)));

        // Only videos and images the user can see: the queries go through Cove's own filters, and segments on
        // videos that are gone drop out here.
        var videoIds = videoLinks.Select(l => l.VideoId).Concat(segments.Select(s => s.VideoId)).Distinct().ToList();
        var videos = new Dictionary<int, (string Title, DateTime Added)>();
        foreach (var chunk in videoIds.Chunk(2000))
            foreach (var v in await db.Set<Video>().AsNoTracking().Where(v => chunk.Contains(v.Id))
                         .Select(v => new { v.Id, v.Title, v.MinPath, v.CreatedAt }).ToListAsync(ct))
                videos[v.Id] = (TitleOf(v.Title, v.MinPath, "Video " + v.Id), v.CreatedAt);
        var imageIds = imageLinks.Select(l => l.ImageId).Distinct().ToList();
        var images = new Dictionary<int, (string Title, DateTime Added)>();
        foreach (var chunk in imageIds.Chunk(2000))
            foreach (var i in await db.Set<Image>().AsNoTracking().Where(i => chunk.Contains(i.Id))
                         .Select(i => new { i.Id, i.Title, i.CreatedAt }).ToListAsync(ct))
                images[i.Id] = (TitleOf(i.Title, null, "Image " + i.Id), i.CreatedAt);

        // The shorter side of each video's and image's sharpest file: 1080 for a 1920×1080 or a 1080×1920 file.
        var videoRes = new Dictionary<int, int>();
        foreach (var chunk in videos.Keys.Chunk(2000))
            foreach (var f in await db.Set<VideoFile>().AsNoTracking().Where(f => f.VideoId != null && chunk.Contains(f.VideoId.Value))
                         .Select(f => new { VideoId = f.VideoId!.Value, f.Width, f.Height }).ToListAsync(ct))
                videoRes[f.VideoId] = Math.Max(videoRes.GetValueOrDefault(f.VideoId), Resolution.ShortSide(f.Width, f.Height));
        var imageRes = new Dictionary<int, int>();
        foreach (var chunk in images.Keys.Chunk(2000))
            foreach (var f in await db.Set<ImageFile>().AsNoTracking().Where(f => f.ImageId != null && chunk.Contains(f.ImageId.Value))
                         .Select(f => new { ImageId = f.ImageId!.Value, f.Width, f.Height }).ToListAsync(ct))
                imageRes[f.ImageId] = Math.Max(imageRes.GetValueOrDefault(f.ImageId), Resolution.ShortSide(f.Width, f.Height));
        var minRes = Math.Max(0, request.MinResolution ?? 0);
        var lowVideos = videos.Keys.Where(id => !Resolution.Passes(videoRes.GetValueOrDefault(id), minRes)).ToHashSet();
        var lowImages = images.Keys.Where(id => !Resolution.Passes(imageRes.GetValueOrDefault(id), minRes)).ToHashSet();
        foreach (var id in lowVideos) videos.Remove(id);
        foreach (var id in lowImages) images.Remove(id);
        var lowVideosOfTag = videoLinks.Where(l => lowVideos.Contains(l.VideoId)).ToLookup(l => l.TagId, l => l.VideoId);
        var lowImagesOfTag = imageLinks.Where(l => lowImages.Contains(l.ImageId)).ToLookup(l => l.TagId, l => l.ImageId);

        var videoStats = new Dictionary<int, UserEngagementSnapshot>();
        foreach (var chunk in videos.Keys.Chunk(2000))
            foreach (var (id, s) in await engagement.GetVideoSnapshotsAsync(chunk, ct))
                videoStats[id] = s;
        var imageStats = new Dictionary<int, UserEngagementSnapshot>();
        foreach (var chunk in images.Keys.Chunk(2000))
            foreach (var (id, s) in await engagement.GetSnapshotsAsync(AffinityHostType.Image, chunk, ct))
                imageStats[id] = s;

        var videosOfTag = videoLinks.Where(l => videos.ContainsKey(l.VideoId)).ToLookup(l => l.TagId, l => l.VideoId);
        var segmentsOfTag = segments.Where(s => videos.ContainsKey(s.VideoId)).ToLookup(s => s.TagId);
        var imagesOfTag = imageLinks.Where(l => images.ContainsKey(l.ImageId)).ToLookup(l => l.TagId, l => l.ImageId);

        var result = new List<TagCandidates>();
        foreach (var (tag, tagPicture) in targets)
        {
            var members = family[tag.Id];
            // Which tag brought each video in: the tag itself before a tag below it.
            var via = new Dictionary<int, int>();
            foreach (var member in members.OrderBy(m => m == tag.Id ? 0 : 1).ThenBy(m => m))
            {
                foreach (var v in videosOfTag[member]) via.TryAdd(v, member);
                foreach (var s in segmentsOfTag[member]) via.TryAdd(s.VideoId, member);
            }
            var segmentsByVideo = members.SelectMany(m => segmentsOfTag[m]).ToLookup(s => s.VideoId);
            var imageVia = new Dictionary<int, int>();
            foreach (var member in members.OrderBy(m => m == tag.Id ? 0 : 1).ThenBy(m => m))
                foreach (var i in imagesOfTag[member]) imageVia.TryAdd(i, member);

            var sources = via.Keys.Select(v => SourceOf("video", v, videos[v].Added, videoStats.GetValueOrDefault(v)))
                .Concat(imageVia.Keys.Select(i => SourceOf("image", i, images[i].Added, imageStats.GetValueOrDefault(i))));

            var picks = new List<Candidate>();
            foreach (var source in Ranking.Order(sources, rank, (request.Seed ?? 0) ^ tag.Id))
            {
                if (source.Kind == "image")
                {
                    var from = imageVia[source.Id];
                    picks.Add(new Candidate("image", source.Id, 0, images[source.Id].Title, null, source.Rating, source.Plays, source.Likes, source.Watched,
                        from == tag.Id ? null : names.GetValueOrDefault(from), imageRes.GetValueOrDefault(source.Id)));
                    continue;
                }
                var segment = picture == "cover" ? null : Segments.Pick(segmentsByVideo[source.Id]);
                if (segment is null && picture == "frame-only")
                    continue;
                var viaTag = segment?.TagId ?? via[source.Id];
                picks.Add(new Candidate(segment is null ? "video" : "segment", segment?.Id ?? source.Id, source.Id, videos[source.Id].Title,
                    segment?.Start, source.Rating, source.Plays, source.Likes, source.Watched, viaTag == tag.Id ? null : names.GetValueOrDefault(viaTag), videoRes.GetValueOrDefault(source.Id)));
            }
            var slots = Math.Clamp(request.ImageSlots ?? 2, 0, perTag);
            var belowQuality = members.SelectMany(m => lowVideosOfTag[m]).Distinct().Count() + members.SelectMany(m => lowImagesOfTag[m]).Distinct().Count();
            result.Add(new TagCandidates(tag.Id, tag.Name, tagPicture, tag.VideoCount, tag.ImageCount,
                Slots.Take(picks, perTag, slots, c => c.Kind == "image"), belowQuality));
        }
        var order = allTags.ToDictionary(t => t.Id, t => t.SortName ?? t.Name);
        return (result.OrderBy(t => order[t.Id], StringComparer.OrdinalIgnoreCase).ToList(), counts);
    }

    private static Source SourceOf(string kind, int id, DateTime added, UserEngagementSnapshot? s) =>
        new(kind, id, s?.Rating, s?.PlayCount ?? 0, s?.LikeCount ?? 0, s?.PlayDuration ?? 0, s?.LastPlayedAt, added);

    public static string TitleOf(string? title, string? path, string fallback)
    {
        if (!string.IsNullOrWhiteSpace(title))
            return title.Trim();
        if (!string.IsNullOrWhiteSpace(path))
        {
            var name = Path.GetFileNameWithoutExtension(path.Replace('\\', '/').Split('/').Last());
            if (name.Length > 0)
                return name;
        }
        return fallback;
    }
}

public static class Resolution
{
    public static int ShortSide(int width, int height) => width > 0 && height > 0 ? Math.Min(width, height) : 0;

    /// <summary>A file of unknown size (0) passes, so a library Cove has not probed yet isn't emptied.</summary>
    public static bool Passes(int shortSide, int min) => min <= 0 || shortSide <= 0 || shortSide >= min;
}

public static class Slots
{
    /// <summary>The first <paramref name="count"/> items in rank order, with room kept for up to <paramref name="reserved"/>
    /// of the special ones (images): when fewer of them made the cut, the lowest-ranked others make way for the next ones.
    /// The result stays in rank order.</summary>
    public static List<T> Take<T>(IReadOnlyList<T> ranked, int count, int reserved, Func<T, bool> special)
    {
        var top = ranked.Take(count).ToList();
        var missing = Math.Min(reserved, ranked.Count(special)) - top.Count(special);
        if (missing <= 0)
            return top;
        var extra = ranked.Skip(count).Where(special).Take(missing).ToHashSet();
        var drop = top.Where(x => !special(x)).Reverse().Take(extra.Count).ToHashSet();
        return ranked.Where(x => (top.Contains(x) && !drop.Contains(x)) || extra.Contains(x)).ToList();
    }
}
