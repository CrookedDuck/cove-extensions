using System.Text.Json;
using Cove.Core.Common;
using Cove.Core.Entities;
using Cove.Core.Interfaces;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace TimestampTrade;

/// <summary>What a sync did. <paramref name="Message"/> is shown on the job's line for the video.</summary>
public sealed record SyncResult(bool Changed, string Message);

/// <summary>What the site has for a video. Without <paramref name="Found"/>, <paramref name="Reason"/> says why there is nothing.</summary>
/// <param name="Existing">How many markers the video has.</param>
/// <param name="Own">How many of those did not come from the site.</param>
public sealed record Preview(bool Found, string? Reason, string? Title, string? Url, int Existing, int Own, IReadOnlyList<PreviewMarker> Markers,
    IReadOnlyList<PreviewUrl> Urls, IReadOnlyList<PreviewGroup> Groups, IReadOnlyList<PreviewGallery> Galleries, PreviewPictures? Pictures);
/// <param name="State">new, have, noTag, excluded, repeat, noTime or late. The last two can't be saved.</param>
/// <param name="NewTag">Cove has no such tag yet.</param>
/// <param name="Good">Nothing but the video's own markers speaks against it.</param>
public sealed record PreviewMarker(double Start, double? End, string Tag, string Title, string State, bool NewTag, bool Good);
/// <param name="Wanted">Would be saved by the settings.</param>
public sealed record PreviewUrl(string Url, bool Have, bool Wanted);
/// <param name="GroupId">The group in Cove, or null when it would be made.</param>
public sealed record PreviewGroup(string Id, string Title, DateOnly? Date, int? GroupId, bool Have, bool Wanted);
public sealed record PreviewGallery(int Id, string Title, bool Have, bool Wanted);
public sealed record PreviewPictures(int Count, bool HasFolder, bool Wanted);

public sealed record PickedMarker(double Start, string Tag);
/// <summary>What somebody picked from a <see cref="Preview"/>.</summary>
/// <param name="Replace">Delete the video's markers first, if any marker is picked.</param>
/// <param name="Groups">The site's ids.</param>
/// <param name="Galleries">Cove's ids.</param>
public sealed record Choice(List<PickedMarker>? Markers, bool Replace, List<string>? Urls, List<string>? Groups, List<int>? Galleries, bool Pictures);

/// <summary>Brings what timestamp.trade knows about one video into Cove.</summary>
public sealed class VideoSync(IServiceProvider services, Site site, Options options)
{
    public const string SourceKey = "timestamp-trade";
    public const string MarkerKind = "tag";

    private readonly DbContext _db = services.GetRequiredService<DbContext>();

    private sealed record VideoInfo(int Id, string? Title, string? Details, DateOnly? Date, int? StudioId, bool Clip, double Duration,
        List<string> Urls, List<string> RemoteIds, List<string> Tags, List<int> TagIds, List<int> PerformerIds, List<int> GalleryIds);

    /// <summary>The markers of a video: segments with a tag that a person made (or imported from Stash) or this extension added.</summary>
    public static IQueryable<Segment> MarkersOf(DbContext db)
        => db.Set<Segment>().Where(s => s.HostType == SegmentHostType.Video && s.TagId != null && s.Kind == MarkerKind
            && (s.SourceKey == "user" || s.SourceKey == SourceKey));

    private Task<VideoInfo?> LoadAsync(int videoId, CancellationToken ct)
        => _db.Set<Video>().AsNoTracking().Where(v => v.Id == videoId).Select(v => new VideoInfo(
                v.Id, v.Title, v.Details, v.Date, v.StudioId, v.ParentVideoId != null, v.PrimaryFile != null ? v.PrimaryFile.Duration : 0,
                v.Urls.Select(u => u.Url).ToList(), v.RemoteIds.Select(r => r.RemoteId).ToList(),
                v.VideoTags.Select(t => t.Tag!.Name).ToList(), v.VideoTags.Select(t => t.TagId).ToList(),
                v.VideoPerformers.Select(p => p.PerformerId).ToList(), v.VideoGalleries.Select(g => g.GalleryId).ToList()))
            .AsSplitQuery().SingleOrDefaultAsync(ct);

