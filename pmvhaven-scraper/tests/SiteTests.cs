using System.Net;
using System.Text.Json.Nodes;
using PmvHavenScraper;
using Xunit;

public class SiteTests
{
    private const string Id = "68a3dbd0f0a1b2c3d4e5f601";

    private sealed class Answers(params (HttpStatusCode Status, string Body)[] answers) : HttpMessageHandler
    {
        public List<string> Asked { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var (status, body) = answers[Math.Min(Asked.Count, answers.Length - 1)];
            Asked.Add(request.RequestUri!.PathAndQuery);
            return Task.FromResult(new HttpResponseMessage(status) { Content = new StringContent(body) });
        }
    }

    private static Site With(Answers answers) => new(answers, TimeSpan.Zero, TimeSpan.Zero);

    [Theory]
    [InlineData("https://pmvhaven.com/video/" + Id, Id)]
    [InlineData("https://www.pmvhaven.com/video/some-title_" + Id + "?t=3#top", Id)]
    [InlineData(" http://pmvhaven.com/video/Some-Title_68A3DBD0F0A1B2C3D4E5F601 ", Id)]
    [InlineData("https://pmvhaven.com/video/aaaaaaaaaaaaaaaaaaaaaaaa_" + Id, Id)]
    [InlineData("https://pmvhaven.com/video/some-title", null)]
    [InlineData("https://pmvhaven.com/users/" + Id, null)]
    [InlineData("https://example.com/video/" + Id, null)]
    [InlineData("https://example.com/?u=https://pmvhaven.com/video/" + Id, null)]
    [InlineData("", null)]
    [InlineData(null, null)]
    public void Finds_the_id_in_an_address(string? url, string? id) => Assert.Equal(id, Site.VideoId(url));

    [Fact]
    public async Task Reads_a_video()
    {
        var answers = new Answers((HttpStatusCode.OK, $$"""
            {"success":true,"data":{"_id":"{{Id}}","title":" Red Dress ","uploadDate":"2026-08-19T02:01:04.442Z","description":"Line 1\nLine 2",
             "tags":["Dance","dance","Glitch",""],"starsTags":["Anna Maria",{"name":"Susan Rose"}],"thumbnailUrl":"/thumbs/a b.webp","uploaderUsername":"Editor"} }
            """));
        var video = await With(answers).VideoAsync(Id, default);
        Assert.Equal(["/api/videos/" + Id], answers.Asked);
        Assert.NotNull(video);
        Assert.Equal("Red Dress", video.Title);
        Assert.Equal("2026-08-19", video.Date);
        Assert.Equal("Line 1\nLine 2", video.Details);
        Assert.Equal(["Dance", "Glitch"], video.Tags);
        Assert.Equal(["Anna Maria", "Susan Rose"], video.Performers);
        Assert.Equal("https://pmvhaven.com/thumbs/a%20b.webp", video.Image);
        Assert.Equal("Editor", video.Uploader);
        Assert.Equal("https://pmvhaven.com/video/" + Id, video.Url);
    }

    [Fact]
    public void Odd_or_missing_fields_are_skipped()
    {
        var video = SiteJson.Video(JsonNode.Parse($$"""{"data":{"_id":"{{Id}}","title":5,"uploadDate":"soon","tags":"x","starsTags":null,"thumbnailUrl":"javascript:1"} }"""));
        Assert.Equal(new SiteVideo(Id, null, null, null, null, null, [], [], null), video! with { Performers = [], Tags = [] });
        Assert.Empty(video.Tags);
        Assert.Null(SiteJson.Video(JsonNode.Parse("""{"success":false}""")));
        Assert.Null(SiteJson.Video(JsonNode.Parse("""{"data":{"_id":"../x"}}""")));
        Assert.Empty(SiteJson.Videos(JsonNode.Parse("[]")));
    }

    [Fact]
    public async Task Searches_by_title()
    {
        var answers = new Answers((HttpStatusCode.OK, $$"""{"videos":[{"_id":"{{Id}}","title":"One"},{"title":"No id"},null]}"""));
        Assert.Equal("One", Assert.Single(await With(answers).SearchAsync("red & blue", default)).Title);
        Assert.Equal(["/api/videos/search?q=red%20%26%20blue&limit=20&page=1"], answers.Asked);
    }

    [Fact]
    public async Task Takes_the_closest_hash()
    {
        var answers = new Answers((HttpStatusCode.OK, """
            {"videos":[{"_id":"aaaaaaaaaaaaaaaaaaaaaaaa","phash":"00000000000000ff"},{"_id":"bbbbbbbbbbbbbbbbbbbbbbbb","phash":"000000000000000e"}]}
            """));
        Assert.Equal("bbbbbbbbbbbbbbbbbbbbbbbb", (await With(answers).FindByHashAsync("f", default))?.Id);
        Assert.Equal(["/api/videos/phash?hash=000000000000000f&distance=8"], answers.Asked);
        Assert.Null(await With(answers).FindByHashAsync("not a hash", default));
        Assert.Single(answers.Asked);
        Assert.Null(await With(new Answers((HttpStatusCode.OK, """{"videos":[]}"""))).FindByHashAsync("f", default));
    }

    [Fact]
    public async Task A_missing_video_is_no_error_but_a_refusal_is()
    {
        Assert.Null(await With(new Answers((HttpStatusCode.NotFound, "{}"))).VideoAsync(Id, default));
        await Assert.ThrowsAsync<SiteUnavailableException>(() => With(new Answers((HttpStatusCode.Forbidden, "<html>"))).VideoAsync(Id, default));
        await Assert.ThrowsAsync<SiteUnavailableException>(() => With(new Answers((HttpStatusCode.OK, "<html>"))).VideoAsync(Id, default));
    }

    [Fact]
    public async Task Waits_and_asks_again_when_there_were_too_many_requests()
    {
        var answers = new Answers((HttpStatusCode.TooManyRequests, ""), (HttpStatusCode.OK, $$"""{"data":{"_id":"{{Id}}"} }"""));
        Assert.Equal(Id, (await With(answers).VideoAsync(Id, default))?.Id);
        var refused = new Answers((HttpStatusCode.TooManyRequests, ""));
        await Assert.ThrowsAsync<SiteUnavailableException>(() => With(refused).VideoAsync(Id, default));
        Assert.Equal(3, refused.Asked.Count);
    }
}
