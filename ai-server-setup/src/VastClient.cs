using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace AiServerSetup;

public sealed record OfferSearch(double? MinGpuRamGb, double? MaxPricePerHour, double? MinReliability, double? MinDownloadMbps, int? DiskGb);

public sealed record VastOffer(
    long Id, string GpuName, int NumGpus, double GpuRamGb, double PricePerHour, double Reliability,
    double DownloadMbps, double UploadMbps, double DownloadCostPerGb, string Location, double CudaVersion,
    double DlPerf, double CpuRamGb);

public sealed record VastInstance(
    long Id, string? ActualStatus, string? IntendedStatus, string? StatusMessage, string? SshHost, int? SshPort,
    string? GpuName, double? PricePerHour);

public sealed class VastApiException(string message, int status) : Exception(message)
{
    public int Status { get; } = status;
}

/// <summary>
/// The parts of vast.ai's REST API (the one its own <c>vastai</c> command line uses) that renting an AI
/// server needs: search offers, rent one, read its state and SSH address, give it our SSH key, stop,
/// start and destroy it.
/// </summary>
public sealed class VastClient(HttpClient http, string apiKey)
{
    /// <summary>vast.ai's API; COVE_VAST_API_URL replaces it for tests.</summary>
    public static readonly string BaseUrl = Environment.GetEnvironmentVariable("COVE_VAST_API_URL") ?? "https://console.vast.ai/api/v0";

    /// <summary>The newest CUDA the AI server's PyTorch build (cu132) runs on needs a driver for CUDA 13.</summary>
    public const double MinCudaVersion = 13.0;

    public async Task<List<VastOffer>> SearchOffersAsync(OfferSearch search, CancellationToken ct)
    {
        var disk = search.DiskGb ?? 40;
        var query = new JsonObject
        {
            ["verified"] = new JsonObject { ["eq"] = true },
            ["external"] = new JsonObject { ["eq"] = false },
            ["rentable"] = new JsonObject { ["eq"] = true },
            ["rented"] = new JsonObject { ["eq"] = false },
            ["num_gpus"] = new JsonObject { ["eq"] = 1 },
            ["cuda_max_good"] = new JsonObject { ["gte"] = MinCudaVersion },
            ["disk_space"] = new JsonObject { ["gte"] = disk },
            ["cpu_arch"] = new JsonObject { ["eq"] = "amd64" },
            ["order"] = new JsonArray(new JsonArray("dph_total", "asc")),
            ["type"] = "on-demand",
            ["limit"] = 40,
            ["allocated_storage"] = disk,
        };
        if (search.MinGpuRamGb is { } ram)
            query["gpu_ram"] = new JsonObject { ["gte"] = ram * 1000 };
        if (search.MaxPricePerHour is { } price)
            query["dph_total"] = new JsonObject { ["lte"] = price };
        if (search.MinReliability is { } reliability)
            query["reliability"] = new JsonObject { ["gte"] = reliability };
        if (search.MinDownloadMbps is { } down)
            query["inet_down"] = new JsonObject { ["gte"] = down };

        using var response = await SendAsync(HttpMethod.Post, "/bundles/", query, ct);
        var json = await ReadJsonAsync(response, ct);
        if (!json.TryGetProperty("offers", out var offers) || offers.ValueKind != JsonValueKind.Array)
            return [];
        return offers.EnumerateArray().Select(ParseOffer).ToList();
    }

    public static VastOffer ParseOffer(JsonElement o) => new(
        Id: Long(o, "id") ?? Long(o, "ask_contract_id") ?? 0,
        GpuName: Str(o, "gpu_name") ?? "GPU",
        NumGpus: (int)(Num(o, "num_gpus") ?? 1),
        GpuRamGb: Math.Round((Num(o, "gpu_ram") ?? 0) / 1024.0, 1),
        PricePerHour: Num(o, "dph_total") ?? 0,
        Reliability: Num(o, "reliability2") ?? Num(o, "reliability") ?? 0,
        DownloadMbps: Num(o, "inet_down") ?? 0,
        UploadMbps: Num(o, "inet_up") ?? 0,
        DownloadCostPerGb: Num(o, "inet_down_cost") ?? 0,
        Location: Str(o, "geolocation") ?? "",
        CudaVersion: Num(o, "cuda_max_good") ?? 0,
        DlPerf: Num(o, "dlperf") ?? 0,
        CpuRamGb: Math.Round((Num(o, "cpu_ram") ?? 0) / 1024.0, 0));

