using System.Globalization;
using System.Text;

namespace GalleryOrganizer;

/// <summary>
/// The values a folder template can use for one gallery. Has no Cove dependency.
/// <see cref="DatePrecision"/> is Cove's: 0 day, 1 month, 2 year.
/// </summary>
public sealed record GalleryValues(
    int Id,
    string? Title,
    string? FolderName,
    string? Studio = null,
    string? ParentStudio = null,
    IReadOnlyList<string>? Performers = null,
    IReadOnlyList<string>? Tags = null,
    DateOnly? Date = null,
    int DatePrecision = 0,
    string? Code = null,
    string? Photographer = null)
{
    /// <summary>The gallery's name as Cove shows it: its title, or its folder or zip name when it has none.</summary>
    public string? Name => !string.IsNullOrWhiteSpace(Title) ? Title : FolderName;
}

/// <summary>
/// Renders a folder template such as <c>$studio/{$year/}$gallery</c> into a relative folder path.
/// Same syntax as the Renamer extension: <c>$token</c>, optional groups <c>{ … }</c> that disappear when
/// every token in them is empty, <c>$$</c> for a dollar sign, and <c>/</c> between folder levels.
/// A level whose tokens all come out empty is dropped. Has no Cove dependency.
/// </summary>
public static class FolderTemplate
{
    public const int MaxLevelLength = 120;

    /// <summary>The tokens, longest first so <c>$parentStudio</c> wins over a shorter name.</summary>
    public static readonly (string Name, string Help)[] Tokens =
    [
        ("gallery", "the gallery's title, or its folder or zip name when it has no title"),
        ("title", "the gallery's title only"),
        ("folder", "the name of the gallery's current folder or zip (without .zip)"),
        ("studio", "the gallery's studio"),
        ("parentStudio", "the studio's parent studio"),
        ("performers", "the gallery's performers"),
        ("performer", "the gallery's first performer"),
        ("tags", "the gallery's tags"),
        ("date", "the gallery's date, as 2021-05-03, 2021-05 or 2021"),
        ("year", "the year of the date"),
        ("month", "the month of the date, as 05"),
        ("day", "the day of the date, as 03"),
        ("code", "the gallery's code"),
        ("photographer", "the gallery's photographer"),
        ("id", "the gallery's Cove id"),
    ];

    private static readonly string[] TokenNames = Tokens.Select(t => t.Name).OrderByDescending(n => n.Length).ToArray();

    /// <summary>Checks a template and returns an error message, or null when it is fine.</summary>
    public static string? Validate(string? template)
    {
        if (string.IsNullOrWhiteSpace(template))
            return "Enter a folder template, for example $gallery.";
        var depth = 0;
        for (var i = 0; i < template.Length; i++)
        {
            var c = template[i];
            if (c == '{') { if (++depth > 1) return "Groups { … } can't be nested."; }
            else if (c == '}') { if (--depth < 0) return "A } has no matching {."; }
            else if (c == '$')
            {
                if (i + 1 < template.Length && template[i + 1] == '$') { i++; continue; }
                var name = MatchToken(template, i + 1);
                if (name is null)
                    return $"Unknown token at “{Excerpt(template, i)}”. Use one of: {string.Join(", ", Tokens.Select(t => "$" + t.Name))}.";
                i += name.Length;
            }
        }
        return depth != 0 ? "A { has no matching }." : null;
    }

