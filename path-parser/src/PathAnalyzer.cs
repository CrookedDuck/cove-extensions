using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace PathParser;

/// <summary>A performer or studio as the analyzer sees it: an id, a name and its aliases.</summary>
public sealed record NamedEntity(int Id, string Name, IReadOnlyList<string> Aliases);

public enum ItemKind { Image, Gallery }

/// <summary>How precise a date read from a path is. Mirrors Cove's DatePrecision values.</summary>
public enum DateGrain { Day = 0, Month = 1, Year = 2 }

public sealed record PathDate(DateOnly Value, DateGrain Grain)
{
    public override string ToString() => Grain switch
    {
        DateGrain.Year => Value.Year.ToString("D4", CultureInfo.InvariantCulture),
        DateGrain.Month => Value.ToString("yyyy-MM", CultureInfo.InvariantCulture),
        _ => Value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
    };
}

/// <summary>
/// Where an item sits below a performers folder: IMAGE_ROOT/performers/PERFORMER/[Folders...]/[File].
/// </summary>
/// <param name="PerformerFolder">The folder directly below the performers folder.</param>
/// <param name="Folders">Folders between the performer folder and the item, outermost first.</param>
/// <param name="FileStem">The file name without extension, for an image or a zip gallery.</param>
/// <param name="RootPath">The path of the folder that holds the performers folder (IMAGE_ROOT).</param>
public sealed record PathContext(string PerformerFolder, IReadOnlyList<string> Folders, string? FileStem, string RootPath);

/// <summary>What one folder name or file name says.</summary>
/// <param name="Rule">The index of the user rule that read this name, or null for the built-in detection.</param>
public sealed record SegmentInfo(PathDate? Date, NamedEntity? Studio, IReadOnlyList<NamedEntity> Performers, string Title, int? Rule = null);

/// <summary>One folder name or file name and what was read from it, for the settings page's test box.</summary>
public sealed record SegmentReport(string Text, bool IsFile, SegmentInfo Info);

/// <summary>What the whole path says about one image or gallery.</summary>
public sealed record PathProposal(
    string? Title,
    PathDate? Date,
    NamedEntity? Studio,
    IReadOnlyList<NamedEntity> Performers,
    string? UnknownPerformerFolder)
{
    /// <summary>Every name that was read, nearest first.</summary>
    public IReadOnlyList<SegmentReport> Segments { get; init; } = [];
}

/// <summary>
/// Matches performer or studio names inside free text. Names and aliases are compared on their
/// letters and digits only, case and accents ignored, so "Anna_Maria", "anna.maria" and "Anna Mária"
/// all match the performer "Anna Maria". A name two entities share is ignored, because the path
/// cannot say which one it means.
/// </summary>
public sealed class NameIndex
{
    private readonly Dictionary<string, NamedEntity?> _byKey = new(StringComparer.Ordinal);
    private readonly int _maxTokens;
    private readonly int _minSingleTokenLength;

    public NameIndex(IEnumerable<NamedEntity> entities, int minSingleTokenLength = 3)
    {
        _minSingleTokenLength = minSingleTokenLength;
        foreach (var entity in entities)
        {
            foreach (var name in entity.Aliases.Prepend(entity.Name))
            {
                var tokens = Tokens(name);
                if (tokens.Count == 0)
                    continue;
                // Compared without spaces, so "SunsetStudios", "sunset-studios" and "Sunset Studios" are one name.
                var key = string.Concat(tokens);
                if (_byKey.TryGetValue(key, out var existing))
                {
                    if (existing is not null && existing.Id != entity.Id)
                        _byKey[key] = null; // ambiguous
                }
                else
                {
                    _byKey[key] = entity;
                }
                _maxTokens = Math.Max(_maxTokens, tokens.Count);
            }
        }
    }

    public int Count => _byKey.Count;

    /// <summary>The entity whose name or alias is exactly <paramref name="text"/> (separators ignored).</summary>
    public NamedEntity? FindExact(string text)
    {
        var tokens = Tokens(text);
        return tokens.Count > 0 && _byKey.TryGetValue(string.Concat(tokens), out var entity) ? entity : null;
    }

