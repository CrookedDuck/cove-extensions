using System.Text.Json;
using System.Text.Json.Serialization;

namespace GalleryFolders;

/// <summary>The settings saved under Settings → Extensions → Gallery Folders.</summary>
public sealed class FolderOptions
{
    internal const string StoreKey = "options";

    internal static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.Never,
    };

    /// <summary>The folder each gallery's images go into, relative to <see cref="Under"/>.</summary>
    public string Template { get; set; } = "$gallery";

    /// <summary>The folder the template starts from. Empty: the Cove library folder the files are in now.
    /// Otherwise one of Cove's library folders.</summary>
    public string Under { get; set; } = "";

    /// <summary>How many folders below the library folder stay as they are (such as a performer folder).
    /// The template starts below them. 0: the template starts at the library folder.</summary>
    public int KeepFolders { get; set; }

    /// <summary>Leave a gallery alone when a token outside a { } group is empty for it, such as
    /// $studio for a gallery without a studio. Tokens in { } groups stay optional.</summary>
    public bool SkipMissingTokens { get; set; } = true;

    /// <summary>Between names in $performers and $tags.</summary>
    public string Separator { get; set; } = ", ";

    /// <summary>The most performers $performers names (0: all of them).</summary>
    public int PerformerLimit { get; set; } = 3;

    /// <summary>The most tags $tags names (0: all of them).</summary>
    public int TagLimit { get; set; } = 3;

    /// <summary>Link a gallery to its new folder, so a scan doesn't make a second gallery for it.</summary>
    public bool LinkGalleryFolder { get; set; } = true;

    /// <summary>Delete folders that the move leaves completely empty.</summary>
    public bool RemoveEmptyFolders { get; set; } = true;

    /// <summary>Only move galleries marked organized.</summary>
    public bool OnlyOrganizedGalleries { get; set; }

    /// <summary>The gallery button and bulk action only report what they would move.</summary>
    public bool DryRun { get; set; } = true;

    public static FolderOptions Parse(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
            return new FolderOptions();
        try
        {
            return JsonSerializer.Deserialize<FolderOptions>(json, Json) ?? new FolderOptions();
        }
        catch (JsonException)
        {
            return new FolderOptions();
        }
    }
}
