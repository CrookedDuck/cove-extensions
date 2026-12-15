using System.Text.Json;
using AiServerSetup;
using Xunit;

public class VastClientTests
{
    [Fact]
    public void ReadsAnOffer()
    {
        using var doc = JsonDocument.Parse("""
            {"id": 123, "gpu_name": "RTX 4090", "num_gpus": 1, "gpu_ram": 24564, "dph_total": 0.3411,
             "reliability2": 0.991, "inet_down": 812.5, "inet_up": 640.1, "inet_down_cost": 0.003,
             "geolocation": "Norway, NO", "cuda_max_good": 13.1, "dlperf": 101.2, "cpu_ram": 64300}
            """);
        var offer = VastClient.ParseOffer(doc.RootElement);
        Assert.Equal(123, offer.Id);
        Assert.Equal("RTX 4090", offer.GpuName);
        Assert.Equal(24.0, offer.GpuRamGb);
        Assert.Equal(0.3411, offer.PricePerHour);
        Assert.Equal(0.991, offer.Reliability);
        Assert.Equal("Norway, NO", offer.Location);
    }

    [Fact]
    public void PrefersTheDirectSshPort()
    {
        using var doc = JsonDocument.Parse("""
            {"id": 9, "actual_status": "running", "ssh_host": "ssh4.vast.ai", "ssh_port": 31234,
             "public_ipaddr": "203.0.113.7\n", "ports": {"22/tcp": [{"HostIp": "0.0.0.0", "HostPort": "40022"}]}}
            """);
        var instance = VastClient.ParseInstance(doc.RootElement);
        Assert.Equal("203.0.113.7", instance.SshHost);
        Assert.Equal(40022, instance.SshPort);
    }

    [Fact]
    public void FallsBackToTheSshProxy()
    {
        using var doc = JsonDocument.Parse("""
            {"id": 9, "actual_status": "loading", "status_msg": "Pulling image", "ssh_host": "ssh4.vast.ai", "ssh_port": 31234}
            """);
        var instance = VastClient.ParseInstance(doc.RootElement);
        Assert.Equal("ssh4.vast.ai", instance.SshHost);
        Assert.Equal(31234, instance.SshPort);
        Assert.Equal("loading", instance.ActualStatus);
    }
}

public class VastClientHttpTests
{
    private sealed class FakeVast : HttpMessageHandler
    {
        public List<string> Seen { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var path = request.RequestUri!.AbsolutePath;
            var auth = request.Headers.Authorization?.Parameter;
            Seen.Add($"{path} {auth}");
            HttpResponseMessage Json(int status, string body) => new((System.Net.HttpStatusCode)status) { Content = new StringContent(body) };
            if (auth != "good-key-0123456789abcdef" && auth != "instances-only-key-0123456789")
                return Task.FromResult(Json(401, """{"error": "This action requires login."}"""));
            return Task.FromResult(path switch
            {
                // vast.ai moving an endpoint: the key must go along to the new address.
                "/api/v0/users/current/" => new HttpResponseMessage(System.Net.HttpStatusCode.MovedPermanently) { Headers = { Location = new Uri("/api/v0/users/me/", UriKind.Relative) } },
                "/api/v0/users/me/" when auth == "good-key-0123456789abcdef" => Json(200, """{"credit": 18.42}"""),
                "/api/v0/users/me/" => Json(403, """{"msg": "Permission denied"}"""),
                "/api/v1/instances/" => Json(200, """{"instances": []}"""),
                _ => Json(404, "{}"),
            });
        }
    }

    private static HttpClient Client(FakeVast fake) => new(fake);

    [Fact]
    public async Task KeepsTheKeyAcrossRedirectsAndReadsTheCredit()
    {
        var fake = new FakeVast();
        var credit = await new VastClient(Client(fake), "good-key-0123456789abcdef").GetCreditAsync(CancellationToken.None);
        Assert.Equal(18.42, credit);
        Assert.All(fake.Seen, line => Assert.EndsWith("good-key-0123456789abcdef", line));
    }

    [Fact]
    public async Task AcceptsAKeyThatMayOnlyManageInstances()
    {
        var credit = await new VastClient(Client(new FakeVast()), "instances-only-key-0123456789").GetCreditAsync(CancellationToken.None);
        Assert.Null(credit);
    }

    [Fact]
    public async Task RefusesAWrongKeyWithVastsReason()
    {
        var error = await Assert.ThrowsAsync<VastApiException>(() => new VastClient(Client(new FakeVast()), "wrong-key-0123456789abcdef").GetCreditAsync(CancellationToken.None));
        Assert.Contains("did not accept the API key", error.Message);
        Assert.Contains("requires login", error.Message);
    }
}
