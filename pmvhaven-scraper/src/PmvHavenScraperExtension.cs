using Cove.Core.DTOs;
using Cove.Core.Entities;
using Cove.Plugins;
using Cove.Sdk;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace PmvHavenScraper;

/// <summary>
/// A scraper for PMVHaven: a port of the Stash community scraper. Cove can read that YAML file, but it ignores
/// queryURLReplace for scrapes by URL and reads "data.tags" as a tag of that name, so this asks the site's API itself.
/// </summary>
public sealed class PmvHavenScraperExtension : CoveExtensionBase, IScraperProvider
{
    private const string ScraperId = "crookedduck.pmvhaven:video";
    // For tests: a stand-in for pmvhaven.com.
    private const string AddressVariable = "PMVHAVEN_URL";

    private readonly Site _site = new(address: Environment.GetEnvironmentVariable(AddressVariable));
    private IServiceScopeFactory? _scopes;

    public override Task InitializeAsync(IServiceProvider services, CancellationToken ct = default)
    {
        _scopes = services.GetRequiredService<IServiceScopeFactory>();
        return base.InitializeAsync(services, ct);
    }

    public IReadOnlyList<ScraperDescriptor> GetScrapers() =>
    [
        new(ScraperId, "PMVHaven", ScraperEntity.Video, ScraperCapabilities.ByUrl | ScraperCapabilities.ByName | ScraperCapabilities.ByFragment,
            ["pmvhaven.com/video/"]),
    ];

    /// <summary>By the video's PMVHaven URL if it has one, otherwise by its perceptual hash.</summary>
    public async Task<ScrapedVideoDto?> ScrapeVideoAsync(ScraperRequest<VideoScrapeInput> request, CancellationToken ct)
    {
        foreach (var url in request.Input.Urls.Prepend(request.Input.Url))
        {
            if (Site.VideoId(url) is { } id)
                // Keep the address as it was given, so that a video that has it doesn't get a second one.
                return await _site.VideoAsync(id, ct) is { } video ? Scraped(video, url!.Trim()) : null;
        }

        return await LocalHashAsync(request.Input, ct) is { } phash && await _site.FindByHashAsync(phash, ct) is { } found ? Scraped(found) : null;
    }

    public async Task<IReadOnlyList<ScrapedVideoDto>> SearchVideosAsync(ScraperRequest<string> request, CancellationToken ct)
        => string.IsNullOrWhiteSpace(request.Input) ? [] : [.. (await _site.SearchAsync(request.Input.Trim(), ct)).Select(video => Scraped(video))];

    private static ScrapedVideoDto Scraped(SiteVideo video, string? url = null) => new()
    {
        SourceScraperId = ScraperId,
        Title = video.Title,
        Date = video.Date,
        Details = video.Details,
        ImageUrl = video.Image,
        StudioName = video.Uploader,
        PerformerNames = [.. video.Performers],
        TagNames = [.. video.Tags],
        Urls = [url ?? video.Url],
    };

    /// <summary>
    /// The perceptual hash of the video being scraped. Cove tells a scraper neither the hash nor which video it is, only
    /// its title, or its file name when it has none. So the hash counts only when that names a single video.
    /// </summary>
    private async Task<string?> LocalHashAsync(VideoScrapeInput input, CancellationToken ct)
    {
        if (_scopes is null || string.IsNullOrWhiteSpace(input.Title))
            return null;
        var title = input.Title.Trim();
        await using var scope = _scopes.CreateAsyncScope();
        var files = scope.ServiceProvider.GetRequiredService<DbContext>().Set<VideoFile>().AsNoTracking();
        var ids = await files.Where(file => file.Video!.Title == title || (file.Video.Title == null || file.Video.Title == "") && file.Basename == title)
            .Select(file => file.VideoId).Distinct().OrderBy(id => id).Take(2).ToListAsync(ct);
        return ids.Count != 1 ? null : await files.Where(file => file.VideoId == ids[0])
            .SelectMany(file => file.Fingerprints).Where(print => print.Type == "phash" && print.Value != "")
            .OrderBy(print => print.Id).Select(print => print.Value).FirstOrDefaultAsync(ct);
    }
}
