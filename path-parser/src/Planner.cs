using System.Linq.Expressions;
using Cove.Core.Entities;
using Cove.Core.Enums;
using Microsoft.EntityFrameworkCore;

namespace PathParser;

public sealed record FieldChange(string Field, string? From, string? To);

/// <summary>What the path says should change on one image or gallery.</summary>
public sealed record ItemPlan(
    string Kind,
    int Id,
    string Path,
    string? CurrentTitle,
    IReadOnlyList<FieldChange> Changes,
    string? Title,
    string? Date,
    int? DatePrecision,
    int? StudioId,
    IReadOnlyList<int> AddPerformerIds)
{
    /// <summary>"change", "unchanged", "noscan" or "organized", for the preview's tabs.</summary>
    public string Status { get; init; } = "change";

    /// <summary>The performer folder, when Cove has no performer of that name.</summary>
    public string? UnknownPerformer { get; init; }
}

public sealed record UnknownPerformer(string Name, int Count);

public sealed record TestSegment(string Text, bool IsFile, int? Rule, string? Date, string? Studio, IReadOnlyList<string> Performers, string? Title);

/// <summary>What the rules read from a path typed into the settings page.</summary>
public sealed record TestResult(
    bool Located,
    string? PerformerFolder,
    string? UnknownPerformer,
    string? Title,
    string? Date,
    string? Studio,
    IReadOnlyList<string> Performers,
    IReadOnlyList<TestSegment> Segments);

/// <param name="Rows">The items that change, which Apply writes.</param>
/// <param name="Items">Every item read, changing or not, for the preview.</param>
public sealed record PlanPage(
    string Kind,
    IReadOnlyList<ItemPlan> Rows,
    IReadOnlyList<ItemPlan> Items,
    int? NextCursor,
    int Scanned,
    int SkippedNoScan,
    int SkippedOrganized,
    int Unchanged,
    IReadOnlyList<UnknownPerformer> UnknownPerformers);

/// <summary>
/// Reads images and galleries below a performers folder from Cove's database, works out what their
/// paths say, and writes it back.
/// </summary>
public sealed class Planner
{
    public const int MaxPageSize = 500;

    private readonly DbContext _db;
    private readonly PathParserOptions _options;
    private AnalyzerSettings _settings;
    private readonly NoScanFolders _noScan;
    private NameIndex? _performers;
    private NameIndex? _studios;
    private Dictionary<int, string>? _studioNames;

    public Planner(DbContext db, PathParserOptions options, NoScanFolders? noScan = null)
    {
        _db = db;
        _options = options;
        _settings = options.ToAnalyzerSettings();
        _noScan = noScan ?? new NoScanFolders(options.NoScanFile);
    }

    public static ItemKind ParseKind(string? kind) => kind?.Trim().ToLowerInvariant() switch
    {
        "image" or "images" => ItemKind.Image,
        "gallery" or "galleries" => ItemKind.Gallery,
        _ => throw new ArgumentException("kind must be \"image\" or \"gallery\"."),
    };

    public static string KindName(ItemKind kind) => kind == ItemKind.Image ? "image" : "gallery";

    /// <summary>Plans the next page of items after <paramref name="cursor"/>.</summary>
    public async Task<PlanPage> PlanPageAsync(ItemKind kind, int cursor, int limit, CancellationToken ct)
    {
        limit = Math.Clamp(limit, 1, MaxPageSize);
        var ids = kind == ItemKind.Image
            ? await NextImageIdsAsync(cursor, limit, ct)
            : await NextGalleryIdsAsync(cursor, limit, ct);
        var page = await PlanIdsAsync(kind, ids, ct);
        return page with { NextCursor = ids.Count == limit ? ids[^1] : null };
    }

