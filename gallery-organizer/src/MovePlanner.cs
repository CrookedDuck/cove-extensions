namespace GalleryOrganizer;

/// <summary>One image file outside a zip, as stored in Cove (forward slashes).
/// <paramref name="Galleries"/> counts the galleries its image is in; <paramref name="InGalleryFolder"/>
/// is true when the file sits in the folder of the gallery being moved.</summary>
public sealed record FileRef(int FileId, int? ImageId, string FolderPath, string Basename, int Galleries = 1, bool InGalleryFolder = false);

/// <summary>A gallery and the files that belong to it.</summary>
public sealed record GallerySource(
    GalleryValues Values,
    bool Organized,
    string? FolderPath,
    FileRef? Zip,
    IReadOnlyList<FileRef> Files);

public sealed record PlannedMove(int FileId, int? ImageId, bool IsZip, string FromFolder, string ToFolder, string Basename)
{
    public string From => PathText.Join(FromFolder, Basename);
    public string To => PathText.Join(ToFolder, Basename);
}

public sealed record SkippedFile(int FileId, string Path, string Reason);

/// <summary>What moving one gallery does, or would do. <see cref="Problem"/> is set when the whole gallery is left alone.</summary>
public sealed record GalleryPlan(int GalleryId, string? Name)
{
    public string? Problem { get; init; }
    /// <summary>The folder most of the gallery's files are in now.</summary>
    public string? CurrentFolder { get; init; }
    /// <summary>The template's folder, relative to the library folder.</summary>
    public string RelativeFolder { get; init; } = "";
    /// <summary>Where the files go (the first one, when files from several library folders go to several places).</summary>
    public string? TargetFolder { get; init; }
    public List<PlannedMove> Moves { get; init; } = [];
    public List<SkippedFile> Skipped { get; init; } = [];
    public int AlreadyThere { get; init; }
    public bool SkippedUnorganized { get; init; }
    /// <summary>Left alone because a token the template needs is empty for this gallery.</summary>
    public bool MissingTokens { get; init; }
    /// <summary>Set by the mover: how many of the moves happened (or would, in a dry run).</summary>
    public int Moved { get; set; }
}

/// <summary>Works out where a gallery's files go. Has no Cove dependency and touches no disk itself:
/// <paramref name="occupied"/> answers whether a path is already taken.</summary>
public static class MovePlanner
{
    public static GalleryPlan Plan(GallerySource gallery, FolderOptions options, IReadOnlyList<string> libraryRoots,
        Func<string, bool> occupied)
    {
        var files = new List<(FileRef File, bool IsZip)>();
        if (gallery.Zip is { } zip)
            files.Add((zip, true));
        files.AddRange(gallery.Files.Select(file => (file, false)));
        var current = files.GroupBy(f => PathText.Normalize(f.File.FolderPath), PathText.Comparer)
            .OrderByDescending(g => g.Count()).Select(g => g.Key).FirstOrDefault() ?? PathText.Normalize(gallery.FolderPath);
        var plan = new GalleryPlan(gallery.Values.Id, gallery.Values.Name) { CurrentFolder = current.Length > 0 ? current : null };
        if (options.OnlyOrganizedGalleries && !gallery.Organized)
            return plan with { SkippedUnorganized = true, Problem = "not marked organized" };
        if (FolderTemplate.Validate(options.Template) is { } error)
            return plan with { Problem = error };

        if (options.SkipMissingTokens
            && FolderTemplate.MissingTokens(options.Template, gallery.Values, options) is { Count: > 0 } missing)
            return plan with { MissingTokens = true,
                Problem = "it has no " + string.Join(" and no ", missing.Select(FolderTemplate.Describe).Distinct()) };

        var relative = FolderTemplate.RenderPath(options.Template, gallery.Values, options);
        if (relative.Length == 0)
            return plan with { Problem = "the template gives no folder name for this gallery" };

        var under = PathText.Normalize(options.Under);

        var moves = new List<PlannedMove>();
        var skipped = new List<SkippedFile>();
        var claimed = new HashSet<string>(PathText.Comparer);
        var already = 0;
        string? firstTarget = null;
        foreach (var (file, isZip) in files.OrderBy(f => f.File.Basename, StringComparer.OrdinalIgnoreCase).ThenBy(f => f.File.FileId))
        {
            var from = PathText.Normalize(file.FolderPath);
            var path = PathText.Join(from, file.Basename);
            // An image in several galleries moves with the gallery whose folder it is in, and only with that one.
            if (!isZip && file.Galleries > 1 && !file.InGalleryFolder)
            {
                skipped.Add(new SkippedFile(file.FileId, path, $"the image is in {file.Galleries} galleries"));
                continue;
            }
            var library = PathText.ContainingRoot(from, libraryRoots);
            var root = under.Length > 0 ? under : library;
            if (root is null)
            {
                skipped.Add(new SkippedFile(file.FileId, path, "it isn't inside one of Cove's library folders"));
                continue;
            }
            if (options.KeepFolders > 0)
            {
                // Keep the first folders below the library folder, such as a performer folder, and start there.
                var kept = library is null ? null : PathText.FirstFolders(from, library, options.KeepFolders);
                if (kept is null)
                {
                    skipped.Add(new SkippedFile(file.FileId, path, library is null
                        ? "it isn't inside one of Cove's library folders"
                        : $"it isn't {options.KeepFolders} folder{(options.KeepFolders == 1 ? "" : "s")} deep inside the library folder"));
                    continue;
                }
                root = PathText.Join(root, kept);
            }
            var to = PathText.Join(root, relative);
            firstTarget ??= to;
            if (PathText.Comparer.Equals(from, to))
            {
                already++;
                claimed.Add(path);
                continue;
            }
            var target = PathText.Join(to, file.Basename);
            if (!claimed.Add(target))
            {
                skipped.Add(new SkippedFile(file.FileId, path, "another file of this gallery has the same name"));
                continue;
            }
            if (occupied(target))
            {
                skipped.Add(new SkippedFile(file.FileId, path, "a file with that name is already in the new folder"));
                continue;
            }
            moves.Add(new PlannedMove(file.FileId, file.ImageId, isZip, from, to, file.Basename));
        }

        return plan with
        {
            RelativeFolder = relative,
            TargetFolder = firstTarget,
            Moves = moves,
            Skipped = skipped,
            AlreadyThere = already,
            Problem = files.Count == 0 ? "the gallery has no image files" : null,
        };
    }
}

