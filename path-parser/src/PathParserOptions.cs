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
        return this;
    }

    public AnalyzerSettings ToAnalyzerSettings() => new()
    {
        PerformerRoots = PerformerRoots,
        IgnoredWords = IgnoredWords,
        ImageTitles = ImageTitles,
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
