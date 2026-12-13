using System.Text.Json;
using System.Text.Json.Serialization;

namespace GalleryOrganizer;

/// <summary>The settings saved under Settings → Extensions → Gallery Organizer.</summary>
public sealed class GalleryOptions
{
    internal const string StoreKey = "options";

    internal static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.Never,
    };

    /// <summary>Only galleries marked organized are used; the others are skipped.</summary>
    public bool OnlyOrganizedGalleries { get; set; } = true;

    /// <summary>First step: copy the gallery's performers, tags, studio and so on to its images.</summary>
    public bool CopyToImages { get; set; } = true;

    /// <summary>Second step: move the gallery's image files into the folder its template names.</summary>
    public bool MoveToFolders { get; set; } = true;

    /// <summary>The gallery button and the bulk action only report what they would do.</summary>
    public bool DryRun { get; set; } = true;

    public CopyOptions Copy { get; set; } = new();

    public FolderOptions Folders { get; set; } = new();

    /// <summary>Fills in missing parts and passes the shared settings down to the two steps.</summary>
    public GalleryOptions Normalized()
    {
        Copy ??= new CopyOptions();
        Folders ??= new FolderOptions();
        Copy.DryRun = DryRun;
        Folders.OnlyOrganizedGalleries = OnlyOrganizedGalleries;
        Folders.Separator ??= ", ";
        Folders.Template ??= "";
        Folders.Under ??= "";
        Folders.TokenCase = TokenCase.Normalize(Folders.TokenCase);
        return this;
    }

    public static GalleryOptions Parse(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
            return new GalleryOptions().Normalized();
        try
        {
            return (JsonSerializer.Deserialize<GalleryOptions>(json, Json) ?? new GalleryOptions()).Normalized();
        }
        catch (JsonException)
        {
            return new GalleryOptions().Normalized();
        }
    }
}
