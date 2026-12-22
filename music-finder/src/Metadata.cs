using System.Text.Json;
using Cove.Core.Entities;
using Cove.Core.Interfaces;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace MusicFinder;

/// <summary>What is saved on a video now.</summary>
public sealed record Saved(string? TrackId, string? Genre);

/// <summary>Reads and writes the TrackId and Genre custom fields and the song segments.</summary>
public static class Metadata
{
    public const string TrackId = "TrackId", Genre = "Genre";
    public const string SegmentSource = "music-finder", SegmentKind = "music";

    /// <summary>"TrackId", "track_id" and "Track ID" are the same field, however it came into Cove.</summary>
    private static string Plain(string name) => new([.. name.Where(char.IsLetterOrDigit).Select(char.ToLowerInvariant)]);

    private static async Task<CustomFieldDefinition?> FindAsync(DbContext db, string name, CancellationToken ct)
    {
        var plain = Plain(name);
        var fields = (await db.Set<CustomFieldDefinition>().AsNoTracking().ToListAsync(ct))
            .Where(field => field.EntityTypes.Contains(CustomFieldEntityTypes.Video)).OrderBy(field => field.Id).ToList();
        return fields.FirstOrDefault(field => Plain(field.Key) == plain) ?? fields.FirstOrDefault(field => Plain(field.Label) == plain);
    }

    private static IQueryable<CustomFieldValue> Filled(DbContext db, int definitionId)
        => db.Set<CustomFieldValue>().AsNoTracking().Where(value => value.EntityType == CustomFieldEntityTypes.Video && value.DefinitionId == definitionId
            && ((value.TextValue != null && value.TextValue != "") || (value.LongTextValue != null && value.LongTextValue != "")));

    public static async Task<Saved> ReadAsync(DbContext db, int videoId, CancellationToken ct)
    {
        async Task<string?> ValueAsync(string name) => await FindAsync(db, name, ct) is { } field
            ? await Filled(db, field.Id).Where(value => value.EntityId == videoId).OrderBy(value => value.Position)
                .Select(value => value.TextValue ?? value.LongTextValue).FirstOrDefaultAsync(ct)
            : null;
        return new Saved(await ValueAsync(TrackId), await ValueAsync(Genre));
    }

    /// <summary>The videos that already have a TrackId.</summary>
    public static async Task<HashSet<int>> WithTrackAsync(DbContext db, CancellationToken ct)
        => await FindAsync(db, TrackId, ct) is { } field
            ? [.. await Filled(db, field.Id).Select(value => value.EntityId).ToListAsync(ct)] : [];

    /// <summary>Saves the song. Returns what could not be saved, or null.</summary>
    public static async Task<string?> SaveAsync(IServiceProvider services, int videoId, Song song, IReadOnlyList<SongSpan>? spans,
        bool replaceGenre, CancellationToken ct)
    {
        var db = services.GetRequiredService<DbContext>();
        var fields = services.GetRequiredService<ICustomFieldRepository>();
        string? note = null;
        // Cove's connection retries by itself, so the whole save has to be one piece it can run again.
        await db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            db.ChangeTracker.Clear();
            await using var transaction = await db.Database.BeginTransactionAsync(ct);

            if (await WriteAsync(TrackId, song.TrackId) is { } problem)
                throw new InvalidOperationException(problem);
            note = null;
            if (song.Genre is { Length: > 0 } genre && (replaceGenre || (await ReadAsync(db, videoId, ct)).Genre is null))
                note = await WriteAsync(Genre, genre);

            if (spans is not null)
            {
                db.Set<Segment>().RemoveRange(await db.Set<Segment>()
                    .Where(s => s.HostType == SegmentHostType.Video && s.HostId == videoId && s.SourceKey == SegmentSource).ToListAsync(ct));
                // One song from start to end says nothing the custom field doesn't.
                if (spans.Count > 1)
                    foreach (var span in spans)
                        db.Set<Segment>().Add(new Segment
                        {
                            HostType = SegmentHostType.Video,
                            HostId = videoId,
                            StartSec = span.Start,
                            EndSec = span.End,
                            Kind = SegmentKind,
                            SourceKey = SegmentSource,
                            Title = span.Song.TrackId,
                            Payload = JsonSerializer.SerializeToDocument(new { genre = span.Song.Genre, album = span.Song.Album, url = span.Song.Url }),
                        });
                await db.SaveChangesAsync(ct);
            }
            await transaction.CommitAsync(ct);
        });
        if (spans is not null)
            services.GetService<ISegmentSpanCacheInvalidator>()?.InvalidateVideo(videoId);
        return note;

        async Task<string?> WriteAsync(string name, string value)
        {
            var field = await FindAsync(db, name, ct) ?? await fields.FindOrCreateDefinitionAsync(new CustomFieldDefinition
            {
                Key = Plain(name),
                Label = name,
                Type = CustomFieldTypes.Text,
                EntityTypes = [CustomFieldEntityTypes.Video],
                Filterable = true,
                Sortable = true,
            }, ct);
            var type = CustomFieldTypes.Normalize(field.Type);
            if (type == CustomFieldTypes.Enum)
            {
                if (field.Options.FirstOrDefault(option => string.Equals(option, value, StringComparison.OrdinalIgnoreCase)) is not { } option)
                    return $"{name} was not saved: \"{value}\" is not one of the options of your {field.Label} field.";
                value = option;
            }
            else if (type != CustomFieldTypes.Text && type != CustomFieldTypes.LongText)
                return $"{name} was not saved: your {field.Label} custom field is not a text field.";
            await fields.UpsertValueAsync(CustomFieldEntityTypes.Video, videoId, field.Id, value, ct);
            return null;
        }
    }
}