    /// <summary>Plans the given items. Ids that are not below a performers folder are left out.</summary>
    public async Task<PlanPage> PlanIdsAsync(ItemKind kind, IReadOnlyList<int> ids, CancellationToken ct)
    {
        await LoadNamesAsync(ct);
        var rows = new List<ItemPlan>();
        var items = new List<ItemPlan>();
        var unknown = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        int noScan = 0, organized = 0, unchanged = 0, scanned = 0;

        foreach (var item in await LoadItemsAsync(kind, ids, ct))
        {
            var context = PathAnalyzer.Locate(item.Path, item.IsFile, _options.PerformerRoots);
            if (context is null)
                continue;
            scanned++;

            var folder = item.IsFile ? ParentOf(item.Path) : item.Path;
            if (_noScan.Blocks(folder, context.RootPath))
            {
                noScan++;
                items.Add(Skipped(kind, item, "noscan"));
                continue;
            }
            if (_options.SkipOrganized && item.Organized)
            {
                organized++;
                items.Add(Skipped(kind, item, "organized"));
                continue;
            }

            var proposal = PathAnalyzer.Propose(context, kind, _performers!, _studios!, _settings);
            if (proposal.UnknownPerformerFolder is { } name)
                unknown[name] = unknown.GetValueOrDefault(name) + 1;

            var plan = Diff(kind, item, proposal) with { UnknownPerformer = proposal.UnknownPerformerFolder };
            if (plan.Changes.Count == 0)
            {
                unchanged++;
                plan = plan with { Status = "unchanged" };
            }
            else
            {
                rows.Add(plan);
            }
            items.Add(plan);
        }

        return new PlanPage(
            KindName(kind),
            rows,
            items,
            null,
            scanned,
            noScan,
            organized,
            unchanged,
            unknown.Select(pair => new UnknownPerformer(pair.Key, pair.Value)).OrderBy(entry => entry.Name).ToList());
    }

    /// <summary>Reads a path the way a preview would, without looking it up in the library.</summary>
    public async Task<TestResult> TestAsync(string path, ItemKind kind, CancellationToken ct)
    {
        await LoadNamesAsync(ct);
        var normalized = (path ?? string.Empty).Trim().Replace('\\', '/').TrimEnd('/');
        var isFile = kind == ItemKind.Image || System.IO.Path.HasExtension(normalized.Split('/')[^1]);
        var context = PathAnalyzer.Locate(normalized, isFile, _options.PerformerRoots);
        if (context is null)
            return new TestResult(false, null, null, null, null, null, [], []);
        var proposal = PathAnalyzer.Propose(context, kind, _performers!, _studios!, _settings);
        return new TestResult(
            true,
            context.PerformerFolder,
            proposal.UnknownPerformerFolder,
            proposal.Title,
            proposal.Date?.ToString(),
            proposal.Studio?.Name,
            proposal.Performers.Select(performer => performer.Name).ToList(),
            proposal.Segments.Select(segment => new TestSegment(
                segment.Text,
                segment.IsFile,
                segment.Info.Rule,
                segment.Info.Date?.ToString(),
                segment.Info.Studio?.Name,
                segment.Info.Performers.Select(performer => performer.Name).ToList(),
                segment.Info.Title.Length > 0 ? segment.Info.Title : null)).ToList());
    }

    /// <summary>Writes the planned changes. Returns the ids that changed.</summary>
    public async Task<IReadOnlyList<int>> ApplyAsync(ItemKind kind, IReadOnlyList<ItemPlan> plans, CancellationToken ct)
    {
        var byId = plans.Where(plan => plan.Changes.Count > 0).ToDictionary(plan => plan.Id);
        if (byId.Count == 0)
            return [];
        var ids = byId.Keys.ToList();
        var changed = new List<int>();

        if (kind == ItemKind.Image)
        {
            var images = await _db.Set<Image>()
                .Include(image => image.ImagePerformers)
                .Where(image => ids.Contains(image.Id))
                .ToListAsync(ct);
            foreach (var image in images)
            {
                var plan = byId[image.Id];
                if (plan.Title is not null) image.Title = plan.Title;
                if (plan.Date is not null) (image.Date, image.DatePrecision) = (ParseDate(plan), (DatePrecision)plan.DatePrecision!.Value);
                if (plan.StudioId is not null) image.StudioId = plan.StudioId;
                foreach (var performerId in plan.AddPerformerIds)
                    if (image.ImagePerformers.All(link => link.PerformerId != performerId))
                        image.ImagePerformers.Add(new ImagePerformer { ImageId = image.Id, PerformerId = performerId });
                image.UpdatedAt = DateTime.UtcNow;
                changed.Add(image.Id);
            }
        }
        else
        {
            var galleries = await _db.Set<Gallery>()
                .Include(gallery => gallery.GalleryPerformers)
                .Where(gallery => ids.Contains(gallery.Id))
                .ToListAsync(ct);
            foreach (var gallery in galleries)
            {
                var plan = byId[gallery.Id];
                if (plan.Title is not null) gallery.Title = plan.Title;
                if (plan.Date is not null) (gallery.Date, gallery.DatePrecision) = (ParseDate(plan), (DatePrecision)plan.DatePrecision!.Value);
                if (plan.StudioId is not null) gallery.StudioId = plan.StudioId;
                foreach (var performerId in plan.AddPerformerIds)
                    if (gallery.GalleryPerformers.All(link => link.PerformerId != performerId))
                        gallery.GalleryPerformers.Add(new GalleryPerformer { GalleryId = gallery.Id, PerformerId = performerId });
                gallery.UpdatedAt = DateTime.UtcNow;
                changed.Add(gallery.Id);
            }
        }

        await _db.SaveChangesAsync(ct);
        return changed;
    }

