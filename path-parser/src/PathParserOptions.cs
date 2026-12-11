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

    /// <summary>The user's parsing rules, tried in order on every folder name and file name.</summary>
    public List<ParseRule> Rules { get; set; } = [];

    /// <summary>Use the built-in detection for a name no rule matches.</summary>
    public bool BuiltInDetection { get; set; } = true;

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
            rule.Pattern = (rule.Pattern ?? string.Empty).Trim();
        return this;
    }

    public AnalyzerSettings ToAnalyzerSettings() => new()
    {
        PerformerRoots = PerformerRoots,
        IgnoredWords = IgnoredWords,
        ImageTitles = ImageTitles,
        BuiltInDetection = BuiltInDetection,
        // A stored rule that no longer compiles is left out rather than stopping every run.
        Rules = Rules.Select((rule, index) => (rule, index))
            .Where(pair => pair.rule.Enabled && pair.rule.Pattern.Length > 0)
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
