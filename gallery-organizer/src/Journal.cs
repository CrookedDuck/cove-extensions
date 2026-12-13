using System.Text.Json;

namespace GalleryOrganizer;

/// <summary>One file that a run moved, so Undo can move it back.</summary>
public sealed record JournalMove(int FileId, bool IsZip, string FromFolder, string ToFolder, string Basename);

/// <summary>A gallery whose folder a run changed.</summary>
public sealed record JournalLink(int GalleryId, int? OldFolderId, int NewFolderId);

/// <summary>What one run moved.</summary>
public sealed class RunJournal
{
    /// <summary>Lets the settings page add later batches of one Move to the same run, so one Undo takes them all back.</summary>
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public DateTime At { get; set; } = DateTime.UtcNow;
    public int Galleries { get; set; }
    public List<JournalMove> Moves { get; set; } = [];
    public List<JournalLink> Links { get; set; } = [];
    /// <summary>Folders the run deleted because the move left them empty, deepest first.</summary>
    public List<string> RemovedFolders { get; set; } = [];
}

/// <summary>The last runs, newest last. Undo takes back the newest one.</summary>
public static class JournalStore
{
    internal const string StoreKey = "runs";
    public const int Keep = 20;

    public static List<RunJournal> Parse(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
            return [];
        try
        {
            return JsonSerializer.Deserialize<List<RunJournal>>(json, GalleryOptions.Json) ?? [];
        }
        catch (JsonException)
        {
            return [];
        }
    }

    /// <summary>Adds a run, or merges it into the newest run when that one has <paramref name="continueId"/>.</summary>
    public static void Add(List<RunJournal> runs, RunJournal run, string? continueId)
    {
        if (continueId is not null && runs.Count > 0 && runs[^1].Id == continueId)
        {
            var last = runs[^1];
            last.Galleries += run.Galleries;
            last.Moves.AddRange(run.Moves);
            last.Links.AddRange(run.Links);
            last.RemovedFolders.AddRange(run.RemovedFolders);
            return;
        }
        runs.Add(run);
    }

    public static string Serialize(List<RunJournal> runs)
        => JsonSerializer.Serialize(runs.Skip(Math.Max(0, runs.Count - Keep)).ToList(), GalleryOptions.Json);
}