    /// <summary>
    /// Every name found in <paramref name="words"/>, longest match first, left to right, without
    /// overlaps. A one-word name must be at least the minimum length, so short words are not read
    /// as names.
    /// </summary>
    public List<(NamedEntity Entity, int Start, int Length)> FindAll(IReadOnlyList<Word> words)
    {
        var found = new List<(NamedEntity, int, int)>();
        var keys = words.Select(word => Fold(word.Text)).ToArray();
        for (var start = 0; start < keys.Length;)
        {
            var matched = false;
            for (var length = Math.Min(_maxTokens, keys.Length - start); length >= 1; length--)
            {
                if (length == 1 && keys[start].Length < _minSingleTokenLength)
                    continue;
                var key = string.Concat(keys.Skip(start).Take(length));
                if (_byKey.TryGetValue(key, out var entity) && entity is not null)
                {
                    found.Add((entity, start, length));
                    start += length;
                    matched = true;
                    break;
                }
            }
            if (!matched)
                start++;
        }
        return found;
    }

    /// <summary>
    /// The entities a rule's {studio} or {performer} text names: the exact name, or else every
    /// name inside it ("Anna & Bella"). Null when it names nobody Cove knows.
    /// </summary>
    public List<NamedEntity>? Resolve(string text)
    {
        if (FindExact(text) is { } exact)
            return [exact];
        // Several names are fine ("Anna & Bella", "anna-and-bella"), but every other word must be a
        // joining word, so "sunset-studios-red" is not read as the studio Sunset Studios.
        var words = SplitWords(text);
        var matches = FindAll(words);
        if (matches.Count == 0)
            return null;
        var covered = new bool[words.Count];
        foreach (var (_, start, length) in matches)
            for (var index = start; index < start + length; index++)
                covered[index] = true;
        for (var index = 0; index < words.Count; index++)
            if (!covered[index] && !Joiners.Contains(words[index].Text))
                return null;
        return matches.Select(match => match.Entity).DistinctBy(entity => entity.Id).ToList();
    }

    private static readonly HashSet<string> Joiners = new(StringComparer.OrdinalIgnoreCase)
        { "and", "und", "with", "mit", "feat", "ft", "featuring", "vs", "x" };

    internal static List<string> Tokens(string text)
        => SplitWords(text).Select(word => Fold(word.Text)).Where(token => token.Length > 0).ToList();

    internal static string Fold(string text)
    {
        var decomposed = text.Normalize(NormalizationForm.FormD);
        var builder = new StringBuilder(decomposed.Length);
        foreach (var c in decomposed)
        {
            if (CharUnicodeInfo.GetUnicodeCategory(c) == UnicodeCategory.NonSpacingMark)
                continue;
            if (char.IsLetterOrDigit(c))
                builder.Append(char.ToLowerInvariant(c));
        }
        return builder.ToString().Replace("ß", "ss", StringComparison.Ordinal);
    }

    internal static List<Word> SplitWords(string text)
        => WordPattern().Matches(text).Select(match => new Word(match.Value, match.Index, match.Length)).ToList();

    private static Regex WordPattern() => PathAnalyzer.WordRegex;
}

/// <summary>A run of letters, digits and apostrophes in a name, with its position.</summary>
public readonly record struct Word(string Text, int Index, int Length);

public sealed class AnalyzerSettings
{
    /// <summary>Folder names that hold one folder per performer. Compared without case.</summary>
    public IReadOnlyList<string> PerformerRoots { get; init; } = ["performers"];

    /// <summary>Words removed from titles, compared without case.</summary>
    public IReadOnlyList<string> IgnoredWords { get; init; } = [];

    /// <summary>Read a title for images from their file name. Galleries always get one from their folder.</summary>
    public bool ImageTitles { get; init; }

    /// <summary>The rules, tried in order. The built-in detection is one of them.</summary>
    public IReadOnlyList<CompiledRule> Rules { get; init; } = [CompiledRule.BuiltIn(0)];

    /// <summary>Split words where the case changes in titles: PascalCase → Pascal Case, camelCase → camel Case.</summary>
    public bool SplitCase { get; init; }

    /// <summary>Split dashed words in titles and capitalise them: dashed-name-string → Dashed Name String.</summary>
    public bool SplitDashes { get; init; }