    /// <summary>Looks the video up. Without a scene, <c>Reason</c> says why.</summary>
    private async Task<(VideoInfo? Video, SiteScene? Scene, string Reason)> LookUpAsync(int videoId, SiteScene? known, CancellationToken ct)
    {
        var video = await LoadAsync(videoId, ct);
        if (video is null)
            return (null, null, "The video is gone.");
        if (video.Clip)
            return (video, null, "This is a clip of another video, so the site's times don't fit it.");
        if (ControlTags.Has(video.Tags, ControlTags.SkipSync))
            return (video, null, $"Has the tag {ControlTags.SkipSync}.");
        if (known is not null)
            return (video, known, "");

        var sceneId = video.Urls.Select(Site.SceneId).FirstOrDefault(id => id is not null);
        if (sceneId is null)
        {
            if (video.RemoteIds.Count == 0)
                return (video, null, "Has no StashDB or other metadata server ID to look it up by.");
            foreach (var remoteId in video.RemoteIds.Distinct())
                if ((sceneId = await site.FindSceneAsync(remoteId, ct)) is not null)
                    break;
        }
        return sceneId is not null && await site.SceneAsync(sceneId, ct) is { } scene
            ? (video, scene, "")
            : (video, null, "timestamp.trade doesn't know this video.");
    }

    /// <param name="automatic">Started by an edit, not by a person: then markers somebody made are never deleted.</param>
    public async Task<SyncResult> RunAsync(int videoId, bool automatic, CancellationToken ct)
    {
        var (video, scene, reason) = await LookUpAsync(videoId, null, ct);
        if (video is null || scene is null)
            return new SyncResult(false, reason);

        var done = new List<string>();
        var notes = new List<string>();
        if (options.CreateMarkers)
            await PickMarkersAsync(video, scene, automatic, done, notes, ct);
        await SaveUrlsAsync(video, WantedUrls(video, scene), done, ct);
        if (options.CreateGroups)
            foreach (var group in scene.Groups)
                await SaveGroupAsync(video, group, options.NewGroups, done, ct);
        if (options.LinkGalleries)
            await LinkGalleriesAsync(video, scene, null, done, ct);
        if (ControlTags.Has(video.Tags, ControlTags.AutoGallery))
            await SaveAutoGalleryAsync(video, scene, done, notes, ct);

        return Result(done, notes);
    }

    private static SyncResult Result(List<string> done, List<string> notes)
    {
        var message = done.Count > 0 ? string.Join(", ", done) + "." : "Nothing new.";
        return new SyncResult(done.Count > 0, char.ToUpperInvariant(message[0]) + message[1..] + string.Concat(notes.Select(note => " " + note)));
    }

    // ── One by one ──────────────────────────────────────────────────────

