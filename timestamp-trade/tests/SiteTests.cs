using System.Net;
using System.Text.Json.Nodes;
using TimestampTrade;
using Xunit;

public class SiteTests
{
    private sealed class Stub(params (HttpStatusCode Status, string Body)[] answers) : HttpMessageHandler
    {
        public List<(HttpMethod Method, string Url, string? Body)> Asked { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Asked.Add((request.Method, request.RequestUri!.ToString(), request.Content is null ? null : await request.Content.ReadAsStringAsync(ct)));
            var (status, body) = answers[Math.Min(Asked.Count, answers.Length) - 1];
            return new HttpResponseMessage(status) { Content = new StringContent(body) };
        }
    }

    private static Site With(Stub stub) => new(stub, TimeSpan.FromMilliseconds(1));

    [Fact]
    public async Task Reads_a_scene_and_skips_what_is_odd()
    {
        var stub = new Stub((HttpStatusCode.OK, """
            {"scene_id":"abc","title":"T",
             "markers":[{"name":"Hello","start_time":61500,"tag_name":"Dance"},{"name":"Pool","start_time":"90000","tag_name":null,"end_time":95000},{"name":"","start_time":1},{"name":"x"},7],
             "urls":["https://example.com/a","javascript:alert(1)",null],
             "movies":[{"id":5,"title":"Film","description":null,"release_date":"0001-01-01","urls":[{"url":"https://example.com/film"}],"scenes":[{"scene_id":"zzz","scene_index":1},{"scene_id":"abc","scene_index":3}]}],
             "galleries":[{},{"files":[{"md5":"AB"}],"urls":[{"url":"https://example.com/g"}]}],
             "images":[{"type":"cover","url":"https://example.com/c.jpg"},{"type":"gallery","url":"file:///etc/passwd"}]}
            """));
        var scene = await With(stub).SceneAsync("abc", default);
        Assert.Equal("https://timestamp.trade/json-scene/abc", stub.Asked[0].Url);
        Assert.Equal([new Marker(61.5, null, "Dance", "Hello"), new Marker(90, 95, "Pool", "Pool")], scene!.Markers);
        Assert.Equal(["https://example.com/a"], scene.Urls);
        var group = Assert.Single(scene.Groups);
        Assert.Equal(("5", "Film", (DateOnly?)null, (int?)3), (group.Id, group.Title, group.Date, group.SceneIndex));
        Assert.Equal("ab", Assert.Single(scene.Galleries[1].Md5s));
        Assert.Equal([new SiteImage("https://example.com/c.jpg", true)], scene.Images);
    }

    [Theory]
    [InlineData("[]")]
    [InlineData("{}")]
    [InlineData("null")]
    [InlineData("")]
    public async Task An_empty_answer_means_unknown(string body)
    {
        Assert.Null(await With(new Stub((HttpStatusCode.OK, body))).SceneAsync("1", default));
        Assert.Null(await With(new Stub((HttpStatusCode.OK, body))).FindSceneAsync("1", default));
        Assert.Empty(await With(new Stub((HttpStatusCode.OK, body))).GalleriesAsync("1", default));
    }

    [Fact]
    public async Task Not_found_means_unknown() => Assert.Null(await With(new Stub((HttpStatusCode.NotFound, "no"))).FindSceneAsync("1", default));

    [Fact]
    public async Task Tries_again_when_the_site_is_busy()
    {
        var stub = new Stub((HttpStatusCode.TooManyRequests, ""), (HttpStatusCode.OK, """{"scene_id":12}"""));
        Assert.Equal("12", await With(stub).FindSceneAsync("a/b", default));
        Assert.Equal(["https://timestamp.trade/get-markers/a%2Fb", "https://timestamp.trade/get-markers/a%2Fb"], stub.Asked.Select(a => a.Url));
    }

    [Theory]
    [InlineData(HttpStatusCode.InternalServerError, "", 3)]
    [InlineData(HttpStatusCode.Forbidden, "", 1)]
    [InlineData(HttpStatusCode.OK, "<html>", 1)]
    public async Task A_failing_site_is_reported(HttpStatusCode status, string body, int asked)
    {
        var stub = new Stub((status, body));
        await Assert.ThrowsAsync<SiteUnavailableException>(() => With(stub).FindSceneAsync("1", default));
        Assert.Equal(asked, stub.Asked.Count);
    }

    [Fact]
    public async Task Submits_json_and_reports_a_refusal()
    {
        var stub = new Stub((HttpStatusCode.OK, "thanks"), (HttpStatusCode.NotFound, ""));
        var site = With(stub);
        await site.SubmitVideoAsync(new JsonObject { ["title"] = "T" }, default);
        Assert.Equal((HttpMethod.Post, "https://timestamp.trade/submit-stash", """{"title":"T"}"""), stub.Asked[0]);
        await Assert.ThrowsAsync<SiteUnavailableException>(() => site.SubmitGalleryAsync([], default));
    }

    [Theory]
    [InlineData("https://timestamp.trade/scene/12", "12")]
    [InlineData("https://timestamp.trade/scene/12/?a=b", "12")]
    [InlineData("https://timestamp.trade/scene/", null)]
    [InlineData("https://example.com/scene/12", null)]
    public void Reads_the_scene_id_from_an_address(string url, string? id) => Assert.Equal(id, Site.SceneId(url));
}
