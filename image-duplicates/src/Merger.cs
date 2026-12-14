using Cove.Core.Entities;
using Microsoft.EntityFrameworkCore;

namespace ImageDuplicates;

/// <summary>Keep one image of a group and remove the others.</summary>
public sealed record GroupChoice(int Keep, List<int> Remove);

public sealed record MergeResult(List<int> Kept, List<int> Remove, List<int> ChangedGalleries, List<string> Problems);

/// <summary>
/// Copies what the removed copies hold onto the image that is kept: tags, performers, galleries and URLs are
/// added; title, studio, date, code, details and photographer fill fields the kept image leaves empty; organized
/// carries over. Galleries whose cover was a removed copy show the kept image instead. With
/// <c>attachFiles</c>, the copies' files move onto the kept image, so nothing is deleted from disk and the next
/// scan finds every file already known. The copies themselves are removed by Cove's own delete afterwards.
/// </summary>
public sealed class Merger(DbContext db)
{
    public async Task<MergeResult> MergeAsync(IReadOnlyList<GroupChoice> choices, bool attachFiles, CancellationToken ct)
    {
        var problems = new List<string>();
        var seen = new HashSet<int>();
        var valid = new List<GroupChoice>();
        foreach (var choice in choices)
        {
            var remove = choice.Remove.Where(id => id != choice.Keep).Distinct().ToList();
            if (remove.Count == 0)
                continue;
            if (!seen.Add(choice.Keep) || remove.Any(id => !seen.Add(id)))
            {
                problems.Add($"Image {choice.Keep}'s group shares images with another group; it was skipped.");
                continue;
            }
            valid.Add(choice with { Remove = remove });
        }

        var ids = valid.SelectMany(c => c.Remove.Prepend(c.Keep)).ToList();
        var images = await db.Set<Image>()
            .Include(i => i.ImageTags)
            .Include(i => i.ImagePerformers)
            .Include(i => i.ImageGalleries)
            .Include(i => i.Urls)
            .Include(i => i.Files)
            .AsSplitQuery()
            .Where(i => ids.Contains(i.Id))
            .ToDictionaryAsync(i => i.Id, ct);

        var kept = new List<int>();
        var removed = new List<int>();
        var coverMoves = new Dictionary<int, int>();
        foreach (var choice in valid)
        {
            if (!images.TryGetValue(choice.Keep, out var keeper))
            {
                problems.Add($"Image {choice.Keep} no longer exists; its group was skipped.");
                continue;
            }
            var copies = choice.Remove.Where(images.ContainsKey).Select(id => images[id]).ToList();
            if (copies.Count < choice.Remove.Count)
                problems.Add($"{choice.Remove.Count - copies.Count} of image {choice.Keep}'s copies no longer exist.");
            if (copies.Count == 0)
                continue;
            foreach (var copy in copies)
            {
                MergeInto(keeper, copy);
                if (attachFiles)
                    foreach (var file in copy.Files.ToList())
                    {
                        file.ImageId = keeper.Id;
                        copy.Files.Remove(file);
                        keeper.Files.Add(file);
                    }
                coverMoves[copy.Id] = keeper.Id;
                removed.Add(copy.Id);
            }
            keeper.UpdatedAt = DateTime.UtcNow;
            kept.Add(keeper.Id);
        }

        var changedGalleries = new List<int>();
        if (coverMoves.Count > 0)
        {
            var copyIds = coverMoves.Keys.ToList();
            var galleries = await db.Set<Gallery>().Where(g => g.CoverImageId != null && copyIds.Contains(g.CoverImageId.Value)).ToListAsync(ct);
            foreach (var gallery in galleries)
            {
                gallery.CoverImageId = coverMoves[gallery.CoverImageId!.Value];
                changedGalleries.Add(gallery.Id);
            }
        }
        changedGalleries.AddRange(kept.SelectMany(id => images[id].ImageGalleries.Select(link => link.GalleryId)));

        await db.SaveChangesAsync(ct);
        return new MergeResult(kept, removed, changedGalleries.Distinct().ToList(), problems);
    }

    internal static void MergeInto(Image keeper, Image copy)
    {
        foreach (var link in copy.ImageTags)
            if (keeper.ImageTags.All(l => l.TagId != link.TagId))
                keeper.ImageTags.Add(new ImageTag { ImageId = keeper.Id, TagId = link.TagId });
        foreach (var link in copy.ImagePerformers)
            if (keeper.ImagePerformers.All(l => l.PerformerId != link.PerformerId))
                keeper.ImagePerformers.Add(new ImagePerformer { ImageId = keeper.Id, PerformerId = link.PerformerId });
        foreach (var link in copy.ImageGalleries)
            if (keeper.ImageGalleries.All(l => l.GalleryId != link.GalleryId))
                keeper.ImageGalleries.Add(new ImageGallery { ImageId = keeper.Id, GalleryId = link.GalleryId });
        foreach (var url in copy.Urls)
            if (keeper.Urls.All(u => !string.Equals(u.Url, url.Url, StringComparison.OrdinalIgnoreCase)))
                keeper.Urls.Add(new ImageUrl { ImageId = keeper.Id, Url = url.Url });

        if (string.IsNullOrWhiteSpace(keeper.Title) && !string.IsNullOrWhiteSpace(copy.Title)) keeper.Title = copy.Title;
        if (string.IsNullOrWhiteSpace(keeper.Code) && !string.IsNullOrWhiteSpace(copy.Code)) keeper.Code = copy.Code;
        if (string.IsNullOrWhiteSpace(keeper.Details) && !string.IsNullOrWhiteSpace(copy.Details)) keeper.Details = copy.Details;
        if (string.IsNullOrWhiteSpace(keeper.Photographer) && !string.IsNullOrWhiteSpace(copy.Photographer)) keeper.Photographer = copy.Photographer;
        if (keeper.StudioId is null && copy.StudioId is not null) keeper.StudioId = copy.StudioId;
        if (keeper.Date is null && copy.Date is not null) (keeper.Date, keeper.DatePrecision) = (copy.Date, copy.DatePrecision);
        keeper.Organized |= copy.Organized;
    }
}
