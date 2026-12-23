using System.Text.Json;
using Cove.Core.Common;
using Cove.Core.Entities;
using Cove.Core.Interfaces;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace TimestampTrade;

/// <summary>What a sync did. <paramref name="Message"/> is shown on the job's line for the video.</summary>
public sealed record SyncResult(bool Changed, string Message);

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

    /// <param name="automatic">Started by an edit, not by a person: then markers somebody made are never deleted.</param>
    public async Task<SyncResult> RunAsync(int videoId, bool automatic, CancellationToken ct)
    {
        var video = await _db.Set<Video>().AsNoTracking().Where(v => v.Id == videoId).Select(v => new VideoInfo(
                v.Id, v.Title, v.Details, v.Date, v.StudioId, v.ParentVideoId != null, v.PrimaryFile != null ? v.PrimaryFile.Duration : 0,
                v.Urls.Select(u => u.Url).ToList(), v.RemoteIds.Select(r => r.RemoteId).ToList(),
                v.VideoTags.Select(t => t.Tag!.Name).ToList(), v.VideoTags.Select(t => t.TagId).ToList(),
                v.VideoPerformers.Select(p => p.PerformerId).ToList(), v.VideoGalleries.Select(g => g.GalleryId).ToList()))
            .AsSplitQuery().SingleOrDefaultAsync(ct);
        if (video is null)
            return new SyncResult(false, "The video is gone.");
        if (video.Clip)
            return new SyncResult(false, "This is a clip of another video, so the site's times don't fit it.");
        if (ControlTags.Has(video.Tags, ControlTags.SkipSync))
            return new SyncResult(false, $"Has the tag {ControlTags.SkipSync}.");

        var sceneId = video.Urls.Select(Site.SceneId).FirstOrDefault(id => id is not null);
        if (sceneId is null)
        {
            if (video.RemoteIds.Count == 0)
                return new SyncResult(false, "Has no StashDB or other metadata server ID to look it up by.");
            foreach (var remoteId in video.RemoteIds.Distinct())
                if ((sceneId = await site.FindSceneAsync(remoteId, ct)) is not null)
                    break;
        }
        if (sceneId is null || await site.SceneAsync(sceneId, ct) is not { } scene)
            return new SyncResult(false, "timestamp.trade doesn't know this video.");

        var done = new List<string>();
        var notes = new List<string>();
        if (options.CreateMarkers)
            await SaveMarkersAsync(video, scene, automatic, done, notes, ct);
        await SaveUrlsAsync(video, scene, done, ct);
        if (options.CreateGroups)
            foreach (var group in scene.Groups)
                await SaveGroupAsync(video, group, done, ct);
        if (options.LinkGalleries)
            await LinkGalleriesAsync(video, scene, done, ct);
        if (ControlTags.Has(video.Tags, ControlTags.AutoGallery))
            await SaveAutoGalleryAsync(video, scene, done, notes, ct);

        var message = done.Count > 0 ? string.Join(", ", done) + "." : "Nothing new.";
        return new SyncResult(done.Count > 0, char.ToUpperInvariant(message[0]) + message[1..] + string.Concat(notes.Select(note => " " + note)));
    }

    // ── Markers ─────────────────────────────────────────────────────────

    private async Task SaveMarkersAsync(VideoInfo video, SiteScene scene, bool automatic, List<string> done, List<string> notes, CancellationToken ct)
    {
        var picked = Markers.Pick(scene.Markers, Markers.ParseWords(options.ExcludedWords), video.Duration);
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

    private async Task SaveUrlsAsync(VideoInfo video, SiteScene scene, List<string> done, CancellationToken ct)
    {
        var urls = new List<string>();
        if (options.AddSiteUrl && !video.Urls.Any(url => Site.SceneId(url) is not null))
            urls.Add(Site.ScenePrefix + scene.Id);
        if (options.ExtraUrls)
            urls.AddRange(scene.Urls);
        var missing = urls.Distinct(StringComparer.OrdinalIgnoreCase).Except(video.Urls, StringComparer.OrdinalIgnoreCase).ToList();
        if (missing.Count == 0)
            return;
        _db.Set<VideoUrl>().AddRange(missing.Select(url => new VideoUrl { VideoId = video.Id, Url = url }));
        await _db.SaveChangesAsync(ct);
        done.Add($"added {Count(missing.Count, "URL")}");
    }

    private async Task SaveGroupAsync(VideoInfo video, SiteGroup found, List<string> done, CancellationToken ct)
    {
        List<string> urls = [Site.GroupPrefix + found.Id, .. found.Urls];
        var groups = _db.Set<Group>().Where(g => g.Kind == GroupKind.Static);
        var name = found.Title.ToLowerInvariant();
        var groupId = await groups.Where(g => g.Urls.Any(u => urls.Contains(u.Url))).OrderBy(g => g.Id).Select(g => (int?)g.Id).FirstOrDefaultAsync(ct)
            // The same name, unless the dates say it is another one.
            ?? await groups.Where(g => g.Name.ToLower() == name && (g.Date == null || found.Date == null || g.Date == found.Date))
                .OrderBy(g => g.Id).Select(g => (int?)g.Id).FirstOrDefaultAsync(ct);
        var created = groupId is null;
        if (groupId is null)
        {
            var group = new Group
            {
                Name = found.Title,
                Synopsis = found.Description,
                Date = found.Date,
                StudioId = video.StudioId,
                Urls = [.. urls.Distinct(StringComparer.OrdinalIgnoreCase).Select(url => new GroupUrl { Url = url })],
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

    private async Task LinkGalleriesAsync(VideoInfo video, SiteScene scene, List<string> done, CancellationToken ct)
    {
        foreach (var found in scene.Galleries.Where(g => g.Md5s.Count > 0))
        {
            var md5s = found.Md5s.ToList();
            var galleries = await _db.Set<Gallery>().Include(g => g.Urls)
                .Where(g => g.Files.Any(f => f.Fingerprints.Any(p => p.Type == "md5" && md5s.Contains(p.Value)))
                    && !g.GalleryTags.Any(t => t.Tag!.Name == ControlTags.SkipSync)).ToListAsync(ct);
            foreach (var gallery in galleries)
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
