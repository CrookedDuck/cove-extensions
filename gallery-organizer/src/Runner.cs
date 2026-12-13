using Cove.Core.Entities;
using Microsoft.EntityFrameworkCore;

namespace GalleryOrganizer;

/// <summary>Runs the two steps on one gallery at a time: copy its details to its images, then move its files.</summary>
public sealed class Runner(DbContext db, GalleryOptions options, IReadOnlyList<string> libraryRoots)
{
    private readonly Copier _copier = new(db, options.Copy);

    public Mover Mover { get; } = new(db, options.Folders, libraryRoots);

    /// <summary>Images whose details the copy step changed.</summary>
    public List<int> CopiedImages { get; } = [];

    /// <summary>Returns null when the gallery does not exist.</summary>
    public async Task<GalleryRun?> RunAsync(int galleryId, bool dryRun, CancellationToken ct)
    {
        var gallery = await db.Set<Gallery>().AsNoTracking()
            .Where(g => g.Id == galleryId)
            .Select(g => new { g.Title, g.Organized })
            .FirstOrDefaultAsync(ct);
        if (gallery is null)
            return null;
        if (options.OnlyOrganizedGalleries && !gallery.Organized)
            return new GalleryRun(galleryId, gallery.Title, SkippedUnorganized: true);

        options.Copy.DryRun = dryRun;
        var copy = options.CopyToImages ? await _copier.CopyAsync(galleryId, CopiedImages, ct) : null;
        var move = options.MoveToFolders ? await Mover.RunAsync(galleryId, dryRun, ct) : null;
        return new GalleryRun(galleryId, move?.Name ?? gallery.Title) { Copy = copy, Move = move };
    }
}