    /// <summary>
    /// Renders the template for one gallery. Returns the folder levels, already made safe as folder
    /// names, or an empty list when every level came out empty. Assumes <see cref="Validate"/> passed.
    /// </summary>
    public static IReadOnlyList<string> Render(string template, GalleryValues gallery, FolderOptions options)
    {
        // First the template becomes a stream of text, token values and level breaks, with the groups
        // whose tokens are all empty left out; then the stream is cut into levels at the breaks.
        var stream = new List<Piece>();
        var group = new List<Piece>();
        var inGroup = false;
        for (var i = 0; i < template.Length; i++)
        {
            var c = template[i];
            var target = inGroup ? group : stream;
            if (c == '{')
            {
                inGroup = true;
                group.Clear();
            }
            else if (c == '}')
            {
                inGroup = false;
                var tokens = group.Count(p => p.Kind == PieceKind.Token);
                if (tokens == 0 || group.Any(p => p.Kind == PieceKind.Token && p.Text.Length > 0))
                    stream.AddRange(group);
            }
            else if (c == '/')
                target.Add(new Piece(PieceKind.Break, ""));
            else if (c == '$' && i + 1 < template.Length && template[i + 1] == '$')
            {
                target.Add(new Piece(PieceKind.Text, "$"));
                i++;
            }
            else if (c == '$' && MatchToken(template, i + 1) is { } name)
            {
                target.Add(new Piece(PieceKind.Token, TokenText(name, gallery, options)));
                i += name.Length;
            }
            else
                target.Add(new Piece(PieceKind.Text, c.ToString()));
        }
        if (inGroup)
            stream.AddRange(group);

        var levels = new List<string>();
        var text = new System.Text.StringBuilder();
        int levelTokens = 0, levelFilled = 0;
        void EndLevel()
        {
            var safe = levelTokens > 0 && levelFilled == 0 ? "" : SafeName(text.ToString());
            if (safe.Length > 0)
                levels.Add(safe);
            text.Clear();
            levelTokens = levelFilled = 0;
        }
        foreach (var piece in stream)
        {
            if (piece.Kind == PieceKind.Break) { EndLevel(); continue; }
            if (piece.Kind == PieceKind.Token)
            {
                levelTokens++;
                if (piece.Text.Length > 0) levelFilled++;
            }
            text.Append(piece.Text);
        }
        EndLevel();
        return levels;
    }

    /// <summary>
    /// The tokens written outside a { } group that come out empty for this gallery, by name and
    /// without repeats. Tokens in groups are optional and never listed.
    /// </summary>
    public static IReadOnlyList<string> MissingTokens(string template, GalleryValues gallery, FolderOptions options)
    {
        var missing = new List<string>();
        var inGroup = false;
        for (var i = 0; i < template.Length; i++)
        {
            var c = template[i];
            if (c == '{') inGroup = true;
            else if (c == '}') inGroup = false;
            else if (c == '$' && i + 1 < template.Length && template[i + 1] == '$') i++;
            else if (c == '$' && MatchToken(template, i + 1) is { } name)
            {
                if (!inGroup && TokenText(name, gallery, options).Length == 0 && !missing.Contains(name))
                    missing.Add(name);
                i += name.Length;
            }
        }
        return missing;
    }

    /// <summary>What a gallery lacks when a token is empty, for messages: "studio", "date" and so on.</summary>
    public static string Describe(string token) => token switch
    {
        "gallery" => "title or folder name",
        "parentStudio" => "parent studio",
        "performer" or "performers" => "performers",
        "date" or "year" => "date",
        "month" => "month in its date",
        "day" => "day in its date",
        _ => token,
    };

    private enum PieceKind { Text, Token, Break }

    private readonly record struct Piece(PieceKind Kind, string Text);

    /// <summary>The relative folder, with <c>/</c> between levels, or "" when the template gives none.</summary>
    public static string RenderPath(string template, GalleryValues gallery, FolderOptions options)
        => string.Join("/", Render(template, gallery, options));

    private static string? MatchToken(string text, int start)
    {
        foreach (var name in TokenNames)
        {
            if (string.CompareOrdinal(text, start, name, 0, name.Length) == 0)
                return name;
        }
        return null;
    }

    private static string Excerpt(string text, int start) => text.Substring(start, Math.Min(16, text.Length - start));

    /// <summary>A token's value as it goes into a folder name: cleaned, then in the chosen case.</summary>
    private static string TokenText(string name, GalleryValues gallery, FolderOptions options)
        => TokenCase.Apply(Clean(Value(name, gallery, options)), options.TokenCase);

    private static string? Value(string name, GalleryValues g, FolderOptions options) => name switch
    {
        "gallery" => g.Name,
        "title" => g.Title,
        "folder" => g.FolderName,
        "studio" => g.Studio,
        "parentStudio" => g.ParentStudio,
        "performers" => Join(g.Performers, options.PerformerLimit, options.Separator),
        "performer" => g.Performers?.FirstOrDefault(p => !string.IsNullOrWhiteSpace(p)),
        "tags" => Join(g.Tags, options.TagLimit, options.Separator),
        "date" => g.Date is not { } d ? null : g.DatePrecision switch
        {
            2 => d.ToString("yyyy", CultureInfo.InvariantCulture),
            1 => d.ToString("yyyy-MM", CultureInfo.InvariantCulture),
            _ => d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
        },
        "year" => g.Date?.ToString("yyyy", CultureInfo.InvariantCulture),
        "month" => g.Date is { } m && g.DatePrecision <= 1 ? m.ToString("MM", CultureInfo.InvariantCulture) : null,
        "day" => g.Date is { } day && g.DatePrecision == 0 ? day.ToString("dd", CultureInfo.InvariantCulture) : null,
        "code" => g.Code,
        "photographer" => g.Photographer,
        "id" => g.Id.ToString(CultureInfo.InvariantCulture),
        _ => null,
    };