    /// <summary>Splits run-together lowercase names into words (mybigfatgreekwedding → My Big Fat Greek Wedding). Null when turned off.</summary>
    public WordSplitter? Splitter { get; init; }
}

/// <summary>Where a rule applies.</summary>
public enum RuleScope { Both, Folders, Files }

/// <summary>A rule as saved in the settings.</summary>
public sealed class ParseRule
{
    /// <summary>
    /// A template such as "{date} {studio} - {title}", or a regular expression after "re:" with named
    /// groups title, date, studio and performer (performer2, performer3… for more).
    /// </summary>
    public string Pattern { get; set; } = string.Empty;
    public RuleScope AppliesTo { get; set; } = RuleScope.Both;
    public bool Enabled { get; set; } = true;

    /// <summary>This entry is the built-in detection, which reads any name; Pattern is ignored.</summary>
    public bool BuiltIn { get; set; }
}

/// <summary>A rule turned into a regular expression that must match a whole folder name or file name.</summary>
public sealed class CompiledRule
{
    private static readonly Regex Token = new(@"\{([a-zA-Z*]*)\}", RegexOptions.CultureInvariant);
    private static readonly string[] Fields = ["title", "date", "studio", "performer", "ignore"];

    // {date} only matches something shaped like a date, longest forms first, so "{date} - {title}"
    // takes all of 2020_07_01 and not just 2020.
    private const string DateShape =
        @"\d{4}[-._ ]\d{1,2}[-._ ]\d{1,2}|\d{1,2}[-._ ]\d{1,2}[-._ ]\d{4}|\d{8}|\d{4}[-._ ]\d{1,2}|\d{1,2}[-._ ]\d{4}|\d{4}";

    private CompiledRule(int index, RuleScope scope)
    {
        Index = index;
        Scope = scope;
        IsBuiltIn = true;
    }

    /// <summary>The built-in detection at position <paramref name="index"/> of the list.</summary>
    public static CompiledRule BuiltIn(int index, RuleScope scope = RuleScope.Both) => new(index, scope);

    public CompiledRule(int index, ParseRule rule)
    {
        Index = index;
        Scope = rule.AppliesTo;
        if (rule.BuiltIn)
        {
            IsBuiltIn = true;
            return;
        }
        var pattern = rule.Pattern.Trim();
        if (pattern.Length == 0)
            throw new RuleException(index, "The rule is empty.");

        string expression;
        if (pattern.StartsWith("re:", StringComparison.OrdinalIgnoreCase))
        {
            expression = pattern[3..];
        }
        else
        {
            var builder = new StringBuilder("^");
            var performerCount = 0;
            var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var position = 0;
            foreach (Match match in Token.Matches(pattern))
            {
                builder.Append(Literal(pattern[position..match.Index]));
                AddLiteralPart(pattern[position..match.Index]);
                var name = match.Groups[1].Value.ToLowerInvariant();
                if (name is "" or "*")
                    name = "ignore";
                if (name == "performers")
                    name = "performer";
                if (!Fields.Contains(name))
                    throw new RuleException(index, $"Unknown token {{{match.Groups[1].Value}}}. Use {{title}}, {{date}}, {{studio}}, {{performer}} or {{ignore}}.");
                if (name == "performer")
                    name = $"performer{(++performerCount == 1 ? "" : performerCount.ToString(CultureInfo.InvariantCulture))}";
                else if (name != "ignore" && !used.Add(name))
                    throw new RuleException(index, $"{{{name}}} appears twice.");
                builder.Append(name switch
                {
                    "ignore" => ".*?",
                    "date" => $"(?<date>{DateShape})",
                    _ => $"(?<{name}>.+?)",
                });
                _parts.Add(new TemplatePart(null, name));
                position = match.Index + match.Length;
            }
            builder.Append(Literal(pattern[position..])).Append('$');
            AddLiteralPart(pattern[position..]);
            expression = builder.ToString();
            IsTemplate = true;
        }

        try
        {
            Regex = new Regex(expression, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(200));
        }
        catch (ArgumentException ex)
        {
            throw new RuleException(index, "The regular expression is not valid: " + ex.Message);
        }
        if (!Regex.GetGroupNames().Any(group => group is "title" or "date" or "studio" || group.StartsWith("performer", StringComparison.Ordinal)))
            throw new RuleException(index, "The rule reads nothing. Add {title}, {date}, {studio} or {performer}.");
    }