    /// <summary>Rents an offer. Returns the new instance's id.</summary>
    public async Task<long> CreateInstanceAsync(long offerId, string image, int diskGb, string label, CancellationToken ct)
    {
        var body = new JsonObject
        {
            ["client_id"] = "me",
            ["image"] = image,
            ["disk"] = diskGb,
            ["label"] = label,
            // Keeps vast.ai's tmux out of SSH sessions, and makes the instance's own ID and API key
            // readable from SSH sessions for the watchdog that stops the machine when Cove is gone.
            ["onstart"] = "touch ~/.no_auto_tmux; env | grep -E '^(CONTAINER_ID|CONTAINER_API_KEY|VAST_CONTAINERLABEL)=' >> /etc/environment",
            ["runtype"] = "ssh_direc ssh_proxy",
            ["env"] = new JsonObject(),
        };
        using var response = await SendAsync(HttpMethod.Put, $"/asks/{offerId}/", body, ct);
        var json = await ReadJsonAsync(response, ct);
        if (json.TryGetProperty("success", out var success) && success.ValueKind == JsonValueKind.False)
            throw new VastApiException(Str(json, "msg") ?? Str(json, "error") ?? "vast.ai did not rent the machine.", 400);
        return Long(json, "new_contract") ?? throw new VastApiException("vast.ai did not return the new instance's id.", 500);
    }

    /// <summary>The instance, or null when vast.ai no longer has it.</summary>
    public async Task<VastInstance?> GetInstanceAsync(long id, CancellationToken ct)
    {
        using var response = await SendAsync(HttpMethod.Get, $"/instances/{id}/?owner=me", null, ct, allowNotFound: true);
        if (response.StatusCode == System.Net.HttpStatusCode.NotFound)
            return null;
        var json = await ReadJsonAsync(response, ct);
        if (!json.TryGetProperty("instances", out var row) || row.ValueKind != JsonValueKind.Object)
            return null;
        return ParseInstance(row);
    }

    public static VastInstance ParseInstance(JsonElement row)
    {
        string? host = null;
        int? port = null;
        // A directly mapped SSH port is faster than vast.ai's SSH proxy; use it when the machine has one.
        if (row.TryGetProperty("ports", out var ports) && ports.ValueKind == JsonValueKind.Object
            && ports.TryGetProperty("22/tcp", out var mapped) && mapped.ValueKind == JsonValueKind.Array
            && mapped.GetArrayLength() > 0 && Str(row, "public_ipaddr") is { Length: > 0 } ip)
        {
            var hostPort = mapped[0].TryGetProperty("HostPort", out var hp) ? hp.ToString() : null;
            if (int.TryParse(hostPort, out var parsed))
            {
                host = ip.Trim();
                port = parsed;
            }
        }
        if (host is null && Str(row, "ssh_host") is { Length: > 0 } sshHost && Num(row, "ssh_port") is { } sshPort)
        {
            host = sshHost;
            port = (int)sshPort;
        }
        return new VastInstance(
            Long(row, "id") ?? 0,
            Str(row, "actual_status"),
            Str(row, "intended_status") ?? Str(row, "next_state"),
            Str(row, "status_msg"),
            host,
            port,
            Str(row, "gpu_name"),
            Num(row, "dph_total"));
    }

    public async Task AttachSshKeyAsync(long id, string publicKey, CancellationToken ct)
    {
        using var response = await SendAsync(HttpMethod.Post, $"/instances/{id}/ssh/", new JsonObject { ["ssh_key"] = publicKey }, ct);
        await ReadJsonAsync(response, ct);
    }

    public async Task SetStateAsync(long id, string state, CancellationToken ct)
    {
        using var response = await SendAsync(HttpMethod.Put, $"/instances/{id}/", new JsonObject { ["state"] = state }, ct);
        var json = await ReadJsonAsync(response, ct);
        if (json.TryGetProperty("success", out var success) && success.ValueKind == JsonValueKind.False)
            throw new VastApiException(Str(json, "msg") ?? $"vast.ai refused to change the machine to {state}.", 400);
    }

    public async Task DestroyAsync(long id, CancellationToken ct)
    {
        using var response = await SendAsync(HttpMethod.Delete, $"/instances/{id}/", new JsonObject(), ct, allowNotFound: true);
        if (response.StatusCode != System.Net.HttpStatusCode.NotFound)
            await ReadJsonAsync(response, ct);
    }

