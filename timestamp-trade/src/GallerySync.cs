using Cove.Core.Entities;
using Cove.Core.Interfaces;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace TimestampTrade;

/// <summary>Fills in a gallery that timestamp.trade knows by the MD5 of its file.</summary>
public sealed class GallerySync(IServiceProvider services, Site site)
{
    private readonly DbContext _db = services.GetRequiredService<DbContext>();

    /// <summary>
    /// Galleries to look up: without a URL, or with the tag that asks for it, and with an MD5 to look them up by.
    /// </summary>
    public static IQueryable<Gallery> Candidates(DbContext db) => db.Set<Gallery>()
        .Where(g => (!g.Urls.Any() || g.GalleryTags.Any(t => t.Tag!.Name == ControlTags.TagGallery))
            && !g.GalleryTags.Any(t => t.Tag!.Name == ControlTags.SkipSync)
            && g.Files.Any(f => f.Fingerprints.Any(p => p.Type == "md5")));

    public async Task<SyncResult> RunAsync(int galleryId, CancellationToken ct)
    {
        if (!await Candidates(_db).AnyAsync(g => g.Id == galleryId, ct))
            return new SyncResult(false, $"Has a URL already, is tagged {ControlTags.SkipSync}, or has no MD5 to look it up by.");
        var md5s = await _db.Set<Gallery>().AsNoTracking().Where(g => g.Id == galleryId)
            .SelectMany(g => g.Files).SelectMany(f => f.Fingerprints).Where(p => p.Type == "md5").Select(p => p.Value).Distinct().ToListAsync(ct);
        SiteGallery? found = null;
        foreach (var md5 in md5s)
            if ((found = (await site.GalleriesAsync(md5, ct)).FirstOrDefault()) is not null)
                break;
        if (found is null)
            return new SyncResult(false, "timestamp.trade doesn't know this gallery.");

        // Everything the gallery points to first, because making it saves too.
        var tags = await services.GetRequiredService<ITagRepository>().FindOrCreateByNamesAsync([.. found.Tags], ct);
        var performers = new List<int>();
        foreach (var performer in found.Performers)
            if (await People.FindOrCreatePerformerAsync(_db, performer, ct) is { } id)
                performers.Add(id);
        var studioId = await People.FindStudioAsync(_db, found.Studio, ct);

        var gallery = await _db.Set<Gallery>().Include(g => g.Urls).Include(g => g.GalleryTags).Include(g => g.GalleryPerformers)
            .AsSplitQuery().SingleAsync(g => g.Id == galleryId, ct);
        gallery.Title = found.Title ?? gallery.Title;
        gallery.Details = found.Description ?? gallery.Details;
        if (found.Date is { } date)
            (gallery.Date, gallery.DatePrecision) = (date, default);
        gallery.StudioId = studioId ?? gallery.StudioId;
        foreach (var url in found.Urls.Except(gallery.Urls.Select(u => u.Url), StringComparer.OrdinalIgnoreCase).ToList())
            gallery.Urls.Add(new GalleryUrl { Url = url });
        foreach (var id in tags.Values.Select(t => t.Id).Distinct().Except(gallery.GalleryTags.Select(t => t.TagId)).ToList())
            gallery.GalleryTags.Add(new GalleryTag { TagId = id });
        foreach (var id in performers.Distinct().Except(gallery.GalleryPerformers.Select(p => p.PerformerId)).ToList())
            gallery.GalleryPerformers.Add(new GalleryPerformer { PerformerId = id });
        await _db.SaveChangesAsync(ct);
        return new SyncResult(true, $"Filled in from timestamp.trade: {found.Title ?? "no title"}.");
    }
}
