using TimestampTrade;
using Xunit;

public class OptionsTests
{
    [Theory]
    [InlineData("", "https://example.com/1", true)]
    [InlineData("example.com", "https://www.example.com/1", true)]
    [InlineData("other.org, https://www.example.com/", "https://shop.example.com/1", true)]
    [InlineData("example.com", "https://notexample.com/1", false)]
    [InlineData("example.com", "https://other.org/?u=example.com", false)]
    public void Only_urls_of_the_picked_sites_are_wanted(string sites, string url, bool wanted)
        => Assert.Equal(wanted, new Options { UrlSites = sites }.WantsUrl(url));

    [Fact]
    public void Sharing_groups_or_galleries_always_sends_what_that_needs()
    {
        var none = new Options { ShareGroups = false, ShareFiles = false };
        Assert.True(none.For("groups") is { ShareGroups: true, ShareFiles: false });
        Assert.True(none.For("galleries") is { ShareGroups: false, ShareFiles: true });
        Assert.True(none.For("markers") is { ShareGroups: false, ShareFiles: false });
    }
}
