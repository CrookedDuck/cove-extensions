using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Serialization;
using Cove.Core.Auth;
using Cove.Core.Entities;
using Cove.Plugins;
using Cove.Sdk;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using CoveConfiguration = Cove.Core.Interfaces.CoveConfiguration;

namespace TitleFixer;

public sealed record VideosRequest(List<int>? Ids);
public sealed record KeepRequest(string? Title);

/// <summary>
/// Title Fixer: a filter on the Videos page for videos whose title is only the file name, and an editor that goes through
/// them one after another. The page saves titles through Cove's own video API; the server judges titles and suggests new ones.
/// </summary>
public sealed class TitleFixerExtension : FullExtensionBase
{
    public const string FilterId = "filename-title";
    private const string KeptKey = "kept";
    private const int MaxVideos = 50;

    private static readonly string[] Videos = ["video"];

    internal static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
    };

    private readonly SemaphoreSlim _keeping = new(1, 1);
    private CoveConfiguration? _config;

    private string RouteBase => "/api/extensions/" + Id;

    public override void ConfigureServices(IServiceCollection services, ExtensionContext context)
        => services.AddScoped<IExtensionEntityFilterProvider>(provider => new FilenameTitleFilter(provider.GetRequiredService<DbContext>(), LoadKeptAsync));

    public override Task InitializeAsync(IServiceProvider services, CancellationToken ct = default)
    {
        _config = services.GetService<CoveConfiguration>();
        // Reads the word list now, so the first use of the filter doesn't wait for it.
        _ = Task.Run(() => TitleJudge.Read("warm up"), CancellationToken.None);
        return base.InitializeAsync(services, ct);
    }

    public override UIManifest GetUIManifest() => ManifestBuilder()
        .AddExtensionListFilter("videos", "filename-title", "Title Fixer: Problem", "enum", FilterId, order: 10,
            modifiers: ["EQUALS", "NOT_EQUALS"],
            options:
            [
                new(FilenameTitleFilter.Needs, "Any problem"),
                new(FilenameTitleFilter.Random, "Random characters"),
                new(FilenameTitleFilter.Untidy, "Untidy file name"),
                new(FilenameTitleFilter.Any, "Same as file name"),
            ])
        .AddSlot("videos-list-toolbar-end", "FixTitlesButton")
        .AddAction("fix-selected-titles", "Fix titles", "bulk", Videos, "type", null, "fixTitles", 40, Permissions.VideosWrite)
        .AddAction("fix-title", "Fix title", "toolbar", Videos, "type", null, "fixTitles", 40, Permissions.VideosWrite)
        .Build();

    public override void MapEndpoints(IEndpointRouteBuilder endpoints)
    {
        // What the editor shows for some videos, with suggested titles.
        endpoints.MapPost(RouteBase + "/videos", async (VideosRequest body, DbContext db, CancellationToken ct) =>
            {
                var ids = (body.Ids ?? []).Where(id => id > 0).Distinct().Take(MaxVideos).ToList();
                return Results.Json(new { videos = await DescribeAsync(db, ids, ct) }, Json);
            })
            .RequireCovePermission(Permissions.VideosRead)
            .WithName("TitleFixerVideos");

        // Remembers a title someone settled on although it still looks like a file name, so the filter leaves the video alone.
        // Without a title it forgets the video again (Undo).
        endpoints.MapPost(RouteBase + "/keep/{id:int}", async (int id, KeepRequest body, DbContext db, CancellationToken ct) =>
            {
                var video = await db.Set<Video>().AsNoTracking().Where(v => v.Id == id).Select(v => new { v.Id, v.Title }).FirstOrDefaultAsync(ct);
                if (video is null)
                    return Results.NotFound(new { error = "The video is gone." });
                var names = await FileNamesAsync(db, [video.Id], ct);
                var flagged = body.Title is not null && TitleJudge.NeedsTitle(TitleJudge.Judge(body.Title, names.GetValueOrDefault(video.Id) ?? []), body.Title);
                await _keeping.WaitAsync(ct);
                try
                {
                    var kept = await LoadKeptAsync(ct);
                    var changed = flagged ? !kept.TryGetValue(id, out var before) || before != body.Title : kept.Remove(id);
                    if (flagged)
                        kept[id] = body.Title!;
                    if (changed)
                        await Store.SetAsync(KeptKey, JsonSerializer.Serialize(kept), ct);
                }
                finally
                {
                    _keeping.Release();
                }
                return Results.Json(new { kept = flagged }, Json);
            })
            .RequireCovePermission(Permissions.VideosWrite)
            .RequireCoveEntityAccess(EntityKinds.Video, "id", Permissions.VideosWrite)
            .WithName("TitleFixerKeep");
    }

    private async Task<Dictionary<int, string>> LoadKeptAsync(CancellationToken ct)
    {
        var json = await Store.GetAsync(KeptKey, ct);
        if (string.IsNullOrWhiteSpace(json))
            return [];
        try
        {
            return JsonSerializer.Deserialize<Dictionary<int, string>>(json) ?? [];
        }
        catch (JsonException)
        {
            return [];
        }
    }

    /// <summary>Each video's file names, the primary file first.</summary>
    internal static async Task<Dictionary<int, List<string>>> FileNamesAsync(DbContext db, IReadOnlyCollection<int> ids, CancellationToken ct)
    {
        var rows = await db.Set<VideoFile>().AsNoTracking()
            .Where(f => f.VideoId != null && ids.Contains(f.VideoId.Value))
            .OrderBy(f => f.Video!.PrimaryFileId == f.Id ? 0 : 1).ThenBy(f => f.Id)
            .Select(f => new { VideoId = f.VideoId!.Value, f.Basename })
            .ToListAsync(ct);
        return rows.GroupBy(r => r.VideoId).ToDictionary(g => g.Key, g => g.Select(r => r.Basename).ToList());
    }

    private async Task<List<object>> DescribeAsync(DbContext db, List<int> ids, CancellationToken ct)
    {
        var videos = await db.Set<Video>().AsNoTracking().AsSplitQuery().Where(v => ids.Contains(v.Id))
            .Select(v => new
            {
                v.Id, v.Title, v.Date, v.PrimaryFileId, v.UpdatedAt,
                Studio = v.Studio == null ? null : v.Studio.Name,
                Urls = v.Urls.Select(u => u.Url).ToList(),
                Performers = v.VideoPerformers.Select(p => p.Performer!.Name).ToList(),
                Tags = v.VideoTags.Select(t => t.Tag!.Name).ToList(),
            })
            .ToListAsync(ct);
        var files = await db.Set<VideoFile>().AsNoTracking().Where(f => f.VideoId != null && ids.Contains(f.VideoId.Value))
            .Select(f => new { f.Id, VideoId = f.VideoId!.Value, f.Basename, f.Path, f.ParentFolderId, f.Width, f.Height, f.Duration, InZip = f.ZipFileId != null })
            .ToListAsync(ct);
        var folderIds = files.Select(f => f.ParentFolderId).Distinct().ToList();
        var inFolder = await db.Set<VideoFile>().AsNoTracking().Where(f => folderIds.Contains(f.ParentFolderId))
            .GroupBy(f => f.ParentFolderId).Select(g => new { g.Key, Count = g.Count() }).ToDictionaryAsync(g => g.Key, g => g.Count, ct);
        var roots = (_config?.CovePaths ?? []).Select(p => p.Path.Replace('\\', '/').TrimEnd('/')).ToHashSet(StringComparer.OrdinalIgnoreCase);

        var byVideo = files.ToLookup(f => f.VideoId);
        var primary = videos.ToDictionary(v => v.Id, v => byVideo[v.Id].OrderBy(f => f.Id == v.PrimaryFileId ? 0 : 1).ThenBy(f => f.Id).FirstOrDefault());
        var ffprobe = LocateFfprobe();
        var embedded = new System.Collections.Concurrent.ConcurrentDictionary<int, string?>();
        await Parallel.ForEachAsync(videos.Where(v => primary[v.Id] is { InZip: false }), new ParallelOptions { MaxDegreeOfParallelism = 4, CancellationToken = ct },
            async (video, token) => embedded[video.Id] = await EmbeddedTitleAsync(ffprobe, primary[video.Id]!.Path, token));

        return ids.Select(id => videos.FirstOrDefault(v => v.Id == id)).Where(v => v is not null).Select(v =>
        {
            var file = primary[v!.Id];
            var folder = file is null ? null : file.Path.Replace('\\', '/');
            folder = folder is null || !folder.Contains('/') ? null : folder[..folder.LastIndexOf('/')];
            var siblings = file is null ? 0 : inFolder.GetValueOrDefault(file.ParentFolderId);
            var performers = v.Performers.Where(n => !string.IsNullOrWhiteSpace(n)).Order(StringComparer.OrdinalIgnoreCase).ToList();
            var date = v.Date?.ToString("yyyy-MM-dd");
            var suggestions = Suggestions.For(new Clues(file?.Basename, embedded.GetValueOrDefault(v.Id), v.Urls,
                folder is null || roots.Contains(folder) ? null : folder[(folder.LastIndexOf('/') + 1)..], siblings, performers, v.Studio, date));
            return (object)new
            {
                v.Id,
                v.Title,
                kind = TitleJudge.Judge(v.Title, byVideo[v.Id].OrderBy(f => f.Id == v.PrimaryFileId ? 0 : 1).Select(f => f.Basename)),
                fileName = file?.Basename,
                path = file?.Path,
                width = file?.Width,
                height = file?.Height,
                duration = file?.Duration,
                v.Studio,
                date,
                performers,
                tags = v.Tags.Order(StringComparer.OrdinalIgnoreCase).ToList(),
                suggestions,
                prefill = Suggestions.Prefill(suggestions, siblings),
                version = v.UpdatedAt.Ticks,
            };
        }).ToList();
    }

    private string LocateFfprobe()
    {
        if (File.Exists(_config?.FfprobePath))
            return _config!.FfprobePath!;
        var exe = OperatingSystem.IsWindows() ? "ffprobe.exe" : "ffprobe";
        if (File.Exists(_config?.FfmpegPath) && Path.Combine(Path.GetDirectoryName(_config!.FfmpegPath!) ?? "", exe) is var sibling && File.Exists(sibling))
            return sibling;
        return exe;
    }

    /// <summary>The title stored in the video file itself, or null when there is none or ffprobe can't say.</summary>
    private static async Task<string?> EmbeddedTitleAsync(string ffprobe, string path, CancellationToken ct)
    {
        if (!File.Exists(path))
            return null;
        var start = new ProcessStartInfo(ffprobe) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true };
        foreach (var argument in new[] { "-v", "error", "-show_entries", "format_tags=title", "-of", "default=noprint_wrappers=1:nokey=1", path })
            start.ArgumentList.Add(argument);
        using var process = new Process { StartInfo = start };
        try
        {
            if (!process.Start())
                return null;
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            return null;
        }
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(10));
        try
        {
            var errors = process.StandardError.ReadToEndAsync(timeout.Token);
            var output = await process.StandardOutput.ReadToEndAsync(timeout.Token);
            await errors;
            await process.WaitForExitAsync(timeout.Token);
            return process.ExitCode == 0 && !string.IsNullOrWhiteSpace(output) ? output.Trim() : null;
        }
        catch (OperationCanceledException)
        {
            try { process.Kill(entireProcessTree: true); } catch (InvalidOperationException) { }
            ct.ThrowIfCancellationRequested();
            return null;
        }
    }
}