    /// <summary>What the site has for a video, with what Cove has of it already. Changes nothing.</summary>
    /// <param name="known">The scene from an earlier preview, or null to ask the site.</param>
    /// <returns>The scene to save from, and what to show.</returns>
    public async Task<(SiteScene? Scene, Preview Preview)> PreviewAsync(int videoId, SiteScene? known, CancellationToken ct)
    {
        var (video, scene, reason) = await LookUpAsync(videoId, known, ct);
        if (video is null || scene is null)
            return (null, new Preview(false, reason, null, null, 0, 0, [], [], [], [], null));

        var existing = await MarkersOf(_db).AsNoTracking().Where(s => s.HostId == video.Id).Select(s => new { s.TagId, s.StartSec, s.SourceKey }).ToListAsync(ct);
        var onVideo = existing.Select(s => new ExistingMarker(s.TagId!.Value, s.StartSec)).ToList();
        var tagIds = await KnownTagsAsync(scene.Markers, ct);
        var markers = Judge(video, scene).Select(j =>
        {
            int? tagId = tagIds.TryGetValue(j.Marker.Tag, out var id) ? id : null;
            var usable = j.Verdict is not (Verdict.NoTime or Verdict.Late);
            var state = usable && tagId is { } tag && !Markers.IsNew(tag, j.Marker.Start, onVideo) ? "have"
                : j.Verdict == Verdict.Good ? tagId is null && !options.CreateTags ? "noTag" : "new"
                : JsonNamingPolicy.CamelCase.ConvertName(j.Verdict.ToString());
            return new PreviewMarker(j.Marker.Start, j.Marker.End, j.Marker.Tag, j.Marker.Title, state, NewTag: tagId is null, Good: j.Verdict == Verdict.Good);
        }).ToList();

        var wanted = WantedUrls(video, scene);
        var urls = scene.Urls.Prepend(Site.ScenePrefix + scene.Id).Distinct(StringComparer.OrdinalIgnoreCase)
            .Select(url => new PreviewUrl(url, video.Urls.Contains(url, StringComparer.OrdinalIgnoreCase), wanted.Contains(url, StringComparer.OrdinalIgnoreCase))).ToList();

        var groups = new List<PreviewGroup>();
        foreach (var group in scene.Groups)
        {
            var groupId = await FindGroupAsync(group, ct);
            var have = groupId is not null && await _db.Set<GroupItem>().AnyAsync(i => i.GroupId == groupId && i.VideoId == video.Id, ct);
            groups.Add(new PreviewGroup(group.Id, group.Title, group.Date, groupId, have, options.CreateGroups && (groupId is not null || options.NewGroups)));
        }

        var galleries = new List<PreviewGallery>();
        foreach (var gallery in scene.Galleries.Where(g => g.Md5s.Count > 0))
            foreach (var match in await GalleriesFor(gallery).AsNoTracking().OrderBy(g => g.Id).Select(g => new { g.Id, g.Title }).ToListAsync(ct))
                if (galleries.All(g => g.Id != match.Id))
                    galleries.Add(new PreviewGallery(match.Id, match.Title ?? gallery.Title ?? $"Gallery {match.Id}", video.GalleryIds.Contains(match.Id), options.LinkGalleries));

        var pictures = new PreviewPictures(scene.Images.Count, options.DownloadFolder.Length > 0, ControlTags.Has(video.Tags, ControlTags.AutoGallery));
        return (scene, new Preview(true, null, scene.Title, Site.ScenePrefix + scene.Id, existing.Count, existing.Count(s => s.SourceKey != SourceKey),
            markers, urls, groups, galleries, pictures));
    }

    /// <summary>Saves what somebody picked from a preview, whatever the settings would have picked. Pictures are saved by <see cref="SavePicturesAsync"/>.</summary>
    /// <param name="known">The scene from the preview, or null to look it up again.</param>
    public async Task<SyncResult> SaveAsync(int videoId, SiteScene? known, Choice choice, CancellationToken ct)
    {
        var (video, scene, reason) = await LookUpAsync(videoId, known, ct);
        if (video is null || scene is null)
            return new SyncResult(false, reason);
        var done = new List<string>();
        var picked = Judge(video, scene).Where(j => j.Verdict is not (Verdict.NoTime or Verdict.Late)).Select(j => j.Marker)
            .Where(marker => (choice.Markers ?? []).Any(m => m.Start == marker.Start && m.Tag == marker.Tag))
            .DistinctBy(marker => (marker.Start, marker.Tag)).ToList();
        if (picked.Count > 0)
            await SaveMarkersAsync(video, picked, await MarkersOf(_db).Where(s => s.HostId == video.Id).ToListAsync(ct), choice.Replace, repeats: true, done, ct);
        // Only what the site has: the caller names things, it doesn't add its own.
        await SaveUrlsAsync(video, scene.Urls.Prepend(Site.ScenePrefix + scene.Id).Intersect(choice.Urls ?? [], StringComparer.OrdinalIgnoreCase).ToList(), done, ct);
        foreach (var group in scene.Groups.Where(g => (choice.Groups ?? []).Contains(g.Id)))
            await SaveGroupAsync(video, group, create: true, done, ct);
        if (choice.Galleries is { Count: > 0 } galleries)
            await LinkGalleriesAsync(video, scene, galleries, done, ct);
        return Result(done, []);
    }

    /// <summary>Saves the site's pictures of a video as a gallery.</summary>
    public async Task<SyncResult> SavePicturesAsync(int videoId, SiteScene? known, CancellationToken ct)
    {
        var (video, scene, reason) = await LookUpAsync(videoId, known, ct);
        if (video is null || scene is null)
            return new SyncResult(false, reason);
        var (done, notes) = (new List<string>(), new List<string>());
        await SaveAutoGalleryAsync(video, scene, done, notes, ct);
        return Result(done, notes);
    }

