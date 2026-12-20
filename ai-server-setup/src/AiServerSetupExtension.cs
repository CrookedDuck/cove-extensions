using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Cove.Core.Auth;
using Cove.Core.Entities;
using Cove.Core.Interfaces;
using Cove.Plugins;
using Cove.Sdk;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.StaticFiles;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace AiServerSetup;

public sealed record ApiKeyRequest(string? ApiKey);
public sealed record RentRequest(VastOffer? Offer);
public sealed record CheckRequest(string? Url);
public sealed record MappingsRequest(string? Kind, string? BaseUrl);
public sealed record PreviousSettingsRequest(string? Settings);

/// <summary>
/// AI Server Setup: gets the AI server that skier233's AI extensions need (nsfw_ai_model_server) running,
/// either on a GPU rented from vast.ai or on the user's own computer, and points AI Core at it.
/// </summary>
public sealed class AiServerSetupExtension : FullExtensionBase
{
    public const string ExtensionId = "io.github.crookedduck.ai-server-setup";
    private const string SettingsTab = "ai-server-setup";

    /// <summary>Model zips are a few hundred MB, some over a GB.</summary>
    private const long MaxModelFileBytes = 8L * 1024 * 1024 * 1024;

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(20) };
    private static readonly FileExtensionContentTypeProvider ContentTypes = new();

    private string _dataDirectory = Path.Combine(Path.GetTempPath(), "cove-ai-server-setup");
    private CloudServer? _cloud;
    private IServiceProvider? _services;

    private string RouteBase => "/api/extensions/" + Id;

    private CloudServer Cloud => _cloud ?? throw new InvalidOperationException("AI Server Setup is still starting.");

    public override UIManifest GetUIManifest() => ManifestBuilder()
        .AddSettingsTab(SettingsTab, "AI Server Setup", SettingsTabLayout.Page, order: 295, icon: "cpu", parentTabKey: "data-sources",
            description: "Run the AI server on a rented vast.ai GPU or on your own computer, and connect AI Core to it.")
        .AddSettingsSection(SettingsTab, "AI Server Setup", "AiServerSetupPage", id: "ai-server-setup-page")
        .Build();

    public override void ConfigureServices(IServiceCollection services, ExtensionContext context)
    {
        _dataDirectory = context.DataDirectory;
    }

    public override async Task InitializeAsync(IServiceProvider services, CancellationToken ct = default)
    {
        _services = services;
        Directory.CreateDirectory(_dataDirectory);
        var logger = services.GetService<ILoggerFactory>()?.CreateLogger("AiServerSetup");
        _cloud = new CloudServer(Store, _dataDirectory, CovePort, logger);
        await _cloud.LoadAsync(ct);
    }

    public override async Task ShutdownAsync(CancellationToken ct = default)
    {
        if (_cloud is { } cloud)
            await cloud.DisposeAsync();
        _cloud = null;
    }

    /// <summary>The port Cove's web server listens on, for the tunnel back from the rented machine.</summary>
    private int CovePort()
    {
        var addresses = _services?.GetService<IServer>()?.Features.Get<IServerAddressesFeature>()?.Addresses ?? [];
        foreach (var scheme in new[] { "http://", "https://" })
        {
            foreach (var address in addresses.Where(a => a.StartsWith(scheme, StringComparison.OrdinalIgnoreCase)))
            {
                var colon = address.LastIndexOf(':');
                if (colon > 0 && int.TryParse(address[(colon + 1)..].TrimEnd('/'), out var port) && port > 0)
                    return port;
            }
        }
        return _services?.GetService<CoveConfiguration>()?.Port ?? 5073;
    }

    private List<string> LibraryRoots()
        => MediaPaths.DistinctRoots((_services?.GetService<CoveConfiguration>()?.CovePaths ?? []).Select(p => p.Path));

    public override void MapEndpoints(IEndpointRouteBuilder endpoints)
    {
        var admin = Permissions.SystemSettingsWrite;

        endpoints.MapGet(RouteBase + "/state", async () => Results.Json(await BuildStateAsync(), Json))
            .RequireCovePermission(admin);

        // ── vast.ai ─────────────────────────────────────────────────
        endpoints.MapPut(RouteBase + "/vast/key", (ApiKeyRequest body, CancellationToken ct) => Guard(async () =>
            {
                var key = (body.ApiKey ?? "").Trim();
                if (key.Length < 20)
                    return Problem("Paste the whole API key from vast.ai (Account → Keys).");
                var credit = await CloudServer.VastWith(key).GetCreditAsync(ct);
                await Cloud.UpdateAsync(s => s.VastApiKey = key, ct);
                return Results.Json(new { credit }, Json);
            }))
            .RequireCovePermission(admin);

        endpoints.MapDelete(RouteBase + "/vast/key", (CancellationToken ct) => Guard(async () =>
            {
                await Cloud.UpdateAsync(s => s.VastApiKey = null, ct);
                return Results.NoContent();
            }))
            .RequireCovePermission(admin);

        endpoints.MapGet(RouteBase + "/vast/credit", (CancellationToken ct) => Guard(async () =>
                Results.Json(new { credit = await Cloud.Vast().GetCreditAsync(ct) }, Json)))
            .RequireCovePermission(admin);

        endpoints.MapPut(RouteBase + "/vast/settings", (CloudSettings body, CancellationToken ct) => Guard(async () =>
            {
                var settings = body.Normalize();
                await Cloud.UpdateAsync(s => s.Settings = settings, ct);
                return Results.Json(settings, Json);
            }))
            .RequireCovePermission(admin);

        endpoints.MapPost(RouteBase + "/vast/offers", (OfferSearch body, CancellationToken ct) => Guard(async () =>
            {
                var disk = await Cloud.ReadAsync(s => s.Settings.DiskGb);
                var offers = await Cloud.Vast().SearchOffersAsync(body with { DiskGb = disk }, ct);
                return Results.Json(new { offers }, Json);
            }))
            .RequireCovePermission(admin);

        endpoints.MapPost(RouteBase + "/vast/rent", (RentRequest body, CancellationToken ct) => Guard(async () =>
            {
                if (body.Offer is not { Id: > 0 } offer)
                    return Problem("Pick an offer to rent.");
                var instance = await Cloud.RentAsync(offer, ct);
                return Results.Json(instance, Json);
            }))
            .RequireCovePermission(admin);

        endpoints.MapPost(RouteBase + "/vast/stop", (CancellationToken ct) => Guard(async () =>
            {
                await Cloud.StopAsync("Stopped from Cove", ct);
                return Results.NoContent();
            }))
            .RequireCovePermission(admin);

        endpoints.MapPost(RouteBase + "/vast/start", (CancellationToken ct) => Guard(async () =>
            {
                await Cloud.StartAsync(ct);
                return Results.NoContent();
            }))
            .RequireCovePermission(admin);

        endpoints.MapPost(RouteBase + "/vast/reconnect", (CancellationToken ct) => Guard(async () =>
            {
                await Cloud.ReconnectAsync(ct);
                return Results.NoContent();
            }))
            .RequireCovePermission(admin);

        endpoints.MapPost(RouteBase + "/vast/destroy", (CancellationToken ct) => Guard(async () =>
            {
                await Cloud.DestroyAsync("Destroyed from Cove", ct);
                return Results.NoContent();
            }))
            .RequireCovePermission(admin);

        endpoints.MapPost(RouteBase + "/vast/forget", (CancellationToken ct) => Guard(async () =>
            {
                await Cloud.ForgetAsync(ct);
                return Results.NoContent();
            }))
            .RequireCovePermission(admin);

        endpoints.MapGet(RouteBase + "/vast/server-log", () => Guard(() =>
                Task.FromResult(Results.Text(Cloud.ServerLogTail(300), "text/plain; charset=utf-8"))))
            .RequireCovePermission(admin);

        // ── Model files sent to rented machines ─────────────────────
        endpoints.MapPut(RouteBase + "/models/{name}", (string name, HttpRequest request, CancellationToken ct) => Guard(async () =>
            {
                var safe = SafeModelFileName(name);
                if (safe is null)
                    return Problem("Model files must be .zip, .lic, .pt, .pt2, .enc, .yaml or .json files.");
                if (request.HttpContext.Features.Get<IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } limit)
                    limit.MaxRequestBodySize = MaxModelFileBytes;
                Directory.CreateDirectory(Cloud.ModelsDirectory);
                var target = Path.Combine(Cloud.ModelsDirectory, safe);
                var partial = target + ".uploading";
                await using (var file = File.Create(partial))
                    await request.Body.CopyToAsync(file, ct);
                File.Move(partial, target, overwrite: true);
                return Results.Json(new { name = safe, size = new FileInfo(target).Length }, Json);
            }))
            .RequireCovePermission(admin);

        endpoints.MapDelete(RouteBase + "/models/{name}", (string name) => Guard(() =>
            {
                if (SafeModelFileName(name) is { } safe)
                    File.Delete(Path.Combine(Cloud.ModelsDirectory, safe));
                return Task.FromResult(Results.NoContent());
            }))
            .RequireCovePermission(admin);

        // ── Own computer ────────────────────────────────────────────
        endpoints.MapPost(RouteBase + "/local/check", (CheckRequest body, CancellationToken ct) => Guard(async () =>
                Results.Json(await CheckServerAsync(body.Url, ct), Json)))
            .RequireCovePermission(admin);

        // ── AI Core path mappings ───────────────────────────────────
        endpoints.MapPost(RouteBase + "/mappings", (MappingsRequest body, CancellationToken ct) => Guard(async () =>
            {
                var roots = LibraryRoots();
                if (roots.Count == 0)
                    return Problem("Cove has no library folders yet (Settings → Library).");
                string mediaBase;
                string? serverBaseUrl = null;
                var token = await Cloud.ReadAsync(s => s.MediaToken);
                if (body.Kind == "vast")
                {
                    var instance = await Cloud.ReadAsync(s => s.Instance)
                        ?? throw new InvalidOperationException("No machine is rented.");
                    mediaBase = $"http://127.0.0.1:{instance.RemotePort}{RouteBase}/media/{token}";
                    serverBaseUrl = $"http://127.0.0.1:{instance.LocalPort}";
                }
                else
                {
                    if (!Uri.TryCreate((body.BaseUrl ?? "").Trim(), UriKind.Absolute, out var cove) || cove.Scheme is not ("http" or "https"))
                        return Problem("Enter the address the AI computer reaches Cove at, such as http://192.168.1.20:5073.");
                    mediaBase = $"{cove.GetLeftPart(UriPartial.Authority)}{RouteBase}/media/{token}";
                }
                await Cloud.UpdateAsync(s => s.MediaRoots = roots, ct);
                return Results.Json(new { serverBaseUrl, mappings = MediaPaths.BuildMappings(roots, mediaBase) }, Json);
            }))
            .RequireCovePermission(admin);

        endpoints.MapPut(RouteBase + "/aicore/previous", (PreviousSettingsRequest body, CancellationToken ct) => Guard(async () =>
            {
                await Cloud.UpdateAsync(s => s.PreviousAiCoreSettings ??= body.Settings, ct);
                return Results.NoContent();
            }))
            .RequireCovePermission(admin);

        endpoints.MapGet(RouteBase + "/aicore/previous", async () =>
                Results.Json(new { settings = await Cloud.ReadAsync(s => s.PreviousAiCoreSettings) }, Json))
            .RequireCovePermission(admin);

        endpoints.MapDelete(RouteBase + "/aicore/previous", (CancellationToken ct) => Guard(async () =>
            {
                await Cloud.UpdateAsync(s => s.PreviousAiCoreSettings = null, ct);
                return Results.NoContent();
            }))
            .RequireCovePermission(admin);

        // ── Media for the AI server ─────────────────────────────────
        // The AI server sends no Cove credentials, so this is open to anyone with the URL's token.
        // It serves only files Cove has in its library, under the library folders it was set up with.
        endpoints.MapMethods(RouteBase + "/media/{token}/{index:int}/{**rest}", ["GET", "HEAD"],
                async (string token, int index, string? rest, HttpRequest request, DbContext db, CancellationToken ct) =>
                {
                    var cloud = _cloud;
                    if (cloud is null)
                        return Results.StatusCode(StatusCodes.Status503ServiceUnavailable);
                    var (expected, roots) = await cloud.ReadAsync(s => (s.MediaToken, s.MediaRoots.ToList()));
                    if (!TokensMatch(token, expected))
                        return Results.NotFound();
                    var path = MediaPaths.Resolve(roots, index, rest, request.QueryString.Value);
                    if (path is null)
                        return Results.NotFound();
                    var stored = await FindLibraryFileAsync(db, path, ct);
                    if (stored is null || !File.Exists(stored))
                        return Results.NotFound();
                    cloud.NoteActivity();
                    if (!ContentTypes.TryGetContentType(stored, out var contentType))
                        contentType = "application/octet-stream";
                    return Results.File(Path.GetFullPath(stored), contentType, enableRangeProcessing: true);
                })
            .AllowCoveAnonymous()
            .WithName("AiServerSetupMedia");
    }

    private static async Task<string?> FindLibraryFileAsync(DbContext db, string path, CancellationToken ct)
    {
        var files = db.Set<BaseFileEntity>().AsNoTracking();
        var exact = await files.Where(f => f.Path == path).Select(f => f.Path).FirstOrDefaultAsync(ct);
        if (exact is not null || !OperatingSystem.IsWindows())
            return exact;
        // Windows paths ignore case, and a drive letter may be stored in either case.
        var lower = path.ToLowerInvariant();
        return await files.Where(f => f.Path.ToLower() == lower).Select(f => f.Path).FirstOrDefaultAsync(ct);
    }

    private static bool TokensMatch(string given, string expected)
        => !string.IsNullOrEmpty(expected)
            && CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(given), Encoding.UTF8.GetBytes(expected));

    private static readonly string[] ModelExtensions = [".zip", ".lic", ".pt", ".pt2", ".enc", ".yaml", ".yml", ".json"];

    public static string? SafeModelFileName(string? name)
    {
        var file = Path.GetFileName((name ?? "").Replace('\\', '/').Split('/').Last()).Trim();
        if (file.Length is 0 or > 160 || file.StartsWith('.') || file.Any(c => c < 32 || "<>:\"|?*'`$".Contains(c)))
            return null;
        return ModelExtensions.Any(ext => file.EndsWith(ext, StringComparison.OrdinalIgnoreCase)) ? file : null;
    }

    private async Task<object> BuildStateAsync()
    {
        var cloud = Cloud;
        var snapshot = await cloud.ReadAsync(s => new
        {
            s.VastApiKey,
            s.Settings,
            s.Instance,
            HasPrevious = s.PreviousAiCoreSettings is not null,
            s.MediaRoots,
        });
        object? instance = null;
        if (snapshot.Instance is { } i)
        {
            var hours = i.EarlierHours + (i.RunningSince is { } since ? (DateTimeOffset.UtcNow - since).TotalHours : 0);
            instance = new
            {
                i.Id,
                i.GpuName,
                i.GpuRamGb,
                i.PricePerHour,
                i.Location,
                i.CreatedAt,
                i.Phase,
                i.Message,
                i.LocalPort,
                i.RemotePort,
                i.Installed,
                running = i.RunningSince is not null,
                hoursBilled = Math.Round(hours, 3),
                gpuCostSoFar = Math.Round(hours * i.PricePerHour, 2),
                connected = cloud.Connected,
                serverBaseUrl = $"http://127.0.0.1:{i.LocalPort}",
            };
        }
        Directory.CreateDirectory(cloud.ModelsDirectory);
        var models = Directory.GetFiles(cloud.ModelsDirectory)
            .Where(f => !f.EndsWith(".uploading", StringComparison.Ordinal))
            .Select(f => new FileInfo(f))
            .OrderBy(f => f.Name)
            .Select(f => new { name = f.Name, size = f.Length });
        var key = snapshot.VastApiKey;
        return new
        {
            platform = OperatingSystem.IsWindows() ? "windows" : OperatingSystem.IsMacOS() ? "macos" : "linux",
            inContainer = Environment.GetEnvironmentVariable("DOTNET_RUNNING_IN_CONTAINER") == "true",
            covePort = CovePort(),
            libraryRoots = LibraryRoots(),
            mediaRoots = snapshot.MediaRoots,
            vast = new
            {
                hasKey = !string.IsNullOrEmpty(key),
                keyHint = string.IsNullOrEmpty(key) ? null : "…" + key[^Math.Min(4, key.Length)..],
                settings = snapshot.Settings,
                instance,
                busy = cloud.Busy,
                log = cloud.LogLines().TakeLast(250),
            },
            models,
            hasPreviousAiCore = snapshot.HasPrevious,
        };
    }

    /// <summary>Asks an AI server for its models, from Cove's side (which is where AI Core calls it from).</summary>
    public static async Task<object> CheckServerAsync(string? url, CancellationToken ct)
    {
        if (!Uri.TryCreate((url ?? "").Trim(), UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https"))
            return new { reachable = false, detail = "Enter an address like http://127.0.0.1:8000." };
        var baseUrl = uri.GetLeftPart(UriPartial.Path).TrimEnd('/');
        try
        {
            using var response = await Http.GetAsync(baseUrl + "/v4/models/catalog", ct);
            var text = await response.Content.ReadAsStringAsync(ct);
            if (!response.IsSuccessStatusCode)
                return new { reachable = false, detail = $"The server answered {(int)response.StatusCode}. {Truncate(text, 300)}" };
            var models = new List<object>();
            try
            {
                using var doc = JsonDocument.Parse(text);
                if (doc.RootElement.TryGetProperty("models", out var list) && list.ValueKind == JsonValueKind.Array)
                {
                    foreach (var model in list.EnumerateArray())
                    {
                        models.Add(new
                        {
                            name = Prop(model, "name") ?? Prop(model, "config_name") ?? Prop(model, "configName") ?? "model",
                            loaded = Bool(model, "loaded"),
                            active = Bool(model, "active"),
                        });
                    }
                }
            }
            catch (JsonException)
            {
                return new { reachable = false, detail = "Something answers there, but it is not the AI server." };
            }
            return new { reachable = true, models };
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            return new { reachable = false, detail = $"Cove could not reach {baseUrl}: {ex.Message}" };
        }
    }

    private static string? Prop(JsonElement e, string name)
        => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    private static bool Bool(JsonElement e, string name)
        => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.True;

    private static string Truncate(string text, int max) => text.Length <= max ? text : text[..max] + "…";

    private static IResult Problem(string message) => Results.Json(new { error = message }, Json, statusCode: 400);

    private static async Task<IResult> Guard(Func<Task<IResult>> action)
    {
        try
        {
            return await action();
        }
        catch (VastApiException ex)
        {
            return Results.Json(new { error = ex.Message }, Json, statusCode: ex.Status is 401 or 403 ? 400 : 502);
        }
        catch (InvalidOperationException ex)
        {
            return Problem(ex.Message);
        }
        catch (IOException ex)
        {
            return Results.Json(new { error = ex.Message }, Json, statusCode: 500);
        }
    }
}