    private static ItemPlan Skipped(ItemKind kind, LoadedItem item, string status)
        => new(KindName(kind), item.Id, item.Path, item.Title, [], null, null, null, null, []) { Status = status };

    /// <summary>How many items sit below a performers folder: what a full preview reads.</summary>
    public async Task<int> CountAsync(ItemKind kind, CancellationToken ct)
    {
        if (kind == ItemKind.Image)
            return await _db.Set<ImageFile>().AsNoTracking()
                .Where(file => file.ImageId != null)
                .Where(PathContainsAny<ImageFile>(file => file.Path))
                .Select(file => file.ImageId!.Value)
                .Distinct()
                .CountAsync(ct);
        var folders = await _db.Set<Gallery>().AsNoTracking()
            .Where(gallery => gallery.Folder != null)
            .Where(PathContainsAny<Gallery>(gallery => gallery.Folder!.Path))
            .CountAsync(ct);
        var zips = await _db.Set<GalleryFile>().AsNoTracking()
            .Where(file => file.GalleryId != null && file.Gallery!.Folder == null)
            .Where(PathContainsAny<GalleryFile>(file => file.Path))
            .Select(file => file.GalleryId!.Value)
            .Distinct()
            .CountAsync(ct);
        return folders + zips;
    }

    private static DateOnly ParseDate(ItemPlan plan)
    {
        var padded = plan.DatePrecision switch
        {
            (int)DateGrain.Year => plan.Date + "-01-01",
            (int)DateGrain.Month => plan.Date + "-01",
            _ => plan.Date,
        };
        return DateOnly.ParseExact(padded!, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
    }

    private ItemPlan Diff(ItemKind kind, LoadedItem item, PathProposal proposal)
    {
        var changes = new List<FieldChange>();
        string? title = null, date = null;
        int? precision = null, studioId = null;
        var addPerformers = new List<int>();

        if (_options.SetTitle && proposal.Title is { } newTitle)
        {
            var current = item.Title;
            var isDefault = string.IsNullOrWhiteSpace(current) || string.Equals(current.Trim(), item.DefaultTitle, StringComparison.Ordinal);
            if ((isDefault || _options.Overwrite) && !string.Equals(current, newTitle, StringComparison.Ordinal))
            {
                title = newTitle;
                changes.Add(new FieldChange("title", current, newTitle));
            }
        }

        if (_options.SetDate && proposal.Date is { } newDate)
        {
            var current = item.Date is { } value ? new PathDate(value, (DateGrain)(int)item.DatePrecision) : null;
            if ((current is null || _options.Overwrite) && current != newDate)
            {
                date = newDate.ToString();
                precision = (int)newDate.Grain;
                changes.Add(new FieldChange("date", current?.ToString(), date));
            }
        }

        if (_options.SetStudio && proposal.Studio is { } studio)
        {
            if ((item.StudioId is null || _options.Overwrite) && item.StudioId != studio.Id)
            {
                studioId = studio.Id;
                changes.Add(new FieldChange("studio", item.StudioId is { } id ? _studioNames!.GetValueOrDefault(id, $"#{id}") : null, studio.Name));
            }
        }

        if (_options.SetPerformers)
        {
            foreach (var performer in proposal.Performers)
            {
                if (item.PerformerIds.Contains(performer.Id))
                    continue;
                addPerformers.Add(performer.Id);
                changes.Add(new FieldChange("performer", null, performer.Name));
            }
        }

        return new ItemPlan(KindName(kind), item.Id, item.Path, item.Title, changes, title, date, precision, studioId, addPerformers);
    }

    private sealed record LoadedItem(
        int Id,
        string Path,
        bool IsFile,
        string? Title,
        string DefaultTitle,
        DateOnly? Date,
        DatePrecision DatePrecision,
        int? StudioId,
        int[] PerformerIds,
        bool Organized);

    private async Task<List<LoadedItem>> LoadItemsAsync(ItemKind kind, IReadOnlyList<int> ids, CancellationToken ct)
    {
        if (ids.Count == 0)
            return [];
        var idList = ids.ToList();
        if (kind == ItemKind.Image)
        {
            var images = await _db.Set<Image>().AsNoTracking()
                .Where(image => idList.Contains(image.Id))
                .Select(image => new
                {
                    image.Id, image.Title, image.Date, image.DatePrecision, image.StudioId, image.PerformerIds, image.Organized,
                    Paths = image.Files.OrderBy(file => file.Id).Select(file => file.Path).ToList(),
                })
                .ToListAsync(ct);
            return images
                .Select(image =>
                {
                    // An image with several files is read from the first one below a performers folder.
                    var path = image.Paths.FirstOrDefault(candidate => PathAnalyzer.Locate(candidate, true, _options.PerformerRoots) is not null)
                        ?? image.Paths.FirstOrDefault() ?? string.Empty;
                    return new LoadedItem(image.Id, path, true, image.Title, Stem(path), image.Date, image.DatePrecision,
                        image.StudioId, image.PerformerIds, image.Organized);
                })
                .Where(item => item.Path.Length > 0)
                .OrderBy(item => item.Id)
                .ToList();
        }

        var galleries = await _db.Set<Gallery>().AsNoTracking()
            .Where(gallery => idList.Contains(gallery.Id))
            .Select(gallery => new
            {
                gallery.Id, gallery.Title, gallery.Date, gallery.DatePrecision, gallery.StudioId, gallery.PerformerIds, gallery.Organized,
                FolderPath = gallery.Folder != null ? gallery.Folder.Path : null,
                ZipPaths = gallery.Files.OrderBy(file => file.Id).Select(file => file.Path).ToList(),
            })
            .ToListAsync(ct);
        return galleries
            .Select(gallery =>
            {
                var isFile = gallery.FolderPath is null;
                var path = (gallery.FolderPath ?? gallery.ZipPaths.FirstOrDefault() ?? string.Empty).Replace('\\', '/').TrimEnd('/');
                var defaultTitle = isFile ? Stem(path) : path[(path.LastIndexOf('/') + 1)..];
                return new LoadedItem(gallery.Id, path, isFile, gallery.Title, defaultTitle, gallery.Date, gallery.DatePrecision,
                    gallery.StudioId, gallery.PerformerIds, gallery.Organized);
            })
            .Where(item => item.Path.Length > 0)
            .OrderBy(item => item.Id)
            .ToList();
    }

    private async Task<List<int>> NextImageIdsAsync(int cursor, int limit, CancellationToken ct)
        => await _db.Set<ImageFile>().AsNoTracking()
            .Where(file => file.ImageId != null && file.ImageId > cursor)
            .Where(PathContainsAny<ImageFile>(file => file.Path))
            .Select(file => file.ImageId!.Value)
            .Distinct()
            .OrderBy(id => id)
            .Take(limit)
            .ToListAsync(ct);

    private async Task<List<int>> NextGalleryIdsAsync(int cursor, int limit, CancellationToken ct)
    {
        var folderGalleries = await _db.Set<Gallery>().AsNoTracking()
            .Where(gallery => gallery.Id > cursor && gallery.Folder != null)
            .Where(PathContainsAny<Gallery>(gallery => gallery.Folder!.Path))
            .OrderBy(gallery => gallery.Id)
            .Select(gallery => gallery.Id)
            .Take(limit)
            .ToListAsync(ct);
        var zipGalleries = await _db.Set<GalleryFile>().AsNoTracking()
            .Where(file => file.GalleryId != null && file.GalleryId > cursor)
            .Where(PathContainsAny<GalleryFile>(file => file.Path))
            .Select(file => file.GalleryId!.Value)
            .Distinct()
            .OrderBy(id => id)
            .Take(limit)
            .ToListAsync(ct);
        return folderGalleries.Concat(zipGalleries).Distinct().Order().Take(limit).ToList();
    }

    /// <summary>The path contains "/performers/" (for any configured root), without case.</summary>
    private Expression<Func<T, bool>> PathContainsAny<T>(Expression<Func<T, string>> selector)
    {
        var parameter = selector.Parameters[0];
        var lowered = Expression.Call(selector.Body, typeof(string).GetMethod(nameof(string.ToLower), Type.EmptyTypes)!);
        var contains = typeof(string).GetMethod(nameof(string.Contains), [typeof(string)])!;
        Expression? body = null;
        foreach (var root in _options.PerformerRoots)
        {
            var pattern = "/" + root.ToLowerInvariant() + "/";
            Expression test = Expression.Call(lowered, contains, Expression.Constant(pattern));
            body = body is null ? test : Expression.OrElse(body, test);
        }
        return Expression.Lambda<Func<T, bool>>(body ?? Expression.Constant(false), parameter);
    }

    private async Task LoadNamesAsync(CancellationToken ct)
    {
        if (_performers is not null)
            return;

        var performers = await _db.Set<Performer>().AsNoTracking()
            .Select(performer => new { performer.Id, performer.Name, Aliases = performer.Aliases.Select(alias => alias.Alias).ToList() })
            .ToListAsync(ct);
        var studios = await _db.Set<Studio>().AsNoTracking()
            .Select(studio => new { studio.Id, studio.Name, Aliases = studio.Aliases.Select(alias => alias.Alias).ToList() })
            .ToListAsync(ct);

        _performers = new NameIndex(performers.Select(p => new NamedEntity(p.Id, p.Name, p.Aliases)));
        _studios = new NameIndex(studios.Select(s => new NamedEntity(s.Id, s.Name, s.Aliases)));
        _studioNames = studios.ToDictionary(s => s.Id, s => s.Name);

        if (_options.SplitJoined)
        {
            // Names Cove knows count as words when a run-together name is split, so
            // "weddingsusanrose" keeps "Susan Rose" together and finds the performer.
            var tags = await _db.Set<Tag>().AsNoTracking()
                .Select(tag => new { tag.Name, Aliases = tag.Aliases.Select(alias => alias.Alias).ToList() })
                .ToListAsync(ct);
            var names = performers.SelectMany(p => p.Aliases.Prepend(p.Name))
                .Concat(studios.SelectMany(s => s.Aliases.Prepend(s.Name)))
                .Concat(tags.SelectMany(t => t.Aliases.Prepend(t.Name)));
            _settings = _options.ToAnalyzerSettings(new WordSplitter(names));
        }
    }

    private static string ParentOf(string path)
    {
        var normalized = path.Replace('\\', '/');
        var index = normalized.LastIndexOf('/');
        return index <= 0 ? normalized : normalized[..index];
    }

    private static string Stem(string path)
        => System.IO.Path.GetFileNameWithoutExtension(path.Replace('\\', '/').Split('/')[^1]);
}

/// <summary>
/// Answers whether a folder, or any folder above it up to the library root, holds the .noscan
/// marker. Each folder is checked on disk once per run.
/// </summary>
public sealed class NoScanFolders(string fileName)
{
    private readonly Dictionary<string, bool> _marked = new(StringComparer.Ordinal);

    public bool Blocks(string folder, string stopAt)
    {
        if (string.IsNullOrWhiteSpace(fileName))
            return false;
        var current = folder.Replace('\\', '/').TrimEnd('/');
        var stop = stopAt.Replace('\\', '/').TrimEnd('/');
        while (current.Length > 0)
        {
            if (!_marked.TryGetValue(current, out var marked))
            {
                marked = SafeExists(current + "/" + fileName);
                _marked[current] = marked;
            }
            if (marked)
                return true;
            if (string.Equals(current, stop, StringComparison.Ordinal))
                break;
            var index = current.LastIndexOf('/');
            if (index <= 0)
                break;
            current = current[..index];
        }
        return false;
    }

    private static bool SafeExists(string path)
    {
        try
        {
            return File.Exists(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }
}
