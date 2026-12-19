using System.Text.Json;
using System.Text.Json.Nodes;
using Cove.Core.Entities;
using Microsoft.EntityFrameworkCore;

namespace TagOrganizer;

public sealed record RemoteRef(string Endpoint, string RemoteId);

/// <summary>Everything about a tag that a merge or a delete takes away, so Undo can make it again
/// and put it back where it was.</summary>
public sealed record TagSnapshot(
    int Id, string Name, List<string> Aliases, string? Description, int? GroupId, List<int> ParentIds, List<int> ChildIds,
    List<RemoteRef> RemoteIds, double? MinOccurrenceSec,
    List<int> Videos, List<int> Performers, List<int> Images, List<int> Galleries, List<int> Segments);

public static class Snapshots
{
    public static async Task<List<TagSnapshot>> TakeAsync(DbContext db, IReadOnlyCollection<int> ids, CancellationToken ct)
    {
        var tags = await db.Set<Tag>().AsNoTracking().Where(t => ids.Contains(t.Id))
            .Select(t => new { t.Id, t.Name, t.Description, t.TagGroupId, t.MinOccurrenceSec }).ToListAsync(ct);
        var aliases = (await db.Set<TagAlias>().AsNoTracking().Where(a => ids.Contains(a.TagId)).Select(a => new { a.TagId, a.Alias }).ToListAsync(ct)).ToLookup(a => a.TagId, a => a.Alias);
        var parents = await db.Set<TagParent>().AsNoTracking().Where(p => ids.Contains(p.ChildId) || ids.Contains(p.ParentId)).Select(p => new { p.ParentId, p.ChildId }).ToListAsync(ct);
        var remote = (await db.Set<TagRemoteId>().AsNoTracking().Where(r => ids.Contains(r.TagId)).Select(r => new { r.TagId, r.Endpoint, r.RemoteId }).ToListAsync(ct)).ToLookup(r => r.TagId, r => new RemoteRef(r.Endpoint, r.RemoteId));
        var videos = (await db.Set<VideoTag>().AsNoTracking().Where(l => ids.Contains(l.TagId)).Select(l => new { l.TagId, Id = l.VideoId }).ToListAsync(ct)).ToLookup(l => l.TagId, l => l.Id);
        var performers = (await db.Set<PerformerTag>().AsNoTracking().Where(l => ids.Contains(l.TagId)).Select(l => new { l.TagId, Id = l.PerformerId }).ToListAsync(ct)).ToLookup(l => l.TagId, l => l.Id);
        var images = (await db.Set<ImageTag>().AsNoTracking().Where(l => ids.Contains(l.TagId)).Select(l => new { l.TagId, Id = l.ImageId }).ToListAsync(ct)).ToLookup(l => l.TagId, l => l.Id);
        var galleries = (await db.Set<GalleryTag>().AsNoTracking().Where(l => ids.Contains(l.TagId)).Select(l => new { l.TagId, Id = l.GalleryId }).ToListAsync(ct)).ToLookup(l => l.TagId, l => l.Id);
        var segments = (await db.Set<Segment>().AsNoTracking().Where(s => s.TagId != null && ids.Contains(s.TagId.Value)).Select(s => new { TagId = s.TagId!.Value, s.Id }).ToListAsync(ct)).ToLookup(s => s.TagId, s => s.Id);

        return tags.Select(t => new TagSnapshot(
            t.Id, t.Name, aliases[t.Id].ToList(), t.Description, t.TagGroupId,
            parents.Where(p => p.ChildId == t.Id).Select(p => p.ParentId).ToList(),
            parents.Where(p => p.ParentId == t.Id).Select(p => p.ChildId).ToList(),
            remote[t.Id].ToList(), t.MinOccurrenceSec,
            videos[t.Id].ToList(), performers[t.Id].ToList(), images[t.Id].ToList(), galleries[t.Id].ToList(), segments[t.Id].ToList())).ToList();
    }
}

/// <summary>What moving a trait tag from videos to their performers does.</summary>
public sealed record TraitMove(int TagId, string Target, List<int> AddPerformers, List<int> RemoveVideos, int SkippedVideos, List<int> SkippedExamples);

public static class Traits
{
    public static readonly string[] Targets = ["one-female", "one-male", "female", "male", "all", "single"];

    /// <summary>A video's performers with their gender as Cove names it (Female, Male, TransgenderFemale…).</summary>
    public sealed record VideoCast(int VideoId, List<(int Id, string? Gender)> Performers);

    /// <summary>Which performers get the tag from each video. A video where no performer fits keeps the tag.</summary>
    public static TraitMove Plan(int tagId, string target, IReadOnlyList<VideoCast> videos, IReadOnlySet<int> alreadyTagged)
    {
        var add = new HashSet<int>();
        var remove = new List<int>();
        var skipped = new List<int>();
        foreach (var video in videos)
        {
            var chosen = Choose(target, video.Performers).ToList();
            if (chosen.Count == 0)
            {
                skipped.Add(video.VideoId);
                continue;
            }
            foreach (var id in chosen)
                if (!alreadyTagged.Contains(id))
                    add.Add(id);
            remove.Add(video.VideoId);
        }
        return new TraitMove(tagId, target, add.Order().ToList(), remove, skipped.Count, skipped.Take(10).ToList());
    }

