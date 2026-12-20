using System.Text.Json;
using Cove.Core.Auth;
using Cove.Core.Entities;
using Cove.Plugins;
using Cove.Sdk;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;

namespace DvdShelf;

public sealed record CaseRequest(List<int>? Ids);

/// <summary>
/// DVD Shelf: draws each group card's cover as a DVD or Blu-ray case, with a portrait cover, a spine, the
/// running time and the back cover on hover. The cover is Cove's own (an <c>entity.media</c> override); the
/// cards on a page ask for their back covers and running times together, in one request to the endpoint below.
/// </summary>
public sealed class DvdShelfExtension : FullExtensionBase
{
    private const string SettingsTab = "dvd-shelf";

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private string RouteBase => "/api/extensions/" + Id;

    public override UIManifest GetUIManifest() => ManifestBuilder()
        .OverrideComponent("entity.media", "DvdCaseMedia")
        .AddSlot("groups-list-toolbar-end", "DvdShelfToggle")
        .AddSettingsTab(SettingsTab, "DVD Shelf", icon: "disc-3", order: 286, parentTabKey: "my-lists-wall",
            description: "How group cards look as DVD and Blu-ray cases.")
        .AddSettingsSection(SettingsTab, "DVD Shelf", "DvdShelfSettings", id: "dvd-shelf-settings")
        .Build();

    public override void MapEndpoints(IEndpointRouteBuilder endpoints)
    {
        endpoints.MapPost(RouteBase + "/groups", async (CaseRequest body, DbContext db, CancellationToken ct) =>
            {
                var ids = GroupCases.NormalizeIds(body.Ids);
                if (ids.Count == 0)
                    return Results.Json(new { groups = Array.Empty<GroupCase>() }, Json);

                var rows = await db.Set<Group>().AsNoTracking()
                    .Where(g => ids.Contains(g.Id))
                    .Select(g => new { g.Id, Back = g.BackImageBlobId != null, g.Duration })
                    .ToListAsync(ct);

                // Static groups only: a dynamic group's items are worked out when it is opened.
                var items = await db.Set<GroupItem>().AsNoTracking()
                    .Where(i => ids.Contains(i.GroupId) && i.Group!.Kind == GroupKind.Static)
                    .Where(i => i.Kind == GroupItemKind.Video || i.Kind == GroupItemKind.VideoRange)
                    .Select(i => new TimedItem(i.GroupId, i.Kind == GroupItemKind.VideoRange, i.StartSec, i.EndSec,
                        i.Video != null ? i.Video.MaxDuration : 0))
                    .ToListAsync(ct);
                var itemsByGroup = items.ToLookup(i => i.GroupId);

                var groups = rows
                    .Select(r => new GroupCase(r.Id, r.Back, GroupCases.Duration(r.Duration, itemsByGroup[r.Id])))
                    .ToList();
                return Results.Json(new { groups }, Json);
            })
            .RequireCovePermission(Permissions.GroupsRead)
            .WithName("DvdShelfGroups");
    }
}
