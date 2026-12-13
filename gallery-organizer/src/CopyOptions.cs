using System.Text.Json.Serialization;

namespace GalleryOrganizer;

/// <summary>Which gallery fields Copy to images puts on the gallery's images. Part of <see cref="GalleryOptions"/>.</summary>
public sealed class CopyOptions
{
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

    /// <summary>Report what would change without saving anything. Set from <see cref="GalleryOptions.DryRun"/>.</summary>
    [JsonIgnore]
    public bool DryRun { get; set; }

    /// <summary>Leave images marked organized alone.</summary>
    public bool SkipOrganized { get; set; } = true;

}
