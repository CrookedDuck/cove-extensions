using System.Text.Json;
using Cove.Core.Auth;
using Cove.Core.Entities;
using Cove.Plugins;
using Cove.Sdk;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;

namespace SegmentCount;

public sealed record CountRequest(List<int>? Ids, bool? Faces);

/// <summary>
/// Segment Count: puts a segment count on every video card, in the row with the performer and tag counts,
/// the way Stash shows a scene's markers. Hovering it lists the segments; each one opens the video at its start.
/// The cards on a page ask for their counts together, in one request to the endpoint below.
/// </summary>
public sealed class SegmentCountExtension : FullExtensionBase
{
    private const string SettingsTab = "segment-count";

    /// <summary>The most videos one request may ask about (a list page shows at most a few hundred cards).</summary>
    public const int MaxVideosPerRequest = 500;

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private string RouteBase => "/api/extensions/" + Id;

    public override UIManifest GetUIManifest() => ManifestBuilder()
        .AddSlot("video-card-content", "SegmentCountBadge")
        .AddSettingsTab(SettingsTab, "Segment Count", icon: "map-pin", order: 285, parentTabKey: "my-lists-wall",
            description: "Which segments the count on video cards includes.")
        .AddSettingsSection(SettingsTab, "Segment Count", "SegmentCountSettings", id: "segment-count-settings")
        .Build();

    public override void MapEndpoints(IEndpointRouteBuilder endpoints)
    {
        // The count and the first segments of each video asked for. Face detections are left out unless
        // the request asks for them, since face detection can add hundreds of segments to one video.
        endpoints.MapPost(RouteBase + "/videos", async (CountRequest body, DbContext db, CancellationToken ct) =>
            {
                var ids = (body.Ids ?? []).Where(id => id > 0).Distinct().Take(MaxVideosPerRequest).ToList();
                if (ids.Count == 0)
                    return Results.Json(new { videos = Array.Empty<object>() }, Json);
                var faces = body.Faces == true;

                var rows = await db.Set<Segment>().AsNoTracking()
                    .Where(s => s.HostType == SegmentHostType.Video && ids.Contains(s.HostId))
                    .Where(s => faces || s.Kind == null || s.Kind != "face")
                    .Select(s => new SegmentRow(s.HostId, s.Id, s.StartSec, s.EndSec, s.Title,
                        s.Tag != null ? s.Tag.Name : null, s.Kind))
                    .ToListAsync(ct);

                return Results.Json(new { videos = SegmentSummary.Summarize(ids, rows) }, Json);
            })
            .RequireCovePermission(Permissions.VideosRead, Permissions.SegmentsRead)
            .WithName("SegmentCountVideos");
    }
}
