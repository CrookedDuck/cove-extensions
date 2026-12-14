using System.Globalization;
using System.Numerics;

namespace ImageDuplicates;

/// <summary>One image file's perceptual hash, with what the keeper rules compare.</summary>
public sealed record HashedFile(int ImageId, int FileId, ulong Hash, int Width, int Height, long Size, string Format, string Path);

/// <summary>What the keeper rules weigh besides the file: how much is filled in on the image.</summary>
public sealed record ImageFacts(int Id, int Metadata, bool Organized);

/// <summary>A set of images whose hashes are within the chosen distance of each other, directly or through
/// another member. <see cref="Keeper"/> is the one the rules pick; <see cref="Distances"/> holds each member's
/// closest hash distance to the keeper.</summary>
public sealed record DuplicateGroup(IReadOnlyList<int> ImageIds, int Keeper, IReadOnlyDictionary<int, int> Distances, int MaxDistance);

public static class DuplicateFinder
{
    /// <summary>Above this a "duplicate" is mostly a different picture, and the search slows down a lot.</summary>
    public const int MaxDistance = 16;

    /// <summary>Cove stores phashes as lower-case hex without leading zeros, like Stash.</summary>
    public static bool TryParse(string? value, out ulong hash)
        => ulong.TryParse(value?.Trim(), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out hash);

    public static int Distance(ulong a, ulong b) => BitOperations.PopCount(a ^ b);

    /// <summary>
    /// Groups images whose hashes are at most <paramref name="distance"/> bits apart. Uses the pigeonhole
    /// principle: split the 64 bits into distance + 1 blocks, and two hashes that differ in at most
    /// <paramref name="distance"/> bits agree exactly on at least one block. Only hashes sharing a block value
    /// are compared, so a library of a few hundred thousand images takes seconds rather than hours.
    /// </summary>
    public static List<DuplicateGroup> Find(IReadOnlyList<HashedFile> files, int distance, IReadOnlyDictionary<int, ImageFacts>? facts = null,
        IEnumerable<IReadOnlyCollection<int>>? notDuplicates = null)
        => Group(files, Cluster(files, distance), facts, notDuplicates, distance);

    /// <summary>The sets of two or more images whose hashes are linked by steps of at most <paramref name="distance"/> bits.</summary>
    public static List<int[]> Cluster(IReadOnlyList<HashedFile> files, int distance)
    {
        distance = Math.Clamp(distance, 0, MaxDistance);
        // Compare each distinct hash once; images sharing a hash join through it.
        var hashes = files.Select(f => f.Hash).Distinct().ToArray();
        var parent = new int[hashes.Length];
        for (var i = 0; i < parent.Length; i++)
            parent[i] = i;

        int Root(int x)
        {
            while (parent[x] != x)
                x = parent[x] = parent[parent[x]];
            return x;
        }

        void Union(int a, int b)
        {
            var (ra, rb) = (Root(a), Root(b));
            if (ra != rb)
                parent[Math.Max(ra, rb)] = Math.Min(ra, rb);
        }

        if (distance > 0)
        {
            var order = new int[hashes.Length];
            var keys = new ulong[hashes.Length];
            foreach (var (shift, width) in Blocks(distance))
            {
                // Sort by the block's value so each bucket is a run; then compare within the run.
                var mask = width == 64 ? ulong.MaxValue : (1UL << width) - 1;
                for (var i = 0; i < hashes.Length; i++)
                {
                    order[i] = i;
                    keys[i] = (hashes[i] >> shift) & mask;
                }
                var sortedKeys = (ulong[])keys.Clone();
                Array.Sort(sortedKeys, order);
                var sorted = new ulong[hashes.Length];
                for (var i = 0; i < order.Length; i++)
                    sorted[i] = hashes[order[i]];
                for (var start = 0; start < order.Length;)
                {
                    var end = start + 1;
                    while (end < order.Length && sortedKeys[end] == sortedKeys[start])
                        end++;
                    for (var a = start; a < end; a++)
                    {
                        var ha = sorted[a];
                        for (var b = a + 1; b < end; b++)
                            if (BitOperations.PopCount(ha ^ sorted[b]) <= distance)
                                Union(order[a], order[b]);
                    }
                    start = end;
                }
            }
        }

        var indexOf = new Dictionary<ulong, int>(hashes.Length);
        for (var i = 0; i < hashes.Length; i++)
            indexOf[hashes[i]] = i;
        // Files of the same image always belong together.
        foreach (var image in files.GroupBy(f => f.ImageId))
        {
            var first = indexOf[image.First().Hash];
            foreach (var f in image.Skip(1))
                Union(first, indexOf[f.Hash]);
        }
        return files.GroupBy(f => Root(indexOf[f.Hash]))
            .Select(g => g.Select(f => f.ImageId).Distinct().ToArray())
            .Where(ids => ids.Length > 1)
            .ToList();
    }