    public int Index { get; }
    public RuleScope Scope { get; }
    public bool IsBuiltIn { get; }

    /// <summary>Written with tokens rather than "re:". Templates are matched part by part (see <see cref="MatchTemplate"/>).</summary>
    public bool IsTemplate { get; }

    private sealed record TemplatePart(Regex? Literal, string? Group);
    private readonly List<TemplatePart> _parts = [];
    private static readonly Regex WholeDate = new($"^(?:{DateShape})$", RegexOptions.CultureInvariant);

    private void AddLiteralPart(string text)
    {
        if (text.Length > 0)
            _parts.Add(new TemplatePart(new Regex(@"\G(?:" + Literal(text) + ")", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant), null));
    }

    /// <summary>
    /// Matches a template against a whole name, trying every way to split it until each {studio}
    /// and {performer} is a name <paramref name="accept"/> knows. So "{studio} {title}" reads
    /// "sunset-studios-red-dress" as Sunset Studios + "red-dress" rather than giving up after
    /// "sunset". Returns the captured text per group, or null when no split works.
    /// </summary>
    public Dictionary<string, string>? MatchTemplate(string text, Func<string, string, bool> accept)
    {
        var captures = new Dictionary<string, string>(StringComparer.Ordinal);
        var steps = 0;
        return Walk(0, 0) ? captures : null;

        bool Walk(int part, int position)
        {
            if (++steps > 20_000)
                return false;
            if (part == _parts.Count)
                return position == text.Length;
            var current = _parts[part];
            if (current.Literal is { } literal)
            {
                var match = literal.Match(text, position);
                return match.Success && match.Index == position && Walk(part + 1, position + match.Length);
            }

            var group = current.Group!;
            // A date, studio or performer takes the longest text that still works (all of
            // 2020-07-01, all of "anna-maria"); a title or {ignore} the shortest, leaving the rest
            // to what follows.
            var shortest = position + (group == "ignore" ? 0 : 1);
            var longestFirst = group is "date" or "studio" || group.StartsWith("performer", StringComparison.Ordinal);
            var ends = longestFirst
                ? Enumerable.Range(shortest, text.Length - shortest + 1).Reverse()
                : Enumerable.Range(shortest, Math.Max(0, text.Length - shortest + 1));
            foreach (var end in ends)
            {
                var value = text[position..end];
                if (group == "date" && !WholeDate.IsMatch(value))
                    continue;
                if ((group == "studio" || group.StartsWith("performer", StringComparison.Ordinal)) && !accept(group, value))
                    continue;
                captures[group] = value;
                if (Walk(part + 1, end))
                    return true;
                captures.Remove(group);
            }
            return false;
        }
    }

    /// <summary>The rule's expression. Null for the built-in detection.</summary>
    public Regex Regex { get; } = null!;

    public bool AppliesTo(bool isFile) => Scope == RuleScope.Both || (Scope == RuleScope.Files) == isFile;

    /// <summary>Spaces, _, . and - in a template match any run of those separators.</summary>
    private static string Literal(string text)
    {
        var builder = new StringBuilder();
        var inSeparator = false;
        foreach (var c in text)
        {
            if (c is ' ' or '_' or '.' or '-')
            {
                if (!inSeparator)
                    builder.Append(@"[\s._-]+");
                inSeparator = true;
                continue;
            }
            inSeparator = false;
            builder.Append(Regex.Escape(c.ToString()));
        }
        return builder.ToString();
    }

    /// <summary>Compiles the enabled rules, keeping each rule's position in the saved list.</summary>
    public static List<CompiledRule> CompileAll(IReadOnlyList<ParseRule> rules)
        => rules.Select((rule, index) => (rule, index))
            .Where(pair => pair.rule.Enabled && (pair.rule.BuiltIn || !string.IsNullOrWhiteSpace(pair.rule.Pattern)))
            .Select(pair => new CompiledRule(pair.index, pair.rule))
            .ToList();
}