    // ── Markers ─────────────────────────────────────────────────────────

    /// <summary>Saves the site's markers by the settings.</summary>
    private async Task PickMarkersAsync(VideoInfo video, SiteScene scene, bool automatic, List<string> done, List<string> notes, CancellationToken ct)
    {
        var picked = Judge(video, scene).Where(j => j.Verdict == Verdict.Good).Select(j => j.Marker).ToList();
        if (picked.Count == 0)
        {
            notes.Add(scene.Markers.Count == 0 ? "The site has no markers for it." : "None of the site's markers fit.");
            return;
        }
        var existing = await MarkersOf(_db).Where(s => s.HostId == video.Id).ToListAsync(ct);
        var replace = options.Existing == ExistingMarkers.Replace && !(automatic && existing.Any(s => s.SourceKey != SourceKey));
        if (existing.Count > 0 && !replace && options.Existing != ExistingMarkers.Merge)
        {
            notes.Add("Its own markers were kept.");
            return;
        }
        if (!options.CreateTags)
        {
            var known = await KnownTagsAsync(picked, ct);
            if (picked.RemoveAll(marker => !known.ContainsKey(marker.Tag)) is > 0 and var left)
                notes.Add($"Left out {Count(left, "marker")} with a tag Cove doesn't have.");
        }
        await SaveMarkersAsync(video, picked, existing, replace, repeats: false, done, ct);
    }

    private List<(Marker Marker, Verdict Verdict)> Judge(VideoInfo video, SiteScene scene)
        => Markers.Judge(scene.Markers, Markers.ParseWords(options.ExcludedWords), Markers.ParseWords(options.OnlyWords), video.Duration);

