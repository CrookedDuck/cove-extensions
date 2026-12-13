using System.Text.Json;
using System.Text.Json.Serialization;

namespace PathParser;

/// <summary>The settings saved under Settings → Extensions → Path Parser.</summary>
public sealed class PathParserOptions
{
    internal const string StoreKey = "options";

    internal static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.Never,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
    };

    /// <summary>Folder names that hold one folder per performer, such as "performers".</summary>
    public List<string> PerformerRoots { get; set; } = ["performers"];

    /// <summary>A folder holding a file of this name is left alone, and so is everything below it.</summary>
    public string NoScanFile { get; set; } = ".noscan";

    public bool Images { get; set; } = true;
    public bool Galleries { get; set; } = true;

    public bool SetTitle { get; set; } = true;
    public bool SetDate { get; set; } = true;
    public bool SetStudio { get; set; } = true;
    public bool SetPerformers { get; set; } = true;

    /// <summary>Give images a title from their file name. Galleries always get one from their folder.</summary>
    public bool ImageTitles { get; set; }

    /// <summary>Replace a title, date or studio that is already set. Performers are only ever added.</summary>
    public bool Overwrite { get; set; }

    public bool SkipOrganized { get; set; } = true;

    /// <summary>Apply to new images and galleries as a scan adds them.</summary>
    public bool AutoOnScan { get; set; }

    /// <summary>Words that never belong in a title, such as "imageset".</summary>
    public List<string> IgnoredWords { get; set; } = [];

    /// <summary>
    /// The parsing rules, tried in order on every folder name and file name. The list always holds
    /// the built-in detection exactly once; it can be moved or switched off, not removed.
    /// </summary>
    public List<ParseRule> Rules { get; set; } = [new ParseRule { BuiltIn = true }];

    /// <summary>Settings saved by 0.2 kept the built-in detection here; read once to carry it into Rules.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? BuiltInDetection { get; set; }

    /// <summary>PascalCase → Pascal Case, camelCase → camel Case in titles.</summary>
    public bool SplitCase { get; set; }

    /// <summary>dashed-name-string → Dashed Name String in titles.</summary>
    public bool SplitDashes { get; set; }

    /// <summary>mybigfatgreekwedding → My Big Fat Greek Wedding in titles, and the names inside found.</summary>
    public bool SplitJoined { get; set; } = true;

    /// <summary>The first rule that does not compile, as a message naming it, or null.</summary>
    public string? RuleError()
    {
        try
        {
            CompiledRule.CompileAll(Rules);
            return null;
        }
        catch (RuleException ex)
        {
            return ex.Message;
        }
    }

    public PathParserOptions Normalized()
    {
        PerformerRoots = PerformerRoots
            .Select(root => root.Trim().Trim('/', '\\'))
            .Where(root => root.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        if (PerformerRoots.Count == 0)
            PerformerRoots = ["performers"];
        NoScanFile = (NoScanFile ?? string.Empty).Trim();
        if (NoScanFile.Contains('/') || NoScanFile.Contains('\\'))
            NoScanFile = Path.GetFileName(NoScanFile.Replace('\\', '/'));
        IgnoredWords = (IgnoredWords ?? [])
            .Select(word => word.Trim())
            .Where(word => word.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        Rules = (Rules ?? []).Where(rule => rule is not null).ToList();
        foreach (var rule in Rules)
            rule.Pattern = rule.BuiltIn ? string.Empty : (rule.Pattern ?? string.Empty).Trim();
        var builtIns = Rules.Where(rule => rule.BuiltIn).ToList();
        if (builtIns.Count == 0)
            Rules.Add(new ParseRule { BuiltIn = true, Enabled = BuiltInDetection ?? true });
        foreach (var extra in builtIns.Skip(1))
            Rules.Remove(extra);
        BuiltInDetection = null;
        return this;
    }

    /// <param name="splitter">Knows Cove's names; the bundled word list alone when null.</param>
    public AnalyzerSettings ToAnalyzerSettings(WordSplitter? splitter = null) => new()
    {
        Splitter = SplitJoined ? splitter ?? WordSplitter.Default : null,
        PerformerRoots = PerformerRoots,
        IgnoredWords = IgnoredWords,
        ImageTitles = ImageTitles,
        SplitCase = SplitCase,
        SplitDashes = SplitDashes,
        // A stored rule that no longer compiles is left out rather than stopping every run.
        Rules = Rules.Select((rule, index) => (rule, index))
            .Where(pair => pair.rule.Enabled && (pair.rule.BuiltIn || pair.rule.Pattern.Length > 0))
            .Select(pair => { try { return new CompiledRule(pair.index, pair.rule); } catch (RuleException) { return null; } })
            .OfType<CompiledRule>()
            .ToList(),
    };

    public static PathParserOptions Parse(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
            return new PathParserOptions().Normalized();
        try
        {
            return (JsonSerializer.Deserialize<PathParserOptions>(json, Json) ?? new PathParserOptions()).Normalized();
        }
        catch (JsonException)
        {
            return new PathParserOptions().Normalized();
        }
    }
}