public sealed class RuleException(int index, string message) : Exception($"Rule {index + 1}: {message}")
{
    public int Index { get; } = index;
}

/// <summary>
/// Reads a title, a date, a studio and performers from a path laid out as
/// IMAGE_ROOT/performers/PERFORMER/…, where any folder below the performer, and the file name, may
/// hold a date, a studio name, other performers' names and a gallery name, in any order.
/// </summary>
public static class PathAnalyzer
{
    internal static readonly Regex WordRegex = new(@"[\p{L}\p{N}]+(?:'[\p{L}\p{N}]+)*", RegexOptions.CultureInvariant);

    // A date must stand apart from letters and digits on both sides, so "1920x1080" or "a2021" are
    // not read as dates. Separators between the parts may be - . _ or a space.
    private const string Before = @"(?<![\p{L}\p{N}])";
    private const string After = @"(?![\p{L}\p{N}])";
    private const string Sep = @"[-._ ]";

    private static readonly (Regex Pattern, DateGrain Grain, string Order)[] DatePatterns =
    [
        (new Regex($@"{Before}(?<y>(?:19|20)\d{{2}}){Sep}(?<m>\d{{1,2}}){Sep}(?<d>\d{{1,2}}){After}", RegexOptions.CultureInvariant), DateGrain.Day, "ymd"),
        (new Regex($@"{Before}(?<d>\d{{1,2}}){Sep}(?<m>\d{{1,2}}){Sep}(?<y>(?:19|20)\d{{2}}){After}", RegexOptions.CultureInvariant), DateGrain.Day, "dmy"),
        // Compact 20210503, also inside camera names such as IMG_20210503_141516.
        (new Regex(@"(?<![\p{L}\p{N}])(?<y>(?:19|20)\d{2})(?<m>\d{2})(?<d>\d{2})(?!\d)", RegexOptions.CultureInvariant), DateGrain.Day, "ymd"),
        (new Regex(@"(?<=[A-Za-z_])(?<y>(?:19|20)\d{2})(?<m>\d{2})(?<d>\d{2})(?!\d)", RegexOptions.CultureInvariant), DateGrain.Day, "ymd"),
        (new Regex($@"{Before}(?<y>(?:19|20)\d{{2}}){Sep}(?<m>\d{{1,2}}){After}", RegexOptions.CultureInvariant), DateGrain.Month, "ym"),
        (new Regex($@"{Before}(?<m>\d{{1,2}}){Sep}(?<y>(?:19|20)\d{{2}}){After}", RegexOptions.CultureInvariant), DateGrain.Month, "my"),
        (new Regex($@"{Before}(?<y>(?:19|20)\d{{2}}){After}", RegexOptions.CultureInvariant), DateGrain.Year, "y"),
    ];

    // Noise that is never part of a title: resolutions, picture counts, and camera file names.
    private static readonly Regex[] NoisePatterns =
    [
        new(@"(?<![\p{L}\p{N}])\d{3,5}\s*[x×]\s*\d{3,5}(?![\p{L}\p{N}])", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase),
        new(@"(?<![\p{L}\p{N}])(?:\d{3,4}p|[48]k|uhd|hd|hq)(?![\p{L}\p{N}])", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase),
        new(@"(?<![\p{L}\p{N}])\d+\s*(?:pics?|photos?|images?|imgs?|pictures?|bilder|fotos?)(?![\p{L}\p{N}])", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase),
    ];

    private static readonly Regex CameraName = new(
        @"^(?:img|dsc|dscn|dscf|dcim|pxl|mvimg|photo|image|screenshot|p)[-_ ]?[\d_ -]*$",
        RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);

    private static readonly Regex TrailingCounter = new(@"[-_ .#]*[(\[]?\d{1,5}[)\]]?$", RegexOptions.CultureInvariant);
    private static readonly Regex EmptyBrackets = new(@"[(\[{]\s*[)\]}]", RegexOptions.CultureInvariant);
    private static readonly Regex Spaces = new(@"\s+", RegexOptions.CultureInvariant);
    private static readonly Regex DashRuns = new(@"(?:\s*[-–—|]\s*){2,}", RegexOptions.CultureInvariant);
    private static readonly char[] EdgeJunk = [' ', '-', '–', '—', '_', '.', ',', ';', ':', '+', '&', '|', '/', '#', '~'];

