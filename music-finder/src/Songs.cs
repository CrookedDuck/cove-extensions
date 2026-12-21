using System.Text.Json;

namespace MusicFinder;

public sealed record Song(string Artist, string Title, string? Genre = null, string? Album = null, string? Url = null)
{
    public string TrackId => Artist.Length > 0 ? $"{Artist} - {Title}" : Title;
    public bool Same(Song other) => string.Equals(TrackId, other.TrackId, StringComparison.OrdinalIgnoreCase);
}

/// <summary>What Shazam heard at one position. <see cref="Exact"/>: the sound lines up with the song at its own speed and pitch.</summary>
public sealed record Heard(double At, Song? Song, bool Exact = false);

/// <summary>A stretch of the video with one song.</summary>
public sealed record SongSpan(Song Song, double Start, double End, int Clips);

/// <param name="Best">The song heard at most positions; the earlier one on a tie.</param>
/// <param name="Sure">Heard more than once, or a match that lines up exactly.</param>
public sealed record Findings(Song? Best, int BestClips, bool Sure, int Clips, IReadOnlyList<SongSpan> Spans);

public static class Listening
{
    public const double ClipSeconds = 12;
    public const int MaxClips = 80;
    // Right answers rarely differ from the song by more than this fraction in speed or pitch; wrong ones usually do.
    private const double MaxSkew = 1e-3;

    /// <summary>A few positions spread over the video, away from its intro and end.</summary>
    public static IReadOnlyList<double> Spots(double duration, int count)
        => Spread(duration, Math.Clamp(count, 1, MaxClips), (i, n) => (i + 1d) / (n + 1));

    /// <summary>A position every <paramref name="interval"/> seconds, further apart when that would take too many.</summary>
    public static IReadOnlyList<double> Whole(double duration, double interval)
    {
        var count = (int)Math.Clamp(Math.Ceiling(duration / Math.Max(interval, ClipSeconds)), 1, MaxClips);
        return Spread(duration, count, (i, n) => (i + 0.5) / n);
    }

    private static List<double> Spread(double duration, int count, Func<int, int, double> middle)
    {
        var last = Math.Max(0, duration - ClipSeconds);
        var positions = new List<double>();
        for (var i = 0; i < count; i++)
        {
            var at = Math.Round(Math.Clamp(duration * middle(i, count) - ClipSeconds / 2, 0, last), 1);
            if (positions.Count == 0 || at - positions[^1] >= ClipSeconds)
                positions.Add(at);
        }
        return positions;
    }

    public static Findings Summarize(IEnumerable<Heard> clips)
    {
        var heard = clips.OrderBy(clip => clip.At).ToList();
        var spans = new List<SongSpan>();
        // A position without a match (speech, a quiet part) doesn't end a song; another song does.
        foreach (var clip in heard)
        {
            if (clip.Song is null)
                continue;
            if (spans.Count > 0 && spans[^1].Song.Same(clip.Song))
                spans[^1] = spans[^1] with { End = clip.At + ClipSeconds, Clips = spans[^1].Clips + 1 };
            else
                spans.Add(new SongSpan(clip.Song, clip.At, clip.At + ClipSeconds, 1));
        }
        var best = heard.Where(clip => clip.Song is not null).GroupBy(clip => clip.Song!.TrackId, StringComparer.OrdinalIgnoreCase)
            .OrderByDescending(group => group.Count()).FirstOrDefault()?.ToList();
        return best is null
            ? new Findings(null, 0, false, heard.Count, [])
            : new Findings(best[0].Song, best.Count, best.Count > 1 || best[0].Exact, heard.Count, spans);
    }

    /// <summary>Reads Shazam's answer; no song when it didn't recognise the sound.</summary>
    public static Heard Read(JsonElement answer, double at)
    {
        if (answer.ValueKind != JsonValueKind.Object || !answer.TryGetProperty("track", out var track) || Text(track, "title") is not { } title)
            return new Heard(at, null);
        string? genre = null, album = null;
        if (track.TryGetProperty("genres", out var genres))
            genre = Text(genres, "primary");
        foreach (var section in Items(track, "sections"))
            foreach (var item in Items(section, "metadata"))
                if (string.Equals(Text(item, "title"), "album", StringComparison.OrdinalIgnoreCase))
                    album ??= Text(item, "text");
        var url = Text(track, "url");
        if (url?.StartsWith("https://", StringComparison.OrdinalIgnoreCase) != true)
            url = null;
        var match = Items(answer, "matches").FirstOrDefault();
        var exact = Skew(match, "timeskew") <= MaxSkew && Skew(match, "frequencyskew") <= MaxSkew;
        return new Heard(at, new Song(Text(track, "subtitle") ?? "", title, genre, album, url), exact);
    }

    private static double Skew(JsonElement match, string name)
        => match.ValueKind == JsonValueKind.Object && match.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number
            ? Math.Abs(value.GetDouble()) : double.PositiveInfinity;

    private static IEnumerable<JsonElement> Items(JsonElement parent, string name)
        => parent.ValueKind == JsonValueKind.Object && parent.TryGetProperty(name, out var list) && list.ValueKind == JsonValueKind.Array
            ? list.EnumerateArray() : [];

    private static string? Text(JsonElement parent, string name)
        => parent.ValueKind == JsonValueKind.Object && parent.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            && value.GetString()!.Trim() is { Length: > 0 } text ? text : null;
}
