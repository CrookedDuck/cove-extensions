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
