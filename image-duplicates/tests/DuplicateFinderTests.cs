using ImageDuplicates;
using Xunit;

public class DuplicateFinderTests
{
    private static HashedFile File(int image, ulong hash, int width = 100, int height = 100, long size = 1000, string format = "jpg", int? file = null)
        => new(image, file ?? image * 10, hash, width, height, size, format, $"/pics/{image}.{format}");

    [Fact]
    public void ParsesCoveHashesWithoutLeadingZeros()
    {
        Assert.True(DuplicateFinder.TryParse("ff", out var hash));
        Assert.Equal(0xffUL, hash);
        Assert.True(DuplicateFinder.TryParse("c3a5f00f0f0f0f0f", out hash));
        Assert.Equal(0xc3a5f00f0f0f0f0fUL, hash);
        Assert.False(DuplicateFinder.TryParse("not a hash", out _));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(4)]
    [InlineData(10)]
    [InlineData(16)]
    public void BlocksCoverEveryBitOnce(int distance)
    {
        var blocks = DuplicateFinder.Blocks(distance);
        Assert.Equal(distance + 1, blocks.Count);
        Assert.Equal(64, blocks.Sum(b => b.Width));
        Assert.Equal(0, blocks[0].Shift);
        for (var i = 1; i < blocks.Count; i++)
            Assert.Equal(blocks[i - 1].Shift + blocks[i - 1].Width, blocks[i].Shift);
    }

    [Fact]
    public void GroupsHashesWithinTheDistance()
    {
        var files = new[]
        {
            File(1, 0xF0F0F0F0F0F0F0F0),
            File(2, 0xF0F0F0F0F0F0F0F3), // 2 bits from 1
            File(3, 0x0F0F0F0F0F0F0F0F), // far from both
            File(4, 0x0F0F0F0F0F0F0F0F), // identical to 3
        };
        var groups = DuplicateFinder.Find(files, 2);
        Assert.Equal(2, groups.Count);
        Assert.Contains(groups, g => g.ImageIds.Order().SequenceEqual([1, 2]));
        Assert.Contains(groups, g => g.ImageIds.Order().SequenceEqual([3, 4]));
        Assert.Single(DuplicateFinder.Find(files, 1));
    }

    [Fact]
    public void FindsEveryPairABruteForceSearchFinds()
    {
        var random = new Random(7);
        var files = new List<HashedFile>();
        for (var i = 1; i <= 400; i++)
        {
            ulong hash;
            if (i > 1 && random.Next(3) == 0)
            {
                hash = files[random.Next(files.Count)].Hash;
                for (var flips = random.Next(0, 9); flips > 0; flips--)
                    hash ^= 1UL << random.Next(64);
            }
            else
                hash = (ulong)random.NextInt64() ^ ((ulong)random.Next() << 33);
            files.Add(File(i, hash));
        }
        foreach (var distance in new[] { 0, 3, 6, 10 })
        {
            var clusters = DuplicateFinder.Cluster(files, distance);
            var groupOf = clusters.SelectMany((ids, n) => ids.Select(id => (id, n))).ToDictionary(x => x.id, x => x.n);
            for (var a = 0; a < files.Count; a++)
                for (var b = a + 1; b < files.Count; b++)
                    if (DuplicateFinder.Distance(files[a].Hash, files[b].Hash) <= distance)
                    {
                        Assert.True(groupOf.ContainsKey(files[a].ImageId) && groupOf.ContainsKey(files[b].ImageId));
                        Assert.Equal(groupOf[files[a].ImageId], groupOf[files[b].ImageId]);
                    }
        }
    }