    /// <summary>
    /// Finds the performers folder in <paramref name="path"/> and splits what follows it. Returns null
    /// when the path is not below one, or when nothing follows the performer folder.
    /// </summary>
    /// <param name="path">Full path of an image file, a gallery folder or a zip gallery.</param>
    /// <param name="isFile">Whether the last part of the path is a file (image or zip) rather than a folder.</param>
    public static PathContext? Locate(string path, bool isFile, IReadOnlyList<string> performerRoots)
    {
        var normalized = path.Replace('\\', '/');
        var parts = normalized.Split('/', StringSplitOptions.None);
        var folderCount = isFile ? parts.Length - 1 : parts.Length;
        for (var index = folderCount - 2; index >= 0; index--)
        {
            if (!performerRoots.Any(root => string.Equals(root.Trim(), parts[index], StringComparison.OrdinalIgnoreCase)))
                continue;
            var performerFolder = parts[index + 1];
            if (string.IsNullOrWhiteSpace(performerFolder))
                return null;
            var folders = parts[(index + 2)..folderCount].Where(part => part.Length > 0).ToList();
            var stem = isFile ? Path.GetFileNameWithoutExtension(parts[^1]) : null;
            var root = string.Join('/', parts[..index]);
            return new PathContext(performerFolder, folders, stem, root.Length == 0 ? "/" : root);
        }
        return null;
    }

    /// <summary>Reads one folder or file name.</summary>
    public static SegmentInfo AnalyzeSegment(string text, NameIndex performers, NameIndex studios, AnalyzerSettings settings, bool isFile = false)
    {
        foreach (var rule in settings.Rules)
        {
            if (!rule.AppliesTo(isFile))
                continue;
            if (rule.IsBuiltIn)
                return Detect(text, performers, studios, settings) with { Rule = rule.Index };
            if (rule.IsTemplate)
            {
                var captures = rule.MatchTemplate(text, (group, value) => (group == "studio" ? studios : performers).Resolve(value) is not null);
                if (captures is not null && FromRule(rule, name => captures.GetValueOrDefault(name), captures.Keys, performers, studios, settings) is { } read)
                    return read;
                continue;
            }
            Match match;
            try
            {
                match = rule.Regex.Match(text);
            }
            catch (RegexMatchTimeoutException)
            {
                continue;
            }
            // A rule whose {studio} or {performer} names nobody Cove knows does not count as a
            // match, so "{performer} {title}" falls through to the next rule for "red-dress".
            if (match.Success
                && FromRule(rule, name => match.Groups[name] is { Success: true } found ? found.Value : null,
                    rule.Regex.GetGroupNames(), performers, studios, settings) is { } info)
                return info;
        }

        // No rule applies: nothing is read from this name.
        return new SegmentInfo(null, null, [], string.Empty);
    }

    /// <summary>The built-in detection: finds a date, studios, performers and noise anywhere in the name.</summary>
    private static SegmentInfo Detect(string text, NameIndex performers, NameIndex studios, AnalyzerSettings settings)
    {
        // Split run-together names first, so a performer or studio inside one is found like any other.
        if (settings.Splitter is { } splitter)
            text = splitter.SplitText(text);

        var removed = new List<(int Start, int End)>();

        var date = FindDate(text, out var dateSpan);
        if (dateSpan is { } span)
            removed.Add(span);

        foreach (var noise in NoisePatterns)
            foreach (Match match in noise.Matches(text))
                removed.Add((match.Index, match.Index + match.Length));

        var words = NameIndex.SplitWords(text)
            .Where(word => !removed.Any(range => word.Index < range.End && word.Index + word.Length > range.Start))
            .ToList();

        NamedEntity? studio = null;
        foreach (var (entity, start, length) in studios.FindAll(words))
        {
            studio ??= entity;
            removed.Add((words[start].Index, words[start + length - 1].Index + words[start + length - 1].Length));
        }

        var remaining = words
            .Where(word => !removed.Any(range => word.Index < range.End && word.Index + word.Length > range.Start))
            .ToList();
        var found = new List<NamedEntity>();
        foreach (var (entity, start, length) in performers.FindAll(remaining))
        {
            if (found.All(existing => existing.Id != entity.Id))
                found.Add(entity);
            removed.Add((remaining[start].Index, remaining[start + length - 1].Index + remaining[start + length - 1].Length));
        }

        foreach (var ignored in settings.IgnoredWords.Where(word => !string.IsNullOrWhiteSpace(word)))
        {
            var pattern = new Regex($@"(?<![\p{{L}}\p{{N}}]){Regex.Escape(ignored.Trim())}(?![\p{{L}}\p{{N}}])",
                RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);
            foreach (Match match in pattern.Matches(text))
                removed.Add((match.Index, match.Index + match.Length));
        }

        return new SegmentInfo(date, studio, found, CleanTitle(text, removed, settings));
    }

