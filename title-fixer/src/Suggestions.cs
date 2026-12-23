using System.Globalization;
using System.Text.RegularExpressions;
using PathParser;

namespace TitleFixer;

/// <summary>A title to offer. Source: "inside" (the title stored in the video file), "file", "url", "folder" or "people".</summary>
public sealed record Suggestion(string Source, string Title);

/// <summary>What is known about a video when suggesting a title.</summary>
public sealed record Clues(
    string? FileName, string? EmbeddedTitle, IReadOnlyList<string> Urls, string? Folder, int VideosInFolder,
    IReadOnlyList<string> Performers, string? Studio, string? Date);

/// <summary>Makes readable titles from what is known about a video. Has no Cove dependency.</summary>
public static partial class Suggestions
{
    /// <summary>A folder with more videos than this is a collection, so its name comes last.</summary>
    public const int OwnFolder = 3;

    private static readonly HashSet<string> GenericFolders = new(StringComparer.Ordinal)
    {
        "videos", "video", "movies", "movie", "clips", "clip", "downloads", "download", "media", "data", "files", "new", "newfolder", "misc",
        "other", "unsorted", "sorted", "temp", "tmp", "incoming", "complete", "completed", "library", "stash", "cove", "scenes", "performers",
        "studios", "all", "old", "todo", "import", "inbox", "mnt", "home", "nas", "share", "content", "desktop",
    };

    private static readonly HashSet<string> Minor = new(StringComparer.OrdinalIgnoreCase)
    {
        "a", "an", "and", "as", "at", "but", "by", "for", "in", "of", "on", "or", "the", "to", "with",
    };

    [GeneratedRegex(@"\[[^\]]*\]|\{[^}]*\}|\([^)]*\)")]
    private static partial Regex Bracketed();

    [GeneratedRegex(@"(?<!\d)(?:(?:19|20)\d{2}|\d{2})[ ._-](?:0[1-9]|1[0-2])[ ._-](?:0[1-9]|[12]\d|3[01])(?!\d)|(?<!\d)(?:19|20)\d{2}(?:0[1-9]|1[0-2])(?:0[1-9]|[12]\d|3[01])(?!\d)")]
    private static partial Regex Date();

    [GeneratedRegex(@"[\p{L}\p{Nd}]+")]
    private static partial Regex Chunk();

    [GeneratedRegex(@"(?<=\p{Ll})(?=\p{Lu}\p{Ll})")]
    private static partial Regex CamelBoundary();

    [GeneratedRegex(@"\s+")]
    private static partial Regex Spaces();

    [GeneratedRegex(@"(?:\s+[-–|~,]+(?=\s|$))+")]
    private static partial Regex Dashes();

    public static List<Suggestion> For(Clues clues)
    {
        var list = new List<Suggestion>();
        var stem = clues.FileName is null ? null : TitleJudge.StemOf(clues.FileName);

        if (Embedded(clues.EmbeddedTitle, stem) is { } inside)
            Add(list, "inside", inside);
        if (stem is not null)
            Add(list, "file", Tidy(stem));
        foreach (var url in clues.Urls)
            if (Slug(url) is { } slug)
                Add(list, "url", slug);
        if (Folder(clues) is { } folder)
            Add(list, "folder", folder);
        if (clues.Performers.Count > 0)
        {
            var names = clues.Performers.Count == 1
                ? clues.Performers[0]
                : string.Join(", ", clues.Performers.Take(clues.Performers.Count - 1)) + " & " + clues.Performers[^1];
            Add(list, "people", names + (clues.Studio is { Length: > 0 } studio ? " - " + studio : clues.Date is { Length: > 0 } date ? " - " + date : ""));
        }
        return list;
    }

    /// <summary>The suggestion good enough to fill in unasked: any but a shared folder's name or a list of performers.</summary>
    public static string? Prefill(IReadOnlyList<Suggestion> suggestions, int videosInFolder) =>
        suggestions.FirstOrDefault(s => s.Source is "inside" or "file" or "url" || (s.Source == "folder" && videosInFolder <= OwnFolder))?.Title;

    private static void Add(List<Suggestion> list, string source, string? title)
    {
        if (!string.IsNullOrWhiteSpace(title) && !list.Any(s => TitleJudge.Compact(s.Title) == TitleJudge.Compact(title)))
            list.Add(new Suggestion(source, title));
    }

    private static string? Embedded(string? title, string? stem)
    {
        title = title is null ? null : Spaces().Replace(title, " ").Trim();
        if (title is null || title.Length is < 3 or > 200 || title.Contains("://") || TitleJudge.Site().IsMatch(title))
            return null;
        if (stem is not null && TitleJudge.Compact(title) == TitleJudge.Compact(stem))
            return null;
        return TitleJudge.Read(title) switch
        {
            TitleKind.Random => null,
            TitleKind.Untidy => Tidy(title),
            _ => title,
        };
    }