    [Fact]
    public void KeepsTheMostPixelsThenTheLargerFile()
    {
        var files = new[]
        {
            File(1, 5, 800, 600, 90_000),
            File(2, 5, 1600, 1200, 200_000),
            File(3, 5, 1600, 1200, 300_000),
        };
        var group = Assert.Single(DuplicateFinder.Find(files, 0));
        Assert.Equal(3, group.Keeper);
        Assert.Equal([3, 2, 1], group.ImageIds);
        Assert.Equal(290_000, DuplicateFinder.FreedBytes(group, DuplicateFinder.BytesByImage(files)));
    }

    [Fact]
    public void BreaksTiesByLosslessFormatThenMetadata()
    {
        var files = new[] { File(1, 5, format: "jpg"), File(2, 5, format: "png") };
        Assert.Equal(2, Assert.Single(DuplicateFinder.Find(files, 0)).Keeper);

        var same = new[] { File(1, 5), File(2, 5) };
        var facts = new Dictionary<int, ImageFacts> { [1] = new(1, 0, false), [2] = new(2, 3, false) };
        Assert.Equal(2, Assert.Single(DuplicateFinder.Find(same, 0, facts)).Keeper);
        Assert.Equal(1, Assert.Single(DuplicateFinder.Find(same, 0)).Keeper);
    }

    [Fact]
    public void EveryCopyIsCloseToTheKeeperNotJustToAnotherCopy()
    {
        // 3 is within 2 bits of 2 but 3 bits from the keeper, so it doesn't join through 2.
        var files = new[] { File(1, 0b0000, 200, 200), File(2, 0b0011), File(3, 0b0111) };
        var group = Assert.Single(DuplicateFinder.Find(files, 2));
        Assert.Equal(1, group.Keeper);
        Assert.Equal([1, 2], group.ImageIds);
        Assert.Equal(2, group.Distances[2]);
        Assert.Equal(2, group.MaxDistance);
    }

    [Fact]
    public void LeftoversFormTheirOwnGroup()
    {
        var files = new[] { File(1, 0b0000, 200, 200), File(2, 0b0001), File(3, 0b0111, 150, 150), File(4, 0b1111) };
        var groups = DuplicateFinder.Find(files, 1);
        Assert.Equal(2, groups.Count);
        Assert.Contains(groups, g => g.ImageIds.SequenceEqual([1, 2]));
        Assert.Contains(groups, g => g.ImageIds.SequenceEqual([3, 4]));
    }

    [Fact]
    public void CopiesMustHaveTheSameShape()
    {
        var files = new[] { File(1, 5, 1600, 1200), File(2, 5, 800, 600), File(3, 5, 1200, 1600) };
        var group = Assert.Single(DuplicateFinder.Find(files, 0));
        Assert.Equal([1, 2], group.ImageIds);
    }

    [Fact]
    public void ThePixelCheckCanTurnAMatchDown()
    {
        var files = new[] { File(1, 5, 200, 200), File(2, 5), File(3, 5) };
        var group = Assert.Single(DuplicateFinder.Group(files, DuplicateFinder.Cluster(files, 0), distance: 0, same: (keeper, other) => other != 3));
        Assert.Equal([1, 2], group.ImageIds);
    }

    [Fact]
    public void AnImageWithTwoFilesIsOneMember()
    {
        var files = new[] { File(1, 5, file: 10), File(1, 5, file: 11), File(2, 5) };
        var group = Assert.Single(DuplicateFinder.Find(files, 0));
        Assert.Equal(2, group.ImageIds.Count);
        Assert.Empty(DuplicateFinder.Find([File(1, 5, file: 10), File(1, 5, file: 11)], 0));
    }

    [Fact]
    public void HidesGroupsMarkedNotDuplicatesUntilANewImageJoins()
    {
        var files = new List<HashedFile> { File(1, 5), File(2, 5) };
        IReadOnlyCollection<int>[] ignored = [new[] { 1, 2 }];
        Assert.Empty(DuplicateFinder.Find(files, 0, notDuplicates: ignored));
        files.Add(File(3, 5));
        Assert.Single(DuplicateFinder.Find(files, 0, notDuplicates: ignored));
    }
}