    private static SegmentInfo? FromRule(CompiledRule rule, Func<string, string?> read, IEnumerable<string> groupNames,
        NameIndex performers, NameIndex studios, AnalyzerSettings settings)
    {
        string? Group(string name) => read(name) is { } value && value.Trim().Length > 0 ? value.Trim() : null;

        var date = Group("date") is { } dateText ? FindDate(dateText, out _) : null;

        NamedEntity? studio = null;
        if (Group("studio") is { } studioText)
        {
            studio = studios.Resolve(studioText)?.FirstOrDefault();
            if (studio is null)
                return null;
        }

        var people = new List<NamedEntity>();
        foreach (var name in groupNames.Where(name => name.StartsWith("performer", StringComparison.Ordinal)).ToList())
        {
            if (Group(name) is not { } performerText)
                continue;
            if (performers.Resolve(performerText) is not { } found)
                return null;
            foreach (var person in found)
                if (people.All(existing => existing.Id != person.Id))
                    people.Add(person);
        }

        var title = string.Empty;
        if (Group("title") is { } titleText)
        {
            if (settings.Splitter is { } splitter)
                titleText = splitter.SplitText(titleText);
            var removed = new List<(int Start, int End)>();
            foreach (var ignored in settings.IgnoredWords.Where(word => !string.IsNullOrWhiteSpace(word)))
            {
                var pattern = new Regex($@"(?<![\p{{L}}\p{{N}}]){Regex.Escape(ignored.Trim())}(?![\p{{L}}\p{{N}}])",
                    RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);
                foreach (Match ignoredMatch in pattern.Matches(titleText))
                    removed.Add((ignoredMatch.Index, ignoredMatch.Index + ignoredMatch.Length));
            }
            title = CleanTitle(titleText, removed, settings);
        }

        return new SegmentInfo(date, studio, people, title, rule.Index);
    }

    /// <summary>Combines what every part of the path says into one proposal.</summary>
    public static PathProposal Propose(
        PathContext context,
        ItemKind kind,
        NameIndex performers,
        NameIndex studios,
        AnalyzerSettings settings)
    {
        var people = new List<NamedEntity>();
        string? unknown = null;

        var main = performers.FindExact(context.PerformerFolder);
        if (main is not null)
        {
            people.Add(main);
        }
        else
        {
            // A folder such as "Anna & Bella" names two performers; one name Cove does not know is
            // reported so it can be added.
            var inFolder = performers.FindAll(NameIndex.SplitWords(context.PerformerFolder)).Select(match => match.Entity).ToList();
            if (inFolder.Count > 0)
                people.AddRange(inFolder.DistinctBy(entity => entity.Id));
            else
                unknown = context.PerformerFolder.Trim();
        }

        // Nearest first: the file name, then the folders from the innermost out.
        var sources = new List<(string Text, bool IsFile)>();
        if (context.FileStem is not null)
            sources.Add((context.FileStem, true));
        for (var index = context.Folders.Count - 1; index >= 0; index--)
            sources.Add((context.Folders[index], false));

        PathDate? date = null;
        NamedEntity? studio = null;
        string? title = null;
        var first = true;
        var reports = new List<SegmentReport>();
        foreach (var (text, isFile) in sources)
        {
            var info = AnalyzeSegment(text, performers, studios, settings, isFile);
            reports.Add(new SegmentReport(text, isFile, info));
            date ??= info.Date;
            studio ??= info.Studio;
            foreach (var person in info.Performers)
                if (people.All(existing => existing.Id != person.Id))
                    people.Add(person);

            if (first)
            {
                // The gallery is named by its own folder (or zip). An image only by its file name,
                // and only when image titles are turned on.
                // A rule that reads a {title} from a file name is an explicit ask, so it counts even
                // with image titles turned off.
                if (kind == ItemKind.Gallery)
                    title = NullIfEmpty(info.Title);
                else if (isFile && info.Rule is { } ruleIndex && settings.Rules.Any(rule => rule.Index == ruleIndex && !rule.IsBuiltIn))
                    title = NullIfEmpty(info.Title);
                else if (isFile && settings.ImageTitles)
                    title = ImageTitle(info.Title);
                first = false;
            }
        }

        return new PathProposal(title, date, studio, people, unknown) { Segments = reports };
    }

