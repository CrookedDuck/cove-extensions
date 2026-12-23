using System.Text.Json.Serialization;

namespace TimestampTrade;

/// <summary>What to do with a video that has markers already.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<ExistingMarkers>))]
public enum ExistingMarkers
{
    [JsonStringEnumMemberName("keep")] Keep,
    [JsonStringEnumMemberName("merge")] Merge,
    [JsonStringEnumMemberName("replace")] Replace,
}

/// <summary>Saved settings, read on the server. The defaults are those of the Stash plugin.</summary>
public sealed record Options
{
    public bool CreateMarkers { get; init; } = true;
    public ExistingMarkers Existing { get; init; }
    public string ExcludedWords { get; init; } = "";
    public bool AddTag { get; init; }
    public bool AddTitlePrefix { get; init; }
    public bool AddSiteUrl { get; init; }
    public bool ExtraUrls { get; init; }
    public bool CreateGroups { get; init; }
    public bool LinkGalleries { get; init; }
    /// <summary>Look a video up when it gets a new metadata server ID.</summary>
    public bool AutoVideos { get; init; } = true;
    /// <summary>Look a gallery up when it is added.</summary>
    public bool AutoGalleries { get; init; } = true;
    /// <summary>Where pictures for auto galleries go. Has to be in one of Cove's library folders.</summary>
    public string DownloadFolder { get; init; } = "";

    public Options Checked() => this with
    {
        Existing = Enum.IsDefined(Existing) ? Existing : ExistingMarkers.Keep,
        ExcludedWords = (ExcludedWords ?? "").Trim(),
        DownloadFolder = (DownloadFolder ?? "").Trim(),
    };
}
