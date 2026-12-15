using AiServerSetup;
using Xunit;

public class MediaPathsTests
{
    [Theory]
    [InlineData(@"D:\Videos\", "D:/Videos")]
    [InlineData("D:", "D:/")]
    [InlineData("D:/", "D:/")]
    [InlineData("/mnt/media/", "/mnt/media")]
    [InlineData("/", "/")]
    [InlineData(@"\\nas\share\porn", "//nas/share/porn")]
    public void NormalizesRoots(string input, string expected)
        => Assert.Equal(expected, MediaPaths.NormalizeRoot(input));

    [Fact]
    public void DropsDuplicateRoots()
        => Assert.Equal(["D:/Videos", "/mnt/x"], MediaPaths.DistinctRoots([@"D:\Videos", "d:/videos/", "/mnt/x", " "]));

    [Fact]
    public void NumbersEachRootInTheMappings()
    {
        var mappings = MediaPaths.BuildMappings(["D:/Videos", "/mnt/x"], "http://127.0.0.1:4000/api/extensions/x/media/tok/");
        Assert.Equal(new PathMapping("D:/Videos", "http://127.0.0.1:4000/api/extensions/x/media/tok/0"), mappings[0]);
        Assert.Equal(new PathMapping("/mnt/x", "http://127.0.0.1:4000/api/extensions/x/media/tok/1"), mappings[1]);
    }

    [Theory]
    [InlineData(0, "sub/a b.mp4", null, "D:/Videos/sub/a b.mp4")]
    [InlineData(1, "clip.mp4", null, "/mnt/x/clip.mp4")]
    [InlineData(2, "c.jpg", null, "C:/c.jpg")]
    // ffmpeg leaves a '?' in a file name unencoded, so the rest of the name arrives as the query string.
    [InlineData(0, "why", "?not%20now.mp4", "D:/Videos/why?not now.mp4")]
    public void ResolvesRequestsToCovePaths(int index, string rest, string? query, string expected)
        => Assert.Equal(expected, MediaPaths.Resolve(["D:/Videos", "/mnt/x", "C:/"], index, rest, query));

    [Theory]
    [InlineData(3, "a.mp4")]
    [InlineData(-1, "a.mp4")]
    [InlineData(0, "")]
    [InlineData(0, "../secret.txt")]
    [InlineData(0, "sub/../../secret.txt")]
    [InlineData(0, "./a.mp4")]
    public void RefusesRequestsOutsideTheFolders(int index, string rest)
        => Assert.Null(MediaPaths.Resolve(["D:/Videos", "/mnt/x", "C:/"], index, rest, null));

    [Fact]
    public void MappedPathMatchesWhatAiCoreBuilds()
    {
        // AI Core replaces the prefix and joins the rest with '/', as in AiPathMapper.MapPath.
        var mapping = MediaPaths.BuildMappings(["D:/Videos"], "http://h/m/t")[0];
        var coveFile = "D:/Videos/2024/clip one.mp4";
        var sent = mapping.ToPrefix + "/" + coveFile[(mapping.FromPrefix.Length + 1)..];
        var rest = new Uri(sent).AbsolutePath["/m/t/0/".Length..];
        Assert.Equal(coveFile, MediaPaths.Resolve(["D:/Videos"], 0, Uri.UnescapeDataString(rest), null));
    }
}
