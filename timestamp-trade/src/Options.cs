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
    /// <summary>When set, only markers with one of these words are saved.</summary>
    public string OnlyWords { get; init; } = "";
    /// <summary>Make a tag that Cove doesn't have. Otherwise its markers are left out.</summary>
    public bool CreateTags { get; init; } = true;
    public bool AddTag { get; init; }
    public bool AddTitlePrefix { get; init; }
    public bool AddSiteUrl { get; init; }
    public bool ExtraUrls { get; init; }
    /// <summary>When set, only URLs of these sites are saved.</summary>
    public string UrlSites { get; init; } = "";
    /// <summary>Add the video to its groups.</summary>
    public bool CreateGroups { get; init; }
    /// <summary>With <see cref="CreateGroups"/>: also make a group that Cove doesn't have.</summary>
    public bool NewGroups { get; init; } = true;
    public bool LinkGalleries { get; init; }
    /// <summary>Look a video up when it gets a new metadata server ID.</summary>
    public bool AutoVideos { get; init; } = true;
    /// <summary>Look a gallery up when it is added.</summary>
    public bool AutoGalleries { get; init; } = true;
    /// <summary>Where pictures for auto galleries go. Has to be in one of Cove's library folders.</summary>
    public string DownloadFolder { get; init; } = "";

    // What is sent along with your markers. The title, date, URLs, studio and metadata server IDs always are.
    public bool ShareDetails { get; init; } = true;
    public bool SharePerformers { get; init; } = true;
    public bool ShareTags { get; init; } = true;
    public bool ShareGroups { get; init; } = true;
    public bool ShareGalleries { get; init; } = true;
    public bool ShareFiles { get; init; } = true;

    /// <summary>Sharing groups needs the groups, and the site knows a gallery by its file.</summary>
    public Options For(string what) => what switch
    {
        "groups" => this with { ShareGroups = true },
        "galleries" => this with { ShareFiles = true },
        _ => this,
    };

    /// <summary>Whether a URL is of one of <see cref="UrlSites"/>. A site covers its subdomains.</summary>
    public bool WantsUrl(string url)
    {
        var sites = UrlSites.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).Select(Host).ToList();
        var host = Host(url);
        return sites.Count == 0 || sites.Any(site => host == site || host.EndsWith("." + site, StringComparison.Ordinal));
    }

    private static string Host(string text)
    {
        var start = text.IndexOf("://", StringComparison.Ordinal);
        var host = (start < 0 ? text : text[(start + 3)..]).Split('/', '?', '#', ':')[0].ToLowerInvariant();
        return host.StartsWith("www.", StringComparison.Ordinal) ? host[4..] : host;
    }

    public Options Checked() => this with
    {
        Existing = Enum.IsDefined(Existing) ? Existing : ExistingMarkers.Keep,
        ExcludedWords = (ExcludedWords ?? "").Trim(),
        OnlyWords = (OnlyWords ?? "").Trim(),
        UrlSites = (UrlSites ?? "").Trim(),
        DownloadFolder = (DownloadFolder ?? "").Trim(),
    };
}
