namespace TagThumbnails;

/// <summary>How the videos and images of a tag are ordered, best first.</summary>
public static class Ranks
{
    public const string Best = "best";
    public const string Rating = "rating";
    public const string Plays = "plays";
    public const string Likes = "likes";
    public const string Watched = "watched";
    public const string Recent = "recent";
    public const string Newest = "newest";
    public const string Random = "random";

    public static readonly string[] All = [Best, Rating, Plays, Likes, Watched, Recent, Newest, Random];

    public static string Normalize(string? rank) => All.Contains(rank) ? rank! : Best;
}

/// <summary>One video or image a tag's picture can come from, with what the ranking reads. Rating is Cove's 0–100
/// (null when unrated); Plays, Likes and Watched (seconds) are the signed-in user's.</summary>
public sealed record Source(
    string Kind, int Id, int? Rating, int Plays, int Likes, double Watched, DateTime? LastPlayed, DateTime Added);

public static class Ranking
{
    /// <summary>Sorts best first. Ties fall back to the other signals and then to the newest, so the order is
    /// stable from one preview to the next. Random is shuffled by the seed, so the same seed gives the same order.</summary>
    public static List<Source> Order(IEnumerable<Source> sources, string rank, int seed = 0)
    {
        var list = sources.ToList();
        if (rank == Ranks.Random)
        {
            var random = new Random(seed);
            return list.OrderBy(s => s.Kind).ThenBy(s => s.Id).Select(s => (s, k: random.Next())).OrderBy(x => x.k).Select(x => x.s).ToList();
        }

        IOrderedEnumerable<Source> ordered = rank switch
        {
            Ranks.Rating => list.OrderByDescending(s => s.Rating ?? -1).ThenByDescending(s => s.Likes).ThenByDescending(s => s.Plays),
            Ranks.Plays => list.OrderByDescending(s => s.Plays).ThenByDescending(s => s.Watched).ThenByDescending(s => s.Rating ?? -1),
            Ranks.Likes => list.OrderByDescending(s => s.Likes).ThenByDescending(s => s.Rating ?? -1).ThenByDescending(s => s.Plays),
            Ranks.Watched => list.OrderByDescending(s => s.Watched).ThenByDescending(s => s.Plays).ThenByDescending(s => s.Rating ?? -1),
            Ranks.Recent => list.OrderByDescending(s => s.LastPlayed ?? DateTime.MinValue).ThenByDescending(s => s.Plays),
            Ranks.Newest => list.OrderByDescending(s => s.Added),
            _ => list.OrderByDescending(Score),
        };
        return ordered.ThenByDescending(s => s.Added).ThenBy(s => s.Kind).ThenByDescending(s => s.Id).ToList();
    }

    /// <summary>"Best": the rating counts most, then likes and plays, so a 5-star video you watch often comes
    /// first, an unrated video you play often beats a 2-star one, and a video you rated low comes after unrated ones. Plays and likes
    /// count with diminishing returns, so 40 plays don't outweigh a rating on their own.</summary>
    public static double Score(Source s)
    {
        var rating = s.Rating is { } r ? r / 100.0 * 3 : 1.2; // unrated sits between 2 and 3 stars of 5
        var likes = Math.Log2(1 + s.Likes) * 0.6;
        var plays = Math.Log2(1 + s.Plays) * 0.4;
        var watched = Math.Log2(1 + s.Watched / 600) * 0.2; // per 10 minutes
        return rating + likes + plays + watched;
    }
}

/// <summary>A tagged segment of a video: where the tag happens, so its frame shows it.</summary>
public sealed record TaggedSegment(int Id, int VideoId, int TagId, double Start, double? End, string SourceKey, float? Confidence);

public static class Segments
{
    /// <summary>The segment whose frame shows the tag best: one you marked yourself before a detected one, then the most
    /// confident detection, then the longest, then the earliest.</summary>
    public static TaggedSegment? Pick(IEnumerable<TaggedSegment> segments) => segments
        .OrderByDescending(s => s.SourceKey == "user")
        .ThenByDescending(s => s.Confidence ?? 1f)
        .ThenByDescending(s => s.End is { } end ? end - s.Start : 0)
        .ThenBy(s => s.Start)
        .ThenBy(s => s.Id)
        .FirstOrDefault();
}

public static class Hierarchy
{
    /// <summary>Every tag below each tag (children, their children…), safe against loops.</summary>
    public static Dictionary<int, HashSet<int>> Descendants(IEnumerable<(int Parent, int Child)> links, IEnumerable<int> of)
    {
        var children = links.ToLookup(l => l.Parent, l => l.Child);
        var result = new Dictionary<int, HashSet<int>>();
        foreach (var id in of)
        {
            var seen = new HashSet<int>();
            var stack = new Stack<int>(children[id]);
            while (stack.Count > 0)
            {
                var next = stack.Pop();
                if (next == id || !seen.Add(next))
                    continue;
                foreach (var c in children[next])
                    stack.Push(c);
            }
            result[id] = seen;
        }
        return result;
    }
}