/// <summary>Runs the "Title Fixer: Problem" filter for the Videos page.</summary>
public sealed class FilenameTitleFilter(DbContext db, Func<CancellationToken, Task<Dictionary<int, string>>> loadKept) : IExtensionEntityFilterProvider
{
    public const string Needs = "needs";
    public const string Random = "random";
    public const string Untidy = "untidy";
    public const string Any = "any";

    private Dictionary<int, string>? _kept;

    public IReadOnlyCollection<ExtensionEntityFilterDefinition> Filters { get; } = [new(TitleFixerExtension.FilterId, "videos")];

    public async Task<ExtensionEntityFilterResult> ResolveAsync(ExtensionEntityFilterRequest request, CancellationToken ct)
    {
        var which = request.Value.GetString() ?? Needs;
        var negate = request.Modifier.Equals("notEquals", StringComparison.OrdinalIgnoreCase);
        // Titles someone chose to keep count as proper ones, except when asked for every file name.
        var kept = _kept ??= await loadKept(ct);
        var ids = request.CandidateIds;
        var titles = await db.Set<Video>().AsNoTracking().Where(v => ids.Contains(v.Id)).Select(v => new { v.Id, v.Title }).ToListAsync(ct);
        var names = await TitleFixerExtension.FileNamesAsync(db, ids.ToList(), ct);
        var matching = titles
            .Where(v => Matches(which, TitleJudge.Judge(v.Title, names.GetValueOrDefault(v.Id) ?? []), v.Title,
                kept.TryGetValue(v.Id, out var title) && title == (v.Title ?? "")) != negate)
            .Select(v => v.Id)
            .ToList();
        return new ExtensionEntityFilterResult(matching, "1");
    }

    public static bool Matches(string which, TitleKind kind, string? title, bool kept) => which switch
    {
        Any => kind != TitleKind.Own,
        Random => !kept && kind == TitleKind.Random,
        Untidy => !kept && kind == TitleKind.Untidy,
        _ => !kept && TitleJudge.NeedsTitle(kind, title),
    };
}
