using System.Net;
using System.Text.Json;
using MusicFinder;
using Xunit;

public sealed class ShazamTests
{
    private sealed class Answers(params Func<HttpResponseMessage>[] answers) : HttpMessageHandler
    {
        public List<(string Url, string Body)> Asked { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Assert.True(request.Content!.Headers.ContentLength > 0);
            Asked.Add((request.RequestUri!.ToString(), await request.Content.ReadAsStringAsync(ct)));
            return answers[Math.Min(Asked.Count, answers.Length) - 1]();
        }
    }

    private static HttpResponseMessage Json(string body) => new(HttpStatusCode.OK) { Content = new StringContent(body) };
    private static HttpResponseMessage Status(int status) => new((HttpStatusCode)status);
    private static readonly Signature Tune = Signature.From(SignatureTests.Tune());

    private static Task<Heard> Ask(Answers answers) => new Shazam(answers, TimeSpan.FromMilliseconds(1)).RecognizeAsync(Tune, 7, default);

    [Fact]
    public async Task Sends_only_the_signature()
    {
        var answers = new Answers(() => Json("""{"track":{"title":"S","subtitle":"B"}}"""));
        Assert.Equal("B - S", (await Ask(answers)).Song!.TrackId);
        var (url, body) = Assert.Single(answers.Asked);
        Assert.StartsWith("https://amp.shazam.com/discovery/v5/", url);
        var sent = JsonDocument.Parse(body).RootElement;
        Assert.Equal(12000, sent.GetProperty("signature").GetProperty("samplems").GetInt32());
        Assert.StartsWith("data:audio/vnd.shazam.sig;base64,", sent.GetProperty("signature").GetProperty("uri").GetString());
    }

    [Fact]
    public async Task Tries_again_after_too_many_requests()
    {
        var answers = new Answers(() => Status(429), () => Status(503), () => Json("{}"));
        Assert.Null((await Ask(answers)).Song);
        Assert.Equal(3, answers.Asked.Count);
    }

    [Theory]
    [InlineData(429, 3)]
    [InlineData(403, 1)]
    public async Task Gives_up_with_a_reason(int status, int asked)
    {
        var answers = new Answers(() => Status(status));
        await Assert.ThrowsAsync<ShazamUnavailableException>(() => Ask(answers));
        Assert.Equal(asked, answers.Asked.Count);
    }

    [Fact]
    public async Task A_web_page_is_not_an_answer()
        => await Assert.ThrowsAsync<ShazamUnavailableException>(() => Ask(new Answers(() => Json("<html>"))));
}
