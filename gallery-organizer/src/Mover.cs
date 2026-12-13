using Cove.Core.Entities;
using Microsoft.EntityFrameworkCore;

namespace GalleryOrganizer;

/// <summary>
/// Moves each gallery's image files (or its zip) into the folder its template names, keeping every file
/// name, and records what it did for Undo. Works through Cove's database context: it sets a file's
/// ParentFolderId and Cove recomputes the stored path when saving, as Cove's own file move does.
/// </summary>
public sealed class Mover(DbContext db, FolderOptions options, IReadOnlyList<string> libraryRoots)
{
    private const string ZipFolderSuffix = "#virtual";

    /// <summary>Folders that galleries planned earlier in this run will use, so two galleries with the
    /// same name don't end up in one folder.</summary>
    private readonly Dictionary<string, int> _claimedTargets = new(PathText.Comparer);

    public RunJournal Journal { get; } = new();
    public HashSet<int> ChangedImages { get; } = [];
    public HashSet<int> ChangedGalleries { get; } = [];

    private static bool Occupied(string path) => File.Exists(path) || Directory.Exists(path);

    public async Task<GallerySource?> LoadAsync(int galleryId, CancellationToken ct)
    {
        var g = await db.Set<Gallery>().AsNoTracking()
            .Where(x => x.Id == galleryId)
            .Select(x => new
            {
                x.Id, x.Title, x.Organized, x.FolderId, x.Date, x.DatePrecision, x.Code, x.Photographer,
                FolderPath = x.Folder != null ? x.Folder.Path : null,
                Studio = x.Studio != null ? x.Studio.Name : null,
                ParentStudio = x.Studio != null && x.Studio.Parent != null ? x.Studio.Parent.Name : null,
                Performers = x.GalleryPerformers.Select(l => l.Performer!.Name).ToList(),
                Tags = x.GalleryTags.Select(l => l.Tag!.Name).ToList(),
                Zips = x.Files.Select(f => new { f.Id, FolderPath = f.ParentFolder!.Path, f.Basename }).ToList(),
            })
            .FirstOrDefaultAsync(ct);
        if (g is null)
            return null;

        var imageIds = db.Set<ImageGallery>().Where(l => l.GalleryId == galleryId).Select(l => l.ImageId);
        var files = await db.Set<ImageFile>().AsNoTracking()
            .Where(f => f.ImageId != null && f.ZipFileId == null && imageIds.Contains(f.ImageId!.Value))
            .Select(f => new FileRef(f.Id, f.ImageId, f.ParentFolder!.Path, f.Basename, f.Image!.ImageGalleries.Count(),
                g.FolderId != null && f.ParentFolderId == g.FolderId))
            .ToListAsync(ct);

        var zip = g.Zips.OrderBy(z => z.Id).Select(z => new FileRef(z.Id, null, z.FolderPath, z.Basename)).FirstOrDefault();
        var folderName = zip is not null ? Path.GetFileNameWithoutExtension(zip.Basename)
            : g.FolderPath is not null ? PathText.Name(g.FolderPath) : null;
        var values = new GalleryValues(g.Id, g.Title, folderName, g.Studio, g.ParentStudio,
            g.Performers.Order(StringComparer.CurrentCultureIgnoreCase).ToList(),
            g.Tags.Order(StringComparer.CurrentCultureIgnoreCase).ToList(),
            g.Date, (int)g.DatePrecision, g.Code, g.Photographer);
        return new GallerySource(values, g.Organized, g.FolderPath, zip, files);
    }

    /// <summary>Plans one gallery and, unless <paramref name="dryRun"/>, moves its files.</summary>
    public async Task<GalleryPlan?> RunAsync(int galleryId, bool dryRun, CancellationToken ct)
    {
        var source = await LoadAsync(galleryId, ct);
        if (source is null)
            return null;
        var plan = MovePlanner.Plan(source, options, libraryRoots, Occupied);
        if (plan.Problem is not null || plan.TargetFolder is null)
            return plan;

        if (await OtherGalleryUsingAsync(galleryId, plan.TargetFolder, ct) is { } other)
            return plan with { Problem = $"{other} already uses the folder {plan.TargetFolder}. Add $id or $date to the template to tell them apart." };
        _claimedTargets[plan.TargetFolder] = galleryId;

        if (dryRun)
        {
            plan.Moved = plan.Moves.Count;
            return plan;
        }

        var sourceFolders = new HashSet<string>(PathText.Comparer);
        foreach (var move in plan.Moves)
        {
            ct.ThrowIfCancellationRequested();
            if (await MoveAsync(move.FileId, move.IsZip, move.FromFolder, move.ToFolder, move.Basename, ct) is { } reason)
            {
                plan.Skipped.Add(new SkippedFile(move.FileId, move.From, reason));
                continue;
            }
            plan.Moved++;
            Journal.Moves.Add(new JournalMove(move.FileId, move.IsZip, move.FromFolder, move.ToFolder, move.Basename));
            sourceFolders.Add(move.FromFolder);
            if (move.ImageId is { } imageId)
                ChangedImages.Add(imageId);
            ChangedGalleries.Add(galleryId);
        }

        if (plan.Moved > 0 || plan.AlreadyThere > 0)
            await LinkFolderAsync(galleryId, source, plan.TargetFolder, ct);
        if (options.RemoveEmptyFolders)
            foreach (var folder in sourceFolders)
                RemoveIfEmpty(folder, Journal.RemovedFolders);
        Journal.Galleries++;
        return plan;
    }