    private static IEnumerable<int> Choose(string target, List<(int Id, string? Gender)> cast) => target switch
    {
        "one-female" => Only(cast.Where(p => p.Gender is "Female" or "TransgenderFemale")),
        "one-male" => Only(cast.Where(p => p.Gender is "Male" or "TransgenderMale")),
        "female" => cast.Where(p => p.Gender is "Female" or "TransgenderFemale").Select(p => p.Id),
        "male" => cast.Where(p => p.Gender is "Male" or "TransgenderMale").Select(p => p.Id),
        "single" => cast.Count == 1 ? [cast[0].Id] : [],
        _ => cast.Select(p => p.Id),
    };

    /// <summary>The one performer of these, or none when there are several (the trait could be anyone's).</summary>
    private static IEnumerable<int> Only(IEnumerable<(int Id, string? Gender)> people)
    {
        var list = people.ToList();
        return list.Count == 1 ? [list[0].Id] : [];
    }

    public static async Task<TraitMove> PlanAsync(DbContext db, int tagId, string target, CancellationToken ct)
    {
        var videoIds = await db.Set<VideoTag>().AsNoTracking().Where(l => l.TagId == tagId).Select(l => l.VideoId).ToListAsync(ct);
        var cast = await db.Set<VideoPerformer>().AsNoTracking().Where(l => videoIds.Contains(l.VideoId))
            .Select(l => new { l.VideoId, l.PerformerId, l.Performer!.Gender }).ToListAsync(ct);
        var byVideo = cast.ToLookup(c => c.VideoId);
        var videos = videoIds.Select(v => new VideoCast(v, byVideo[v].Select(c => (c.PerformerId, c.Gender?.ToString())).ToList())).ToList();
        var tagged = (await db.Set<PerformerTag>().AsNoTracking().Where(l => l.TagId == tagId).Select(l => l.PerformerId).ToListAsync(ct)).ToHashSet();
        return Plan(tagId, target, videos, tagged);
    }
}

/// <summary>The last runs, newest last. A run is what the page applied, step by step, with what Undo needs;
/// the server keeps it as the page sent it.</summary>
public static class RunStore
{
    public const string StoreKey = "runs";
    public const int Keep = 20;

    public static JsonArray Parse(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
            return [];
        try
        {
            return JsonNode.Parse(json) as JsonArray ?? [];
        }
        catch (JsonException)
        {
            return [];
        }
    }

    /// <summary>Adds the run, or replaces the one with the same ID (a run is saved after every step).</summary>
    public static JsonArray Save(JsonArray runs, JsonObject run)
    {
        var id = run["id"]?.GetValue<string>();
        var index = runs.Select((r, i) => (r, i)).FirstOrDefault(x => x.r?["id"]?.GetValue<string>() == id && id is not null).i;
        var found = id is not null && runs.Any(r => r?["id"]?.GetValue<string>() == id);
        var copy = JsonNode.Parse(run.ToJsonString())!;
        if (found)
            runs[index] = copy;
        else
            runs.Add(copy);
        while (runs.Count > Keep)
            runs.RemoveAt(0);
        return runs;
    }
}

/// <summary>A video segment as Cove's segment update takes it, so a split can add tags to it and Undo can put it back.</summary>
public sealed record SegmentCopy(
    int Id, int VideoId, double StartSec, double? EndSec, int? TagId, string? Kind, long? RefId, JsonElement? Payload,
    string SourceKey, string? SourceRunId, float? Confidence, string? Title, string? ColorHint);

public static class SegmentCopies
{
    /// <summary>The video segments whose main tag or extra tags (payload.secondaryTagIds) include one of the tags.</summary>
    public static async Task<List<SegmentCopy>> TakeAsync(DbContext db, IReadOnlyCollection<int> tagIds, CancellationToken ct)
    {
        if (tagIds.Count == 0)
            return [];
        var ids = tagIds.ToHashSet();
        var main = await db.Set<Segment>().AsNoTracking()
            .Where(s => s.HostType == SegmentHostType.Video && s.TagId != null && tagIds.Contains(s.TagId.Value))
            .ToListAsync(ct);
        // Only rows whose JSON text holds secondaryTagIds and one of the IDs are read; the IDs are numbers.
        var like = string.Join(" OR ", ids.Select(id => $"CAST(\"Payload\" AS TEXT) LIKE '%{id}%'"));
#pragma warning disable EF1002 // The text holds only integer IDs.
        var extra = await db.Set<Segment>()
            .FromSqlRaw($"SELECT * FROM segments WHERE CAST(\"Payload\" AS TEXT) LIKE '%secondaryTagIds%' AND ({like})")
            .AsNoTracking().ToListAsync(ct);
#pragma warning restore EF1002
        return main.Concat(extra.Where(s => s.HostType == SegmentHostType.Video && Secondary(s.Payload).Any(ids.Contains)))
            .DistinctBy(s => s.Id)
            .Select(s => new SegmentCopy(s.Id, s.HostId, s.StartSec, s.EndSec, s.TagId, s.Kind, s.RefId, s.Payload?.RootElement.Clone(),
                s.SourceKey, s.SourceRunId, s.Confidence, s.Title, s.ColorHint))
            .OrderBy(s => s.Id).ToList();
    }

    public static IEnumerable<int> Secondary(JsonDocument? payload)
    {
        if (payload is null || payload.RootElement.ValueKind != JsonValueKind.Object
            || !payload.RootElement.TryGetProperty("secondaryTagIds", out var list) || list.ValueKind != JsonValueKind.Array)
            yield break;
        foreach (var item in list.EnumerateArray())
            if (item.ValueKind == JsonValueKind.Number && item.TryGetInt32(out var id))
                yield return id;
    }
}