    internal static PathDate? FindDate(string text, out (int Start, int End)? span)
    {
        foreach (var (pattern, grain, _) in DatePatterns)
        {
            foreach (Match match in pattern.Matches(text))
            {
                var year = int.Parse(match.Groups["y"].Value, CultureInfo.InvariantCulture);
                var month = match.Groups["m"].Success ? int.Parse(match.Groups["m"].Value, CultureInfo.InvariantCulture) : 1;
                var day = match.Groups["d"].Success ? int.Parse(match.Groups["d"].Value, CultureInfo.InvariantCulture) : 1;
                if (year > DateTime.UtcNow.Year + 1 || month is < 1 or > 12 || day < 1 || day > DateTime.DaysInMonth(year, month))
                    continue;
                span = (match.Index, match.Index + match.Length);
                return new PathDate(new DateOnly(year, month, day), grain);
            }
        }
        span = null;
        return null;
    }

    private static readonly Regex CaseChange = new(@"(?<=\p{Ll})(?=\p{Lu})|(?<=\p{Lu})(?=\p{Lu}\p{Ll})", RegexOptions.CultureInvariant);
    private static readonly Regex DashedWord = new(@"[\p{L}\p{N}]+(?:-[\p{L}\p{N}]+)+", RegexOptions.CultureInvariant);

    internal static string CleanTitle(string text, List<(int Start, int End)> removed, AnalyzerSettings? settings = null)
    {
        var chars = text.ToCharArray();
        foreach (var (start, end) in removed)
            for (var index = Math.Max(0, start); index < Math.Min(chars.Length, end); index++)
                chars[index] = ' ';
        var result = new string(chars);

        // Names written without spaces use _ or . between words.
        result = result.Replace('_', ' ');
        if (!text.Contains(' '))
            result = Regex.Replace(result, @"(?<=[\p{L}\p{N}])\.(?=[\p{L}\p{N}])", " ");

        if (settings?.SplitCase == true)
            result = CaseChange.Replace(result, " ");
        if (settings?.SplitDashes == true)
            result = DashedWord.Replace(result, match => string.Join(' ', match.Value.Split('-').Select(Capitalize)));

        for (var pass = 0; pass < 3; pass++)
        {
            result = EmptyBrackets.Replace(result, " ");
            result = DashRuns.Replace(result, " - ");
            result = Spaces.Replace(result, " ").Trim().Trim(EdgeJunk).Trim();
        }
        return result;
    }

    private static string Capitalize(string word)
        => word.Length == 0 ? word : char.ToUpperInvariant(word[0]) + word[1..];

    private static string? ImageTitle(string cleaned)
    {
        if (CameraName.IsMatch(cleaned))
            return null;
        var withoutCounter = TrailingCounter.Replace(cleaned, string.Empty).Trim().Trim(EdgeJunk).Trim();
        // "a1" or "g" says nothing; a title needs a word of at least three letters.
        return NameIndex.SplitWords(withoutCounter).Any(word => word.Text.Count(char.IsLetter) >= 3) ? withoutCounter : null;
    }

    private static string? NullIfEmpty(string value) => value.Any(char.IsLetterOrDigit) ? value : null;
}