    /// <summary>The tags Cove has for the markers, by the site's name for them. Cove also looks at aliases.</summary>
    private async Task<Dictionary<string, int>> KnownTagsAsync(IEnumerable<Marker> markers, CancellationToken ct)
    {
        var tags = services.GetRequiredService<ITagRepository>();
        var known = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var name in markers.Select(marker => marker.Tag).Where(name => !string.IsNullOrWhiteSpace(name)).Distinct(StringComparer.OrdinalIgnoreCase))
            if ((await tags.FindByNamesAsync([name], ct)).FirstOrDefault() is { } tag)
                known[name] = tag.Id;
        return known;
    }

    /// <param name="repeats">Also save markers with the same tag close to each other: somebody picked them one by one.</param>
    private async Task SaveMarkersAsync(VideoInfo video, List<Marker> picked, List<Segment> existing, bool replace, bool repeats, List<string> done, CancellationToken ct)
    {
        if (picked.Count == 0)
            return;
        var names = picked.Select(marker => marker.Tag).ToList();
        if (options.AddTag)
            names.Add(ControlTags.Marker);
        var tags = await services.GetRequiredService<ITagRepository>().FindOrCreateByNamesAsync(names, ct);
        int? extraTag = options.AddTag ? tags[ControlTags.Marker].Id : null;

        // Two of the site's names can be one tag here, through an alias, so look at the new ones as well.
        var known = replace ? [] : existing.Select(s => new ExistingMarker(s.TagId!.Value, s.StartSec)).ToList();
        var added = new List<Segment>();
        foreach (var marker in picked)
        {
            var tagId = tags[marker.Tag].Id;
            if (!Markers.IsNew(tagId, marker.Start, known))
                continue;
            if (!repeats)
                known.Add(new ExistingMarker(tagId, marker.Start));
            added.Add(new Segment
            {
                HostType = SegmentHostType.Video,
                HostId = video.Id,
                StartSec = marker.Start,
                EndSec = marker.End,
                TagId = tagId,
                Kind = MarkerKind,
                SourceKey = SourceKey,
                Title = options.AddTitlePrefix ? $"[TsTrade] {marker.Title}".TrimEnd() : marker.Title.Length > 0 ? marker.Title : null,
                // Where Cove's Stash import keeps a marker's other tags.
                Payload = extraTag is { } extra ? JsonSerializer.SerializeToDocument(new { secondaryTagIds = new[] { extra } }) : null,
            });
        }
        if (added.Count == 0)
            return;
        var covers = new List<string>();
        if (replace && existing.Count > 0)
        {
            // The same markers again: leave them, so their pictures don't have to be made anew.
            if (existing.Count == added.Count && added.All(a => existing.Any(e => e.TagId == a.TagId && e.StartSec == a.StartSec && e.EndSec == a.EndSec && e.Title == a.Title)))
                return;
            covers.AddRange(existing.Select(s => s.ImageBlobId).OfType<string>());
            _db.Set<Segment>().RemoveRange(existing);
        }
        _db.Set<Segment>().AddRange(added);
        await _db.SaveChangesAsync(ct);
        services.GetService<ISegmentSpanCacheInvalidator>()?.InvalidateVideo(video.Id);
        if (services.GetService<IBlobService>() is { } blobs)
            foreach (var cover in covers)
                await blobs.DeleteBlobAsync(cover, ct);
        done.Add($"added {Count(added.Count, "marker")}{(replace && existing.Count > 0 ? $" in place of {existing.Count}" : "")}");
    }

    // ── Addresses, groups and galleries ─────────────────────────────────

    /// <summary>The URLs to save by the settings.</summary>
    private List<string> WantedUrls(VideoInfo video, SiteScene scene)
    {
        var urls = new List<string>();
        if (options.AddSiteUrl && !video.Urls.Any(url => Site.SceneId(url) is not null))
            urls.Add(Site.ScenePrefix + scene.Id);
        if (options.ExtraUrls)
            urls.AddRange(scene.Urls.Where(options.WantsUrl));
        return urls;
    }

    private async Task SaveUrlsAsync(VideoInfo video, IEnumerable<string> urls, List<string> done, CancellationToken ct)
    {
        var missing = urls.Distinct(StringComparer.OrdinalIgnoreCase).Except(video.Urls, StringComparer.OrdinalIgnoreCase).ToList();
        if (missing.Count == 0)
            return;
        _db.Set<VideoUrl>().AddRange(missing.Select(url => new VideoUrl { VideoId = video.Id, Url = url }));
        await _db.SaveChangesAsync(ct);
        done.Add($"added {Count(missing.Count, "URL")}");
    }

    private static List<string> UrlsOf(SiteGroup group) => [Site.GroupPrefix + group.Id, .. group.Urls];

    private async Task<int?> FindGroupAsync(SiteGroup found, CancellationToken ct)
    {
        var urls = UrlsOf(found);
        var groups = _db.Set<Group>().Where(g => g.Kind == GroupKind.Static);
        var name = found.Title.ToLowerInvariant();
        return await groups.Where(g => g.Urls.Any(u => urls.Contains(u.Url))).OrderBy(g => g.Id).Select(g => (int?)g.Id).FirstOrDefaultAsync(ct)
            // The same name, unless the dates say it is another one.
            ?? await groups.Where(g => g.Name.ToLower() == name && (g.Date == null || found.Date == null || g.Date == found.Date))
                .OrderBy(g => g.Id).Select(g => (int?)g.Id).FirstOrDefaultAsync(ct);
    }

    private async Task SaveGroupAsync(VideoInfo video, SiteGroup found, bool create, List<string> done, CancellationToken ct)
    {
        var groupId = await FindGroupAsync(found, ct);
        if (groupId is null && !create)
            return;
        var created = groupId is null;
        if (groupId is null)
        {
            var group = new Group
            {
                Name = found.Title,
                Synopsis = found.Description,
                Date = found.Date,
                StudioId = video.StudioId,
                Urls = [.. UrlsOf(found).Distinct(StringComparer.OrdinalIgnoreCase).Select(url => new GroupUrl { Url = url })],
            };
            _db.Set<Group>().Add(group);
            await _db.SaveChangesAsync(ct);
            groupId = group.Id;
        }

        var items = await _db.Set<GroupItem>().AsNoTracking().Where(i => i.GroupId == groupId).Select(i => new { i.OrderIndex, i.VideoId }).ToListAsync(ct);
        if (items.Any(i => i.VideoId == video.Id))
            return;
        // Sub-groups share the items' sequence.
        var taken = items.Select(i => i.OrderIndex)
            .Concat(await _db.Set<GroupRelation>().AsNoTracking().Where(r => r.ContainingGroupId == groupId).Select(r => r.OrderIndex).ToListAsync(ct)).ToHashSet();
        _db.Set<GroupItem>().Add(new GroupItem
        {
            GroupId = groupId.Value,
            Kind = GroupItemKind.Video,
            HostType = "video",
            HostId = video.Id,
            VideoId = video.Id,
            Title = video.Title,
            OrderIndex = found.SceneIndex is { } index && !taken.Contains(index) ? index : taken.Count > 0 ? taken.Max() + 1 : 0,
        });
        await _db.SaveChangesAsync(ct);
        done.Add($"{(created ? "created the group" : "added it to the group")} \"{found.Title}\"");
    }

    private IQueryable<Gallery> GalleriesFor(SiteGallery found)
    {
        var md5s = found.Md5s.ToList();
        return _db.Set<Gallery>().Where(g => g.Files.Any(f => f.Fingerprints.Any(p => p.Type == "md5" && md5s.Contains(p.Value)))
            && !g.GalleryTags.Any(t => t.Tag!.Name == ControlTags.SkipSync));
    }

    /// <param name="only">The galleries picked, or null for all that match.</param>
    private async Task LinkGalleriesAsync(VideoInfo video, SiteScene scene, IReadOnlyCollection<int>? only, List<string> done, CancellationToken ct)
    {
        foreach (var found in scene.Galleries.Where(g => g.Md5s.Count > 0))
        {
            var galleries = await GalleriesFor(found).Include(g => g.Urls).OrderBy(g => g.Id).ToListAsync(ct);
            foreach (var gallery in galleries.Where(g => only is null || only.Contains(g.Id)))
            {
                var link = !video.GalleryIds.Contains(gallery.Id);
                if (link)
                {
                    _db.Set<VideoGallery>().Add(new VideoGallery { VideoId = video.Id, GalleryId = gallery.Id });
                    video.GalleryIds.Add(gallery.Id);
                }
                if (gallery.Urls.Count == 0)
                    foreach (var url in found.Urls)
                        gallery.Urls.Add(new GalleryUrl { Url = url });
                gallery.StudioId ??= video.StudioId;
                await _db.SaveChangesAsync(ct);
                if (link)
                    done.Add($"linked the gallery \"{gallery.Title ?? gallery.Id.ToString(System.Globalization.CultureInfo.InvariantCulture)}\"");
            }
        }
    }

    // ── The site's pictures as a gallery ────────────────────────────────

    private async Task SaveAutoGalleryAsync(VideoInfo video, SiteScene scene, List<string> done, List<string> notes, CancellationToken ct)
    {
        if (scene.Images.Count == 0)
        {
            notes.Add("The site has no pictures for a gallery.");
            return;
        }
        if (string.IsNullOrWhiteSpace(options.DownloadFolder))
        {
            notes.Add("No gallery was made: set a download folder in Timestamp Trade's settings.");
            return;
        }
        var root = FilesystemPaths.ToNativePath(options.DownloadFolder);
        var tags = await services.GetRequiredService<ITagRepository>().FindOrCreateByNamesAsync(
            [ControlTags.AutoGallery, ControlTags.SkipSubmit, ControlTags.Cover, ControlTags.GalleryImage], ct);
        var autoId = tags[ControlTags.AutoGallery].Id;
        var address = Site.ScenePrefix + scene.Id;
        var galleryId = await _db.Set<Gallery>().AsNoTracking()
            .Where(g => g.GalleryTags.Any(t => t.TagId == autoId) && (video.GalleryIds.Contains(g.Id) || g.Urls.Any(u => u.Url == address)))
            .OrderBy(g => g.Id).Select(g => (int?)g.Id).FirstOrDefaultAsync(ct);
        if (galleryId is null)
        {
            var gallery = new Gallery
            {
                Title = video.Title,
                Details = video.Details,
                Date = video.Date,
                StudioId = video.StudioId,
                Urls = [.. video.Urls.Append(address).Distinct(StringComparer.OrdinalIgnoreCase).Select(url => new GalleryUrl { Url = url })],
                GalleryTags = [.. video.TagIds.Append(autoId).Append(tags[ControlTags.SkipSubmit].Id).Distinct().Select(id => new GalleryTag { TagId = id })],
                GalleryPerformers = [.. video.PerformerIds.Select(id => new GalleryPerformer { PerformerId = id })],
            };
            _db.Set<Gallery>().Add(gallery);
            await _db.SaveChangesAsync(ct);
            galleryId = gallery.Id;
            done.Add("made a gallery");
        }
        if (!video.GalleryIds.Contains(galleryId.Value))
        {
            _db.Set<VideoGallery>().Add(new VideoGallery { VideoId = video.Id, GalleryId = galleryId.Value });
            await _db.SaveChangesAsync(ct);
        }

        var folder = Path.Combine(root, "scene-" + string.Concat(scene.Id.Where(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_')));
        Directory.CreateDirectory(folder);
        var scans = services.GetRequiredService<IScanService>();
        var (saved, failed, covers, others) = (0, 0, 0, 0);
        foreach (var image in scene.Images)
        {
            var number = image.Cover ? ++covers : ++others;
            if (await _db.Set<ImageUrl>().AsNoTracking().Where(u => u.Url == image.Url).Select(u => (int?)u.ImageId).FirstOrDefaultAsync(ct) is { } known)
            {
                if (!await _db.Set<ImageGallery>().AnyAsync(l => l.ImageId == known && l.GalleryId == galleryId, ct))
                {
                    _db.Set<ImageGallery>().Add(new ImageGallery { ImageId = known, GalleryId = galleryId.Value });
                    await _db.SaveChangesAsync(ct);
                }
                continue;
            }
            if (await site.ImageAsync(image.Url, ct) is not { } picture)
            {
                failed++;
                continue;
            }
            var kind = image.Cover ? "cover" : "gallery";
            var path = Path.Combine(folder, $"{kind}-{number:000}{picture.Extension}");
            await File.WriteAllBytesAsync(path, picture.Bytes, ct);
            int imageId;
            try
            {
                imageId = await scans.ImportDownloadedImageAsync(path, null, ct);
            }
            catch (InvalidDataException)
            {
                // Not a picture after all.
                File.Delete(path);
                failed++;
                continue;
            }
            await DescribeImageAsync(imageId, $"{(image.Cover ? "Cover" : "Gallery")} {number}", image.Url, galleryId.Value, video,
                [autoId, tags[ControlTags.SkipSubmit].Id, tags[image.Cover ? ControlTags.Cover : ControlTags.GalleryImage].Id], ct);
            saved++;
        }
        if (saved > 0)
            done.Add($"saved {Count(saved, "picture")}");
        if (failed > 0)
            notes.Add($"{Count(failed, "picture")} could not be downloaded.");
    }

    private async Task DescribeImageAsync(int imageId, string title, string url, int galleryId, VideoInfo video, int[] tagIds, CancellationToken ct)
    {
        var image = await _db.Set<Image>().Include(i => i.Urls).Include(i => i.ImageTags).Include(i => i.ImagePerformers).Include(i => i.ImageGalleries)
            .AsSplitQuery().SingleAsync(i => i.Id == imageId, ct);
        image.Title = title;
        image.StudioId ??= video.StudioId;
        image.Date ??= video.Date;
        image.Urls.Add(new ImageUrl { Url = url });
        foreach (var id in tagIds.Except(image.ImageTags.Select(t => t.TagId)).ToList())
            image.ImageTags.Add(new ImageTag { TagId = id });
        foreach (var id in video.PerformerIds.Except(image.ImagePerformers.Select(p => p.PerformerId)).ToList())
            image.ImagePerformers.Add(new ImagePerformer { PerformerId = id });
        if (image.ImageGalleries.All(g => g.GalleryId != galleryId))
            image.ImageGalleries.Add(new ImageGallery { GalleryId = galleryId });
        await _db.SaveChangesAsync(ct);
    }

    internal static string Count(int n, string word) => $"{n} {word}{(n == 1 ? "" : "s")}";
}
