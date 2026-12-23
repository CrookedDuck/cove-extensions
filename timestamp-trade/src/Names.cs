using Cove.Core.Entities;
using Microsoft.EntityFrameworkCore;

namespace TimestampTrade;

/// <summary>The tags that steer the extension, named as in the Stash plugin so that imported ones keep working.</summary>
public static class ControlTags
{
    private const string Prefix = "[Timestamp";
    public const string Marker = "[Timestamp]";
    public const string SkipSync = "[Timestamp: Skip Sync]";
    public const string SkipSubmit = "[Timestamp: Skip Submit]";
    public const string AutoGallery = "[Timestamp: Auto Gallery]";
    public const string TagGallery = "[Timestamp: Tag Gallery]";
    public const string Cover = "[Timestamp: Cover]";
    public const string GalleryImage = "[Timestamp: Gallery Image]";

    public static bool IsControl(string name) => name.StartsWith(Prefix, StringComparison.OrdinalIgnoreCase);

    public static bool Has(IEnumerable<string> names, string tag) => names.Contains(tag, StringComparer.OrdinalIgnoreCase);

    /// <summary>The id of a control tag, or null when nobody made it.</summary>
    public static async Task<int?> FindAsync(DbContext db, string name, CancellationToken ct)
    {
        var key = TagNameRules.NamespaceKey(name);
        return await db.Set<Tag>().AsNoTracking().Where(tag => tag.NamespaceKey == key).Select(tag => (int?)tag.Id).FirstOrDefaultAsync(ct);
    }
}

/// <summary>Finds the performers and studios the site names: by a shared metadata server id, then by name, then by alias.</summary>
public static class People
{
    public static async Task<int?> FindPerformerAsync(DbContext db, NamedRef performer, CancellationToken ct)
    {
        foreach (var remote in performer.RemoteIds)
            if (await db.Set<PerformerRemoteId>().AsNoTracking().Where(id => id.RemoteId == remote.Id && id.Endpoint == remote.Endpoint)
                    .Select(id => (int?)id.PerformerId).FirstOrDefaultAsync(ct) is { } known)
                return known;
        var name = performer.Name.ToLowerInvariant();
        // Several people can share a name or an alias. Then there is no telling which one is meant.
        var named = await db.Set<Performer>().AsNoTracking().Where(p => p.Name.ToLower() == name).Select(p => p.Id).Order().Take(2).ToListAsync(ct);
        if (named.Count > 0)
            return named.Count == 1 ? named[0] : null;
        var aliased = await db.Set<PerformerAlias>().AsNoTracking().Where(a => a.Alias.ToLower() == name).Select(a => a.PerformerId).Distinct().Order().Take(2).ToListAsync(ct);
        return aliased.Count == 1 ? aliased[0] : null;
    }

    public static async Task<int?> FindOrCreatePerformerAsync(DbContext db, NamedRef performer, CancellationToken ct)
    {
        if (await FindPerformerAsync(db, performer, ct) is { } known)
            return known;
        var name = performer.Name.ToLowerInvariant();
        if (await db.Set<Performer>().AnyAsync(p => p.Name.ToLower() == name, ct))
            return null;
        var created = new Performer
        {
            Name = performer.Name,
            RemoteIds = [.. performer.RemoteIds.Select(id => new PerformerRemoteId { Endpoint = id.Endpoint, RemoteId = id.Id })],
        };
        db.Set<Performer>().Add(created);
        await db.SaveChangesAsync(ct);
        return created.Id;
    }

    public static async Task<int?> FindStudioAsync(DbContext db, NamedRef? studio, CancellationToken ct)
    {
        if (studio is null)
            return null;
        foreach (var remote in studio.RemoteIds)
            if (await db.Set<StudioRemoteId>().AsNoTracking().Where(id => id.RemoteId == remote.Id && id.Endpoint == remote.Endpoint)
                    .Select(id => (int?)id.StudioId).FirstOrDefaultAsync(ct) is { } known)
                return known;
        var name = studio.Name.ToLowerInvariant();
        return await db.Set<Studio>().AsNoTracking().Where(s => s.Name.ToLower() == name).Select(s => (int?)s.Id).FirstOrDefaultAsync(ct)
            ?? await db.Set<StudioAlias>().AsNoTracking().Where(a => a.Alias.ToLower() == name).OrderBy(a => a.Id).Select(a => (int?)a.StudioId).FirstOrDefaultAsync(ct);
    }
}