/// <summary>Cove's stored paths use forward slashes. Compares like the file system: case-insensitive on Windows and macOS.</summary>
public static class PathText
{
    public static readonly StringComparer Comparer =
        OperatingSystem.IsWindows() || OperatingSystem.IsMacOS() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

    private static StringComparison Comparison =>
        OperatingSystem.IsWindows() || OperatingSystem.IsMacOS() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

    public static string Normalize(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return "";
        var p = path.Trim().Replace('\\', '/');
        return p.Length > 1 ? p.TrimEnd('/') : p;
    }

    public static string Join(string folder, string name)
    {
        if (folder.Length == 0) return name;
        return folder.EndsWith('/') ? folder + name : folder + "/" + name;
    }

    public static string Name(string path)
    {
        var p = Normalize(path);
        var slash = p.LastIndexOf('/');
        return slash >= 0 ? p[(slash + 1)..] : p;
    }

    public static string? Parent(string path)
    {
        var p = Normalize(path);
        var slash = p.LastIndexOf('/');
        if (slash < 0) return null;
        return slash == 0 ? "/" : p[..slash];
    }

    /// <summary>True when <paramref name="path"/> is <paramref name="root"/> or inside it.</summary>
    public static bool IsInside(string path, string root)
    {
        var p = Normalize(path);
        var r = Normalize(root);
        if (r.Length == 0) return false;
        if (string.Equals(p, r, Comparison)) return true;
        var prefix = r.EndsWith('/') ? r : r + "/";
        return p.StartsWith(prefix, Comparison);
    }

    /// <summary>The first <paramref name="count"/> folder names of <paramref name="path"/> below
    /// <paramref name="root"/>, joined with <c>/</c>, or null when it isn't that deep.</summary>
    public static string? FirstFolders(string path, string root, int count)
    {
        var p = Normalize(path);
        var r = Normalize(root);
        if (!IsInside(p, r) || p.Length <= r.Length)
            return null;
        var parts = p[r.Length..].Trim('/').Split('/', StringSplitOptions.RemoveEmptyEntries);
        return parts.Length < count ? null : string.Join("/", parts.Take(count));
    }

    /// <summary>The longest library folder that holds <paramref name="path"/>, or null.</summary>
    public static string? ContainingRoot(string path, IEnumerable<string> roots)
        => roots.Select(Normalize).Where(r => r.Length > 0 && IsInside(path, r)).OrderByDescending(r => r.Length).FirstOrDefault();
}
