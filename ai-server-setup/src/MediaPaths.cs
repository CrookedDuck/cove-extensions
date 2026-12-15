namespace AiServerSetup;

/// <summary>One AI Core path mapping: Cove's path prefix and what the AI server should open instead.</summary>
public sealed record PathMapping(string FromPrefix, string ToPrefix);

/// <summary>
/// Turns Cove's library folders into AI Core path mappings that point at this extension's media
/// endpoint, and turns a request to that endpoint back into the Cove path it stands for.
/// Each library folder gets a number (its place in the saved list), so a URL never has to carry a
/// drive letter or a leading slash: <c>{base}/0/sub/folder/file.mp4</c>.
/// </summary>
public static class MediaPaths
{
    /// <summary>Cove's form of a folder path: forward slashes, no trailing slash (but "/" and "C:/" stay).</summary>
    public static string NormalizeRoot(string path)
    {
        var p = (path ?? string.Empty).Trim().Replace('\\', '/');
        while (p.Length > 1 && p.EndsWith('/') && !(p.Length == 3 && p[1] == ':'))
            p = p[..^1];
        if (p.Length == 2 && p[1] == ':')
            p += "/";
        return p;
    }

    /// <summary>The distinct library folders, in Cove's order.</summary>
    public static List<string> DistinctRoots(IEnumerable<string> paths)
    {
        var result = new List<string>();
        foreach (var path in paths)
        {
            var root = NormalizeRoot(path);
            if (root.Length > 0 && !result.Contains(root, StringComparer.OrdinalIgnoreCase))
                result.Add(root);
        }
        return result;
    }

    public static List<PathMapping> BuildMappings(IReadOnlyList<string> roots, string mediaBaseUrl)
    {
        var baseUrl = mediaBaseUrl.TrimEnd('/');
        return roots.Select((root, index) => new PathMapping(root, $"{baseUrl}/{index}")).ToList();
    }

    /// <summary>
    /// The Cove path a media request stands for, or null when the folder number is unknown or the rest
    /// tries to leave the folder. <paramref name="rest"/> is the decoded path after the folder number;
    /// <paramref name="rawQuery"/> is the request's query string, because ffmpeg does not encode a
    /// '?' in a file name, so the part of the name after it arrives as the query.
    /// </summary>
    public static string? Resolve(IReadOnlyList<string> roots, int index, string? rest, string? rawQuery)
    {
        if (index < 0 || index >= roots.Count)
            return null;
        var tail = (rest ?? string.Empty).Replace('\\', '/').TrimStart('/');
        if (!string.IsNullOrEmpty(rawQuery))
        {
            var query = rawQuery.StartsWith('?') ? rawQuery[1..] : rawQuery;
            tail += "?" + Uri.UnescapeDataString(query);
        }
        if (tail.Length == 0)
            return null;
        if (tail.Split('/').Any(part => part is ".." or "."))
            return null;
        var root = roots[index];
        return root.EndsWith('/') ? root + tail : root + "/" + tail;
    }
}