    /// <summary>
    /// Checks the key. Returns the account's credit, or null when the key works but may not read the
    /// account (a key limited to instances, for example).
    /// </summary>
    public async Task<double?> GetCreditAsync(CancellationToken ct)
    {
        try
        {
            using var response = await SendAsync(HttpMethod.Get, "/users/current/", null, ct);
            var json = await ReadJsonAsync(response, ct);
            return Num(json, "credit") ?? Num(json, "balance");
        }
        catch (VastApiException ex) when (ex.Status is 401 or 403)
        {
            // The check vast.ai's own API guide uses: list the instances.
            using var response = await SendAsync(HttpMethod.Get, "/instances/", null, ct, version: "v1");
            await ReadJsonAsync(response, ct);
            return null;
        }
    }

    private async Task<HttpResponseMessage> SendAsync(HttpMethod method, string path, JsonNode? body, CancellationToken ct, bool allowNotFound = false, string version = "v0")
    {
        var url = new Uri((version == "v0" ? BaseUrl : BaseUrl.Replace("/api/v0", "/api/" + version)) + path);
        HttpResponseMessage response;
        // Redirects are followed here rather than by HttpClient, which drops the Authorization header
        // on every redirect, so vast.ai would see the redirected request as not logged in.
        for (var hop = 0; ; hop++)
        {
            using var request = new HttpRequestMessage(method, url);
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);
            request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
            if (body is not null)
                // A plain body with a length (JsonContent streams it chunked, which some servers do not read).
                request.Content = new StringContent(body.ToJsonString(), System.Text.Encoding.UTF8, "application/json");
            try
            {
                response = await http.SendAsync(request, ct);
            }
            catch (HttpRequestException ex)
            {
                throw new VastApiException($"Could not reach vast.ai: {ex.Message}", 502);
            }
            var code = (int)response.StatusCode;
            if (code is >= 300 and < 400 && response.Headers.Location is { } location && hop < 3)
            {
                var next = location.IsAbsoluteUri ? location : new Uri(url, location);
                response.Dispose();
                if (next.Host != url.Host || next.Scheme != Uri.UriSchemeHttps && url.Scheme == Uri.UriSchemeHttps)
                    throw new VastApiException($"vast.ai redirected to {next.Host}, which Cove does not send the API key to.", 502);
                url = next;
                continue;
            }
            break;
        }
        if (response.IsSuccessStatusCode || (allowNotFound && response.StatusCode == System.Net.HttpStatusCode.NotFound))
            return response;

        var text = await response.Content.ReadAsStringAsync(ct);
        var status = (int)response.StatusCode;
        response.Dispose();
        var message = status switch
        {
            401 or 403 => "vast.ai did not accept the API key. Copy it again from vast.ai → Account → Keys; a key limited to some permissions needs to read and manage instances.",
            _ => $"vast.ai answered {status}.",
        };
        try
        {
            using var doc = JsonDocument.Parse(text);
            var detail = Str(doc.RootElement, "msg") ?? Str(doc.RootElement, "error_description") ?? Str(doc.RootElement, "error");
            if (!string.IsNullOrWhiteSpace(detail))
                message += " " + detail;
        }
        catch (JsonException)
        {
        }
        throw new VastApiException(message, status);
    }

    private static async Task<JsonElement> ReadJsonAsync(HttpResponseMessage response, CancellationToken ct)
    {
        var text = await response.Content.ReadAsStringAsync(ct);
        if (string.IsNullOrWhiteSpace(text))
            return default;
        try
        {
            using var doc = JsonDocument.Parse(text);
            return doc.RootElement.Clone();
        }
        catch (JsonException)
        {
            throw new VastApiException("vast.ai sent an answer that is not JSON.", 502);
        }
    }

    private static string? Str(JsonElement e, string name)
        => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    private static double? Num(JsonElement e, string name)
    {
        if (e.ValueKind != JsonValueKind.Object || !e.TryGetProperty(name, out var v))
            return null;
        return v.ValueKind switch
        {
            JsonValueKind.Number => v.GetDouble(),
            JsonValueKind.String when double.TryParse(v.GetString(), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var d) => d,
            _ => null,
        };
    }

    private static long? Long(JsonElement e, string name) => Num(e, name) is { } d ? (long)d : null;
}
