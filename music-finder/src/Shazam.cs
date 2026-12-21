using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;

namespace MusicFinder;

/// <summary>Shazam didn't answer, refused, or answered something unreadable. Trying the next video won't help.</summary>
public sealed class ShazamUnavailableException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>
/// Asks Shazam which song a signature belongs to. This is the address Shazam's own app uses, not a public API: it can
/// change or stop at any time, so requests go one at a time with a pause between them.
/// </summary>
public sealed class Shazam(HttpMessageHandler? handler = null, TimeSpan? pause = null, string? address = null)
{
    public const string DefaultAddress = "https://amp.shazam.com";
    private const string UserAgent = "Dalvik/2.1.0 (Linux; U; Android 5.0.2; VS980 4G Build/LRX22G)";
    private const int Attempts = 3;
    private static readonly TimeSpan MaxWait = TimeSpan.FromMinutes(2);

    private readonly HttpClient _http = new(handler ?? new SocketsHttpHandler { AutomaticDecompression = DecompressionMethods.All })
    {
        Timeout = TimeSpan.FromSeconds(20),
    };
    private readonly TimeSpan _pause = pause ?? TimeSpan.FromSeconds(2);
    private readonly string _address = (string.IsNullOrWhiteSpace(address) ? DefaultAddress : address).TrimEnd('/');
    private readonly SemaphoreSlim _turn = new(1, 1);
    private DateTime _next = DateTime.MinValue;

    public async Task<Heard> RecognizeAsync(Signature signature, double at, CancellationToken ct)
    {
        await _turn.WaitAsync(ct);
        try
        {
            for (var attempt = 1; ; attempt++)
            {
                var wait = _next - DateTime.UtcNow;
                if (wait > TimeSpan.Zero)
                    await Task.Delay(wait, ct);
                var (answer, retryAfter, problem) = await AskAsync(signature, at, ct);
                _next = DateTime.UtcNow + _pause;
                if (answer is not null)
                    return answer;
                if (attempt == Attempts || retryAfter is null)
                    throw new ShazamUnavailableException(problem!);
                // Too many requests, or a hiccup: back off, longer each time.
                var back = retryAfter.Value > TimeSpan.Zero ? retryAfter.Value : _pause * (5 * attempt);
                if (back > MaxWait)
                    throw new ShazamUnavailableException(problem!);
                _next = DateTime.UtcNow + back;
            }
        }
        finally
        {
            _turn.Release();
        }
    }

    /// <summary>An answer, or a problem. A problem worth another try also has a wait (zero: no wait was named).</summary>
    private async Task<(Heard? Answer, TimeSpan? RetryAfter, string? Problem)> AskAsync(Signature signature, double at, CancellationToken ct)
    {
        var url = $"{_address}/discovery/v5/en-US/GB/iphone/-/tag/{Guid.NewGuid().ToString().ToUpperInvariant()}/{Guid.NewGuid().ToString().ToUpperInvariant()}"
            + "?sync=true&webv3=true&sampling=true&connected=&shazamapiversion=v3&sharehub=true&hubv5minorversion=v5.1&hidelb=true&video=v3";
        // Bytes, not JsonContent: that goes out in chunks without a length, which Shazam's own app doesn't do.
        var body = new ByteArrayContent(JsonSerializer.SerializeToUtf8Bytes(new
        {
            timezone = "Europe/London",
            signature = new { uri = signature.ToUri(), samplems = signature.Milliseconds },
            timestamp = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
            context = new { },
            geolocation = new { },
        }));
        body.Headers.ContentType = new MediaTypeHeaderValue("application/json");
        using var request = new HttpRequestMessage(HttpMethod.Post, url) { Content = body };
        request.Headers.TryAddWithoutValidation("User-Agent", UserAgent);
        request.Headers.TryAddWithoutValidation("X-Shazam-Platform", "IPHONE");
        request.Headers.TryAddWithoutValidation("X-Shazam-AppVersion", "14.1.0");
        request.Headers.TryAddWithoutValidation("Accept", "*/*");
        request.Headers.TryAddWithoutValidation("Accept-Language", "en-US");
        try
        {
            using var response = await _http.SendAsync(request, ct);
            if (response.StatusCode == HttpStatusCode.TooManyRequests || (int)response.StatusCode >= 500)
            {
                var named = response.Headers.RetryAfter?.Delta ?? response.Headers.RetryAfter?.Date - DateTimeOffset.UtcNow;
                return (null, named > TimeSpan.Zero ? named : TimeSpan.Zero, response.StatusCode == HttpStatusCode.TooManyRequests
                    ? "Shazam is refusing requests because there were too many. Try again later."
                    : $"Shazam answered with an error ({(int)response.StatusCode}). Try again later.");
            }
            if (!response.IsSuccessStatusCode)
                return (null, null, $"Shazam refused the request ({(int)response.StatusCode}). Its unofficial connection may have changed.");
            using var json = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(ct), cancellationToken: ct);
            return (Listening.Read(json.RootElement, at), null, null);
        }
        catch (JsonException)
        {
            return (null, null, "Shazam's answer could not be read. Its unofficial connection may have changed.");
        }
        catch (HttpRequestException ex)
        {
            return (null, TimeSpan.Zero, $"Cove could not reach Shazam: {ex.Message}");
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return (null, TimeSpan.Zero, "Shazam took too long to answer.");
        }
    }
}