    /// <summary>Joins names in the order given, keeping the first <paramref name="limit"/> (0 keeps all).</summary>
    private static string? Join(IReadOnlyList<string>? names, int limit, string separator)
    {
        var list = (names ?? []).Where(n => !string.IsNullOrWhiteSpace(n)).Select(n => n.Trim()).Distinct().ToList();
        if (list.Count == 0)
            return null;
        if (limit > 0 && list.Count > limit)
            list = list.Take(limit).ToList();
        return string.Join(separator, list);
    }

    /// <summary>Makes a token's value safe inside one folder name: no separators, no characters
    /// Windows forbids, no control characters, single spaces.</summary>
    public static string Clean(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return "";
        var sb = new StringBuilder(value.Length);
        foreach (var c in value)
        {
            if (char.IsControl(c)) sb.Append(' ');
            else if (c is ':') sb.Append(" - ");
            else if (c is '/' or '\\' or '|') sb.Append('-');
            else if (c is '*' or '?' or '"' or '<' or '>') { }
            else sb.Append(c);
        }
        return CollapseSpaces(sb.ToString());
    }

    /// <summary>One finished folder level: literal text cleaned too, leading dots (hidden folders) and trailing dots and spaces trimmed
    /// (Windows drops them), "." and ".." refused, and long names shortened.</summary>
    public static string SafeName(string level)
    {
        var name = Clean(level).Trim().Trim('.', ' ').Trim();
        if (name is "." or ".." || name.Trim('.').Length == 0)
            return "";
        if (name.Length > MaxLevelLength)
            name = name[..MaxLevelLength].TrimEnd('.', ' ', '-').Trim();
        return name;
    }

    private static string CollapseSpaces(string text)
    {
        var sb = new StringBuilder(text.Length);
        var space = false;
        foreach (var c in text)
        {
            if (char.IsWhiteSpace(c)) { space = true; continue; }
            if (space && sb.Length > 0) sb.Append(' ');
            space = false;
            sb.Append(c);
        }
        return sb.ToString();
    }
}

/// <summary>The case options for token values. Has no Cove dependency.</summary>
public static class TokenCase
{
    public static readonly (string Name, string Label, string Example)[] Options =
    [
        ("", "As they are", "My Big Fat Greek Wedding"),
        ("lower", "lowercase", "my big fat greek wedding"),
        ("upper", "UPPERCASE", "MY BIG FAT GREEK WEDDING"),
        ("title", "Title Case", "My Big Fat Greek Wedding"),
        ("kebab", "kebab-case", "my-big-fat-greek-wedding"),
        ("snake", "snake_case", "my_big_fat_greek_wedding"),
    ];

    /// <summary>A known case name, or "" for anything else.</summary>
    public static string Normalize(string? name)
    {
        var n = (name ?? "").Trim().ToLowerInvariant();
        return Options.Any(o => o.Name == n) ? n : "";
    }

    public static string Apply(string value, string? caseName)
    {
        if (value.Length == 0)
            return value;
        var culture = CultureInfo.InvariantCulture;
        return Normalize(caseName) switch
        {
            "lower" => value.ToLower(culture),
            "upper" => value.ToUpper(culture),
            "title" => culture.TextInfo.ToTitleCase(value.ToLower(culture)),
            "kebab" => string.Join('-', Words(value)),
            "snake" => string.Join('_', Words(value)),
            _ => value,
        };
    }

    /// <summary>The lowercase words of a value: letters and digits, split at everything else and where
    /// a capital follows a small letter (MyBigFat). Apostrophes join (Bea's becomes beas).</summary>
    private static IEnumerable<string> Words(string value)
    {
        var word = new StringBuilder();
        char previous = ' ';
        foreach (var c in value)
        {
            if (c is '\'' or '’')
                continue;
            if (!char.IsLetterOrDigit(c))
            {
                if (word.Length > 0) { yield return word.ToString(); word.Clear(); }
                previous = c;
                continue;
            }
            if (word.Length > 0 && char.IsUpper(c) && char.IsLower(previous))
            {
                yield return word.ToString();
                word.Clear();
            }
            word.Append(char.ToLowerInvariant(c));
            previous = c;
        }
        if (word.Length > 0)
            yield return word.ToString();
    }
}