    private static string? Slug(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri))
            return null;
        // The longest readable part of the path is the title in nearly every site's addresses.
        return uri.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries)
            .Select(part => Tidy(TitleJudge.StemOf(part)))
            .Where(part => part is not null && part.Contains(' '))
            .MaxBy(part => part!.Length);
    }

    private static string? Folder(Clues clues)
    {
        if (string.IsNullOrWhiteSpace(clues.Folder))
            return null;
        var key = TitleJudge.Compact(clues.Folder);
        if (GenericFolders.Contains(key) || clues.Performers.Append(clues.Studio ?? "").Any(n => TitleJudge.Compact(n) == key))
            return null;
        return Tidy(clues.Folder);
    }

    /// <summary>A readable title from a file name, or null when there are no words in it.</summary>
    public static string? Tidy(string name)
    {
        var text = name.Trim();
        if (text.Contains('%'))
            text = Uri.UnescapeDataString(text);
        if (TitleJudge.Read(text) == TitleKind.Random)
            return null;

        text = TitleJudge.Site().Replace(text, " ");
        text = Bracketed().Replace(text, m => KeepBracket(m.Value[1..^1]) ? m.Value : " ");
        text = Date().Replace(text, " ");

        // Everything after the resolution or codec is the release's label: "Name.1080p.WEB.x264-GROUP".
        foreach (Match chunk in Chunk().Matches(text))
            if (TitleJudge.IsTechnical(chunk.Value) && TitleJudge.Read(text[..chunk.Index]) != TitleKind.Random)
            {
                text = text[..chunk.Index];
                break;
            }

        var spaced = text.Trim().Contains(' ');
        text = text.Replace('_', ' ').Replace('+', ' ');
        if (!spaced || Regex.IsMatch(text, @"\S\.\S+\.\S"))
            text = Regex.Replace(text, @"\.(?!\d)|(?<!\d)\.", " ");
        if (!spaced)
            text = Regex.Replace(text, @"(?<=[\p{L}\p{Nd}])-(?=[\p{L}\p{Nd}])", " ");
        text = CamelBoundary().Replace(text, " ");
        text = Chunk().Replace(text, m => TitleJudge.IsTechnical(m.Value) || TitleJudge.IsNoise(m.Value) ? "" : m.Value);
        if (!spaced)
            text = ToolEnds(text);
        text = Regex.Replace(text, @"\(\s*\)|\[\s*\]|\{\s*\}", " ");
        text = WordSplitter.Default.SplitText(text);
        text = Dashes().Replace(text, m => m.Value.Contains(',') ? "," : " -");
        text = Spaces().Replace(text, " ").Trim(' ', '-', '–', '|', '~', ',', '.', '_');
        if (text.Length < 2 || !text.Any(char.IsLetter))
            return null;
        return !text.Any(char.IsLower) || !text.Any(char.IsUpper) ? Capitalise(text) : text;
    }

    /// <summary>Drops what a tool put around the name, long numbers included: "decrypt 793765 Red Dress decrypted output".</summary>
    private static string ToolEnds(string text)
    {
        var words = text.Split(' ', StringSplitOptions.RemoveEmptyEntries).ToList();
        static bool Drop(string word) => TitleJudge.IsEmpty(word) || (word.Length >= 5 && word.All(char.IsDigit));
        // "Final" or "part" alone at an end can belong to the title, so only names a tool has marked are cut.
        if (!words.Any(w => ToolMarks().IsMatch(w)))
            return text;
        while (words.Count > 0 && Drop(words[0]))
            words.RemoveAt(0);
        while (words.Count > 0 && Drop(words[^1]))
            words.RemoveAt(words.Count - 1);
        return string.Join(' ', words);
    }

    [GeneratedRegex("^(?:output|(?:en|de)crypt(?:ed)?|(?:en|de|trans)coded?|convert(?:ed)?|compressed|processed|remuxed|merged)$", RegexOptions.IgnoreCase)]
    private static partial Regex ToolMarks();

    /// <summary>Keeps "(Part 2)" and "(Director's Cut)", drops ids, resolutions, copy numbers and site names.</summary>
    private static bool KeepBracket(string inside)
    {
        if (TitleJudge.Site().IsMatch(inside))
            return false;
        var chunks = Chunk().Matches(inside).Select(m => m.Value).ToList();
        return chunks.Any(c => c.Any(char.IsLetter)) && !chunks.Any(c => TitleJudge.IsTechnical(c) || TitleJudge.IsNoise(c));
    }

    private static string Capitalise(string text)
    {
        var words = text.Split(' ');
        for (var i = 0; i < words.Length; i++)
        {
            var word = words[i].ToLower(CultureInfo.InvariantCulture);
            var at = word.AsSpan().IndexOfAnyExcept("([{\"'");
            if (at >= 0 && (i == 0 || !Minor.Contains(word)))
                word = word[..at] + char.ToUpperInvariant(word[at]) + word[(at + 1)..];
            words[i] = word;
        }
        return string.Join(' ', words);
    }
}
