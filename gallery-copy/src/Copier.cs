using Cove.Core.Entities;
using Cove.Core.Enums;
using Microsoft.EntityFrameworkCore;

namespace GalleryCopy;

/// <summary>Copies a gallery's metadata onto the images in it, through Cove's database context.</summary>
public sealed class Copier(DbContext db, CopyOptions options)
{
    private const int Chunk = 500;

    /// <summary>
    /// Returns null when the gallery does not exist. Adds every changed image id to <paramref name="changed"/>;
    /// in a dry run these are the images that would change, and nothing is saved.
    /// </summary>
    public async Task<GalleryResult?> CopyAsync(int galleryId, List<int> changed, CancellationToken ct)
    {
        var gallery = await db.Set<Gallery>().AsNoTracking()
            .Where(g => g.Id == galleryId)
            .Select(g => new
            {
                g.Title, g.Organized, g.StudioId, g.Date, g.DatePrecision, g.Photographer, g.Code, g.Details,
                PerformerIds = g.GalleryPerformers.Select(link => link.PerformerId).ToList(),
                TagIds = g.GalleryTags.Select(link => link.TagId).ToList(),
            })
            .FirstOrDefaultAsync(ct);
        if (gallery is null)
            return null;
        if (options.OnlyOrganizedGalleries && !gallery.Organized)
            return new GalleryResult(galleryId, gallery.Title, 0, 0, SkippedUnorganized: true);

        var source = new Fields(gallery.StudioId, gallery.Date, (int)gallery.DatePrecision, gallery.Photographer,
            gallery.Code, gallery.Details, gallery.PerformerIds, gallery.TagIds);

        var imageIds = await db.Set<ImageGallery>().AsNoTracking()
            .Where(link => link.GalleryId == galleryId)
            .Select(link => link.ImageId)
            .Distinct()
            .OrderBy(id => id)
            .ToListAsync(ct);

        var updated = 0;
        var fields = new Dictionary<string, int>();
        void Count(string field, bool changes)
        {
            if (changes) fields[field] = fields.GetValueOrDefault(field) + 1;
        }

        foreach (var chunk in imageIds.Chunk(Chunk))
        {
            var images = await db.Set<Image>()
                .Include(image => image.ImagePerformers)
                .Include(image => image.ImageTags)
                .Where(image => chunk.Contains(image.Id))
                .ToListAsync(ct);
            foreach (var image in images)
            {
                var target = new Fields(image.StudioId, image.Date, (int)image.DatePrecision, image.Photographer,
                    image.Code, image.Details,
                    image.ImagePerformers.Select(link => link.PerformerId).ToList(),
                    image.ImageTags.Select(link => link.TagId).ToList(),
                    image.Organized);
                if (CopyPlanner.Plan(source, target, options) is not { } change)
                    continue;

                Count("performers", change.AddPerformerIds.Count > 0);
                Count("tags", change.AddTagIds.Count > 0);
                Count("studio", change.StudioId is not null);
                Count("date", change.Date is not null);
                Count("photographer", change.Photographer is not null);
                Count("code", change.Code is not null);
                Count("details", change.Details is not null);
                changed.Add(image.Id);
                updated++;
                if (options.DryRun)
                    continue;

                if (change.StudioId is not null) image.StudioId = change.StudioId;
                if (change.Date is not null) (image.Date, image.DatePrecision) = (change.Date, (DatePrecision)change.DatePrecision!.Value);
                if (change.Photographer is not null) image.Photographer = change.Photographer;
                if (change.Code is not null) image.Code = change.Code;
                if (change.Details is not null) image.Details = change.Details;
                foreach (var performerId in change.AddPerformerIds)
                    image.ImagePerformers.Add(new ImagePerformer { ImageId = image.Id, PerformerId = performerId });
                foreach (var tagId in change.AddTagIds)
                    image.ImageTags.Add(new ImageTag { ImageId = image.Id, TagId = tagId });
                image.UpdatedAt = DateTime.UtcNow;
            }
            if (!options.DryRun)
                await db.SaveChangesAsync(ct);
            db.ChangeTracker.Clear();
        }
        return new GalleryResult(galleryId, gallery.Title, imageIds.Count, updated) { Fields = fields };
    }
}
