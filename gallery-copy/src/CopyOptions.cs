using System.Text.Json;
using System.Text.Json.Serialization;

namespace GalleryCopy;

/// <summary>The settings saved under Settings → Extensions → Copy Gallery to Images.</summary>
public sealed class CopyOptions
{
    internal const string StoreKey = "options";

    internal static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.Never,
    };

    public bool Performers { get; set; } = true;
    public bool Tags { get; set; } = true;
    public bool Studio { get; set; } = true;
    public bool Date { get; set; } = true;
    public bool Photographer { get; set; } = true;
    public bool Code { get; set; }
    public bool Details { get; set; }

    /// <summary>Replace a studio, date, photographer, code or details the image already has.
    /// Tags and performers are only ever added.</summary>
    public bool Overwrite { get; set; }

    /// <summary>Only copy from galleries marked organized; other galleries are skipped.</summary>
    public bool OnlyOrganizedGalleries { get; set; }

    /// <summary>Report what would change without saving anything.</summary>
    public bool DryRun { get; set; }

    /// <summary>Leave images marked organized alone.</summary>
    public bool SkipOrganized { get; set; } = true;

    public static CopyOptions Parse(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
            return new CopyOptions();
        try
        {
            return JsonSerializer.Deserialize<CopyOptions>(json, Json) ?? new CopyOptions();
        }
        catch (JsonException)
        {
            return new CopyOptions();
        }
    }
}