    /// <summary>
    /// Turns clusters into groups. A cluster can chain: A is close to B and B to C, while A and C differ. So each
    /// group starts from the best remaining image (the keeper) and takes only images whose hash is within
    /// <paramref name="distance"/> of it, that have the same shape, and that <paramref name="same"/> accepts (the
    /// pixel check). What is left starts the next group. Groups marked as not duplicates are dropped.
    /// </summary>
    public static List<DuplicateGroup> Group(IReadOnlyList<HashedFile> files, IEnumerable<int[]> clusters, IReadOnlyDictionary<int, ImageFacts>? facts = null,
        IEnumerable<IReadOnlyCollection<int>>? notDuplicates = null, int distance = MaxDistance, Func<int, int, bool>? same = null)
    {
        var byImage = files.GroupBy(f => f.ImageId).ToDictionary(g => g.Key, g => g.ToList());
        var ignored = (notDuplicates ?? []).Select(set => set.ToHashSet()).ToList();
        var groups = new List<DuplicateGroup>();
        int Apart(int a, int b) => byImage[a].Min(fa => byImage[b].Min(fb => Distance(fa.Hash, fb.Hash)));
        foreach (var cluster in clusters)
        {
            var remaining = Ranked(cluster.SelectMany(id => byImage[id]).ToList(), facts);
            while (remaining.Count > 1)
            {
                var keeper = remaining[0];
                var members = remaining.Where(id => id == keeper
                    || (Apart(keeper, id) <= distance && SameShape(Best(byImage[keeper]), Best(byImage[id])) && (same?.Invoke(keeper, id) ?? true))).ToList();
                remaining = remaining.Except(members).ToList();
                if (members.Count < 2)
                    continue;
                // A group the person said holds no duplicates stays hidden until a new image joins it.
                if (ignored.Any(set => members.All(set.Contains)))
                    continue;
                var distances = members.ToDictionary(id => id, id => Apart(keeper, id));
                groups.Add(new DuplicateGroup(members, keeper, distances, distances.Values.Max()));
            }
        }
        // Most space to free first, then the closest matches.
        var bytes = BytesByImage(files);
        return groups
            .OrderByDescending(g => FreedBytes(g, bytes))
            .ThenBy(g => g.MaxDistance)
            .ThenBy(g => g.Keeper)
            .ToList();
    }

    /// <summary>An image's largest file, which the keeper rules and the pixel check use.</summary>
    public static HashedFile Best(IEnumerable<HashedFile> files)
        => files.OrderByDescending(f => (long)f.Width * f.Height).ThenByDescending(f => f.Size).First();

    /// <summary>Copies keep their shape: a resized copy has the same aspect ratio, a slightly cropped one nearly so.
    /// Unknown sizes pass.</summary>
    public static bool SameShape(HashedFile a, HashedFile b)
    {
        if (a.Width <= 0 || a.Height <= 0 || b.Width <= 0 || b.Height <= 0)
            return true;
        var ra = (double)a.Width / a.Height;
        var rb = (double)b.Width / b.Height;
        return Math.Abs(ra - rb) / Math.Max(ra, rb) <= 0.05;
    }

    /// <summary>The bit ranges of distance + 1 blocks covering all 64 bits, as evenly as possible.</summary>
    public static List<(int Shift, int Width)> Blocks(int distance)
    {
        var count = Math.Clamp(distance + 1, 1, 64);
        var result = new List<(int, int)>();
        var shift = 0;
        for (var i = 0; i < count; i++)
        {
            var width = 64 / count + (i < 64 % count ? 1 : 0);
            result.Add((shift, width));
            shift += width;
        }
        return result;
    }

    /// <summary>The keeper rules, best first: most pixels, then the larger file (less compressed), then a lossless
    /// format, then the image with more filled in, then organized, then the oldest.</summary>
    public static int PickKeeper(IReadOnlyList<HashedFile> files, IReadOnlyDictionary<int, ImageFacts>? facts)
        => Ranked(files, facts).First();

    private static List<int> Ranked(IReadOnlyList<HashedFile> files, IReadOnlyDictionary<int, ImageFacts>? facts)
        => files.GroupBy(f => f.ImageId)
            .Select(g => (Id: g.Key, Best: Best(g)))
            .OrderByDescending(x => (long)x.Best.Width * x.Best.Height)
            .ThenByDescending(x => x.Best.Size)
            .ThenByDescending(x => Lossless(x.Best.Format))
            .ThenByDescending(x => facts?.GetValueOrDefault(x.Id)?.Metadata ?? 0)
            .ThenByDescending(x => facts?.GetValueOrDefault(x.Id)?.Organized ?? false)
            .ThenBy(x => x.Id)
            .Select(x => x.Id)
            .ToList();

    public static bool Lossless(string? format)
        => (format ?? "").Trim('.').ToLowerInvariant() is "png" or "bmp" or "tif" or "tiff";

    /// <summary>The bytes removing every image but the keeper would free.</summary>
    public static long FreedBytes(DuplicateGroup group, IReadOnlyDictionary<int, long> bytesByImage)
        => group.ImageIds.Where(id => id != group.Keeper).Sum(id => bytesByImage.GetValueOrDefault(id));

    /// <summary>Each image's files' total size, counting a file once even when it has several hashes.</summary>
    public static Dictionary<int, long> BytesByImage(IEnumerable<HashedFile> files)
        => files.GroupBy(f => f.FileId).Select(g => g.First())
            .GroupBy(f => f.ImageId).ToDictionary(g => g.Key, g => g.Sum(f => f.Size));
}