    /// <summary>A description of another gallery whose folder is <paramref name="folder"/>, or null.</summary>
    private async Task<string?> OtherGalleryUsingAsync(int galleryId, string folder, CancellationToken ct)
    {
        if (_claimedTargets.TryGetValue(folder, out var claimedBy) && claimedBy != galleryId)
            return $"Gallery {claimedBy}, moved earlier in this run,";
        var other = await db.Set<Gallery>().AsNoTracking()
            .Where(x => x.Id != galleryId && x.Folder != null && x.Folder.Path == folder)
            .Select(x => new { x.Id, x.Title })
            .FirstOrDefaultAsync(ct);
        if (other is null)
            return null;
        return string.IsNullOrWhiteSpace(other.Title) ? $"Gallery {other.Id}" : $"The gallery “{other.Title}”";
    }

    /// <summary>
    /// Moves one file on disk and in Cove. Returns null when it moved, otherwise why it didn't.
    /// A file that moved on disk but couldn't be saved in Cove is moved back.
    /// </summary>
    private async Task<string?> MoveAsync(int fileId, bool isZip, string fromFolder, string toFolder, string basename, CancellationToken ct)
    {
        var from = PathText.Join(fromFolder, basename);
        var to = PathText.Join(toFolder, basename);
        db.ChangeTracker.Clear();
        var file = await db.Set<BaseFileEntity>().Include(f => f.ParentFolder).FirstOrDefaultAsync(f => f.Id == fileId, ct);
        if (file is null)
            return "Cove no longer has this file";
        if (!PathText.Comparer.Equals(PathText.Normalize(file.ParentFolder?.Path), fromFolder) || file.Basename != basename)
            return "the file has moved since the preview";
        if (!File.Exists(from))
            return "the file is missing on disk";
        if (Occupied(to) || await db.Set<BaseFileEntity>().AnyAsync(f => f.Path == to && f.Id != fileId, ct))
            return "a file with that name is already in the new folder";

        Folder folder;
        try
        {
            Directory.CreateDirectory(toFolder);
            folder = await GetOrCreateFolderAsync(toFolder, ct);
            File.Move(from, to, overwrite: false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return $"it couldn't be moved ({ex.Message})";
        }

        try
        {
            file.ParentFolderId = folder.Id;
            file.ParentFolder = folder;
            if (isZip)
                await RenameZipFolderAsync(from, to, ct);
            await db.SaveChangesAsync(ct);
            return null;
        }
        catch (Exception ex) when (ex is DbUpdateException or InvalidOperationException)
        {
            db.ChangeTracker.Clear();
            try { File.Move(to, from, overwrite: false); }
            catch (Exception back) when (back is IOException or UnauthorizedAccessException)
            {
                return $"Cove couldn't save the move ({ex.Message}), and moving it back failed: it is now at {to}";
            }
            return $"Cove couldn't save the move ({ex.Message})";
        }
    }

    /// <summary>The images inside a zip sit in a folder named after the zip; it follows the zip.</summary>
    private async Task RenameZipFolderAsync(string fromZip, string toZip, CancellationToken ct)
    {
        var oldPath = fromZip + ZipFolderSuffix;
        var inner = await db.Set<Folder>().FirstOrDefaultAsync(f => f.Path == oldPath, ct);
        if (inner is null)
            return;
        // Tracked, so Cove recomputes each inner file's stored path when the folder's path changes.
        await db.Set<BaseFileEntity>().Where(f => f.ParentFolderId == inner.Id).LoadAsync(ct);
        inner.Path = toZip + ZipFolderSuffix;
        inner.UpdatedAt = DateTime.UtcNow;
    }

    private async Task<Folder> GetOrCreateFolderAsync(string path, CancellationToken ct)
    {
        var existing = await db.Set<Folder>().FirstOrDefaultAsync(f => f.Path == path, ct);
        if (existing is not null)
            return existing;
        var parentPath = PathText.Parent(path);
        var parentId = parentPath is null ? null
            : await db.Set<Folder>().Where(f => f.Path == parentPath).Select(f => (int?)f.Id).FirstOrDefaultAsync(ct);
        var folder = new Folder { Path = path, ParentFolderId = parentId, ModTime = DateTime.UtcNow };
        db.Set<Folder>().Add(folder);
        await db.SaveChangesAsync(ct); // saved on its own for its id, as Cove's file move does
        return folder;
    }

    /// <summary>
    /// Points the gallery at its new folder, so Cove's scan treats the folder as this gallery's and
    /// doesn't make a second gallery for it. A folder gallery always follows its files; a gallery without
    /// a folder only with <see cref="FolderOptions.LinkGalleryFolder"/>. Never takes a folder another
    /// gallery has. Zip galleries keep their zip.
    /// </summary>
    private async Task LinkFolderAsync(int galleryId, GallerySource source, string target, CancellationToken ct)
    {
        if (source.Zip is not null)
            return;
        db.ChangeTracker.Clear();
        var gallery = await db.Set<Gallery>().FirstOrDefaultAsync(g => g.Id == galleryId, ct);
        var folder = await db.Set<Folder>().FirstOrDefaultAsync(f => f.Path == target, ct);
        if (gallery is null || folder is null || gallery.FolderId == folder.Id)
            return;
        if (gallery.FolderId is null && !options.LinkGalleryFolder)
            return;
        if (await db.Set<Gallery>().AnyAsync(g => g.FolderId == folder.Id && g.Id != galleryId, ct))
            return;
        Journal.Links.Add(new JournalLink(galleryId, gallery.FolderId, folder.Id));
        gallery.FolderId = folder.Id;
        await db.SaveChangesAsync(ct);
        ChangedGalleries.Add(galleryId);
    }

    /// <summary>Deletes <paramref name="folder"/> and then its parents while they are completely empty,
    /// stopping at Cove's library folders and the folders kept below them.</summary>
    private void RemoveIfEmpty(string folder, List<string> removed)
    {
        var current = folder;
        while (current is not null
               && PathText.ContainingRoot(current, libraryRoots) is { } root
               && !PathText.Comparer.Equals(PathText.Normalize(root), current)
               // The folders kept below the library folder (such as a performer folder) stay too.
               && PathText.FirstFolders(current, root, options.KeepFolders + 1) is not null)
        {
            try
            {
                if (!Directory.Exists(current) || Directory.EnumerateFileSystemEntries(current).Any())
                    return;
                Directory.Delete(current);
                removed.Add(current);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return;
            }
            current = PathText.Parent(current);
        }
    }

    /// <summary>Takes back one run: folders are recreated, galleries pointed back, files moved back.
    /// Returns what couldn't be undone.</summary>
    public async Task<(int Moved, List<string> Problems)> UndoAsync(RunJournal run, CancellationToken ct)
    {
        var problems = new List<string>();
        foreach (var folder in Enumerable.Reverse(run.RemovedFolders))
        {
            try { Directory.CreateDirectory(folder); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                problems.Add($"{folder}: couldn't recreate it ({ex.Message})");
            }
        }

        foreach (var link in Enumerable.Reverse(run.Links))
        {
            db.ChangeTracker.Clear();
            var gallery = await db.Set<Gallery>().FirstOrDefaultAsync(g => g.Id == link.GalleryId, ct);
            if (gallery is null || gallery.FolderId != link.NewFolderId)
                continue;
            if (link.OldFolderId is { } oldId && await db.Set<Gallery>().AnyAsync(g => g.FolderId == oldId && g.Id != link.GalleryId, ct))
                continue;
            gallery.FolderId = link.OldFolderId;
            await db.SaveChangesAsync(ct);
            ChangedGalleries.Add(link.GalleryId);
        }

        var moved = 0;
        var emptied = new HashSet<string>(PathText.Comparer);
        foreach (var move in Enumerable.Reverse(run.Moves))
        {
            ct.ThrowIfCancellationRequested();
            if (await MoveAsync(move.FileId, move.IsZip, move.ToFolder, move.FromFolder, move.Basename, ct) is { } reason)
            {
                problems.Add($"{PathText.Join(move.ToFolder, move.Basename)}: {reason}");
                continue;
            }
            moved++;
            emptied.Add(move.ToFolder);
            if (move.IsZip)
            {
                var gallery = await db.Set<GalleryFile>().AsNoTracking().Where(f => f.Id == move.FileId).Select(f => f.GalleryId).FirstOrDefaultAsync(ct);
                if (gallery is { } galleryId)
                    ChangedGalleries.Add(galleryId);
            }
            else
            {
                var owner = await db.Set<ImageFile>().AsNoTracking().Where(f => f.Id == move.FileId).Select(f => f.ImageId).FirstOrDefaultAsync(ct);
                if (owner is { } imageId)
                    ChangedImages.Add(imageId);
            }
        }
        if (options.RemoveEmptyFolders)
            foreach (var folder in emptied)
                RemoveIfEmpty(folder, []);
        return (moved, problems);
    }
}
