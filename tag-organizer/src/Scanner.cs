using Cove.Core.Entities;
using Microsoft.EntityFrameworkCore;

namespace TagOrganizer;

/// <summary>Reads every tag with what the review needs: aliases, group, parents, uses, its StashDB tag,
/// where its links came from, and a few videos it is on.</summary>
public static class Scanner
{
    public const int ExamplesPerTag = 3;

    public static async Task<List<TagRow>> ScanAsync(DbContext db, StashCache? stash, CancellationToken ct)
    {
        var tags = await db.Set<Tag>().AsNoTracking()
            .Select(t => new
            {
                t.Id, t.Name, t.Description, t.TagGroupId, GroupName = t.TagGroup != null ? t.TagGroup.Name : null,
                t.VideoCount, t.SegmentCount, t.PerformerCount, t.ImageCount, t.GalleryCount, t.MinOccurrenceSec,
            })
            .ToListAsync(ct);
        var aliases = (await db.Set<TagAlias>().AsNoTracking().Select(a => new { a.TagId, a.Alias }).ToListAsync(ct))
            .ToLookup(a => a.TagId, a => a.Alias);
        var parents = await db.Set<TagParent>().AsNoTracking().Select(p => new { p.ParentId, p.ChildId }).ToListAsync(ct);
        var parentsOf = parents.ToLookup(p => p.ChildId, p => p.ParentId);
        var childCount = parents.GroupBy(p => p.ParentId).ToDictionary(g => g.Key, g => g.Count());
        var remote = (await db.Set<TagRemoteId>().AsNoTracking().Select(r => new { r.TagId, r.Endpoint, r.RemoteId }).ToListAsync(ct))
            .Where(r => StashDbClient.IsStashDb(r.Endpoint))
            .GroupBy(r => r.TagId).ToDictionary(g => g.Key, g => g.First().RemoteId);
        var scraped = (await db.Set<TagApplication>().AsNoTracking()
                .Where(a => a.SourceKey.StartsWith("scraper"))
                .Select(a => a.TagId).Distinct().ToListAsync(ct))
            .ToHashSet();
        var stashById = (stash?.Tags ?? []).GroupBy(t => t.Id).ToDictionary(g => g.Key, g => g.First());

        // A few example videos per tag, newest first.
        var links = await db.Set<VideoTag>().AsNoTracking()
            .OrderByDescending(v => v.VideoId)
            .Select(v => new { v.TagId, v.VideoId })
            .ToListAsync(ct);
        var examplesOf = links.GroupBy(l => l.TagId)
            .ToDictionary(g => g.Key, g => g.Take(ExamplesPerTag).Select(l => l.VideoId).ToList());
        var videoIds = examplesOf.Values.SelectMany(v => v).Distinct().ToList();
        var titles = new Dictionary<int, string?>();
        foreach (var chunk in videoIds.Chunk(2000))
            foreach (var v in await db.Set<Video>().AsNoTracking().Where(v => chunk.Contains(v.Id))
                         .Select(v => new { v.Id, v.Title }).ToListAsync(ct))
                titles[v.Id] = v.Title;

        return tags.Select(t =>
        {
            var stashId = remote.GetValueOrDefault(t.Id);
            var stashTag = stashId is null ? null : stashById.GetValueOrDefault(stashId);
            return new TagRow
            {
                Id = t.Id,
                Name = t.Name,
                Aliases = aliases[t.Id].OrderBy(a => a, StringComparer.OrdinalIgnoreCase).ToList(),
                Description = t.Description,
                GroupId = t.TagGroupId,
                GroupName = t.GroupName,
                ParentIds = parentsOf[t.Id].ToList(),
                Children = childCount.GetValueOrDefault(t.Id),
                Videos = t.VideoCount,
                Segments = t.SegmentCount,
                Performers = t.PerformerCount,
                Images = t.ImageCount,
                Galleries = t.GalleryCount,
                MinOccurrenceSec = t.MinOccurrenceSec,
                StashId = stashId,
                StashCategory = stashTag?.Category,
                StashDescription = stashTag?.Description,
                Source = stashId is not null ? "stashdb" : scraped.Contains(t.Id) ? "scraper" : "own",
                Examples = (examplesOf.GetValueOrDefault(t.Id) ?? [])
                    .Select(id => new Example(id, titles.GetValueOrDefault(id) is { Length: > 0 } title ? title : $"Video {id}"))
                    .ToList(),
            };
        }).OrderBy(r => r.Name, StringComparer.OrdinalIgnoreCase).ToList();
    }
}
