using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using Cove.Plugins;
using Microsoft.Extensions.Logging;
using Renci.SshNet;
using Renci.SshNet.Common;

namespace AiServerSetup;

/// <summary>
/// Runs the rented vast.ai machine for Cove: rents it, waits for it to boot, logs in over SSH,
/// installs and starts the AI server, and keeps one SSH connection open that carries two tunnels:
/// <list type="bullet">
/// <item>Cove's computer, <c>127.0.0.1:LocalPort</c> → the AI server on the machine (AI Core's server URL).
/// The AI server has no password, so it is never exposed on the internet.</item>
/// <item>The machine, <c>127.0.0.1:RemotePort</c> → Cove, so the AI server can read the videos through
/// this extension's media endpoint. Cove does not need to be reachable from the internet.</item>
/// </list>
/// It also stops the machine when the AI server has had nothing to do for a while.
/// </summary>
public sealed class CloudServer : IAsyncDisposable
{
    public const string RemoteRoot = "/opt/cove-ai";
    public const int AiServerPort = 8000;
    private const string StoreKey = "state";
    private const int MaxLogLines = 600;

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    // No automatic redirects: VastClient follows them itself so the API key goes along.
    private static readonly HttpClient Http = new(new SocketsHttpHandler { AllowAutoRedirect = false }) { Timeout = TimeSpan.FromSeconds(60) };

    private readonly IExtensionStore _store;
    private readonly string _dataDirectory;
    private readonly Func<int> _covePort;
    private readonly ILogger? _logger;
    private readonly SemaphoreSlim _stateLock = new(1, 1);
    private readonly SemaphoreSlim _operationLock = new(1, 1);
    private readonly object _logLock = new();
    private readonly LinkedList<string> _log = new();
    private SetupState _state = new();
    private CancellationTokenSource _work = new();
    private Task _workTask = Task.CompletedTask;
    private SshClient? _ssh;
    private ForwardedPortLocal? _toServer;
    private ForwardedPortRemote? _toCove;
    private Task? _monitor;
    private CancellationTokenSource _monitorStop = new();
    private DateTimeOffset _lastActivity = DateTimeOffset.UtcNow;

    public CloudServer(IExtensionStore store, string dataDirectory, Func<int> covePort, ILogger? logger)
    {
        _store = store;
        _dataDirectory = dataDirectory;
        _covePort = covePort;
        _logger = logger;
    }

    public string ModelsDirectory => Path.Combine(_dataDirectory, "models");

    /// <summary>Set by the media endpoint: the AI server read a file, so it is busy.</summary>
    public void NoteActivity() => _lastActivity = DateTimeOffset.UtcNow;

    // ── State ───────────────────────────────────────────────────────

    public async Task LoadAsync(CancellationToken ct)
    {
        var json = await _store.GetAsync(StoreKey, ct);
        if (!string.IsNullOrWhiteSpace(json))
        {
            try
            {
                _state = JsonSerializer.Deserialize<SetupState>(json, Json) ?? new SetupState();
            }
            catch (JsonException ex)
            {
                _logger?.LogWarning(ex, "AI Server Setup: could not read the saved state; starting fresh.");
                _state = new SetupState();
            }
        }
        _state.Settings = (_state.Settings ?? new CloudSettings()).Normalize();
        if (string.IsNullOrEmpty(_state.MediaToken))
        {
            _state.MediaToken = NewToken();
            await SaveAsync(ct);
        }

        // Cove restarted while a machine was in use: connect to it again.
        if (_state.Instance is { } instance && instance.Phase is not (Phases.Stopped or Phases.Failed) && HasKey)
        {
            Log($"Cove started; connecting to the rented machine {instance.Id} again.");
            await UpdateInstanceAsync(i => { i.Phase = Phases.Reconnecting; i.Message = "Connecting again after Cove restarted"; }, CancellationToken.None);
            StartWork(token => ProvisionAsync(waitForBoot: true, token));
        }
    }

    public async Task<T> ReadAsync<T>(Func<SetupState, T> read)
    {
        await _stateLock.WaitAsync();
        try
        {
            return read(_state);
        }
        finally
        {
            _stateLock.Release();
        }
    }

    public async Task UpdateAsync(Action<SetupState> change, CancellationToken ct)
    {
        await _stateLock.WaitAsync(ct);
        try
        {
            change(_state);
            await SaveCoreAsync(ct);
        }
        finally
        {
            _stateLock.Release();
        }
    }

    private Task UpdateInstanceAsync(Action<CloudInstance> change, CancellationToken ct)
        => UpdateAsync(state => { if (state.Instance is { } instance) change(instance); }, ct);

    private async Task SaveAsync(CancellationToken ct)
    {
        await _stateLock.WaitAsync(ct);
        try
        {
            await SaveCoreAsync(ct);
        }
        finally
        {
            _stateLock.Release();
        }
    }

    private Task SaveCoreAsync(CancellationToken ct)
        => _store.SetAsync(StoreKey, JsonSerializer.Serialize(_state, Json), ct);

    private bool HasKey => !string.IsNullOrWhiteSpace(_state.VastApiKey);

    public VastClient Vast()
    {
        var key = _state.VastApiKey;
        if (string.IsNullOrWhiteSpace(key))
            throw new InvalidOperationException("Enter your vast.ai API key first.");
        return new VastClient(Http, key);
    }

    public static VastClient VastWith(string key) => new(Http, key);

    public IReadOnlyList<string> LogLines()
    {
        lock (_logLock)
            return _log.ToList();
    }

    public bool Busy => !_workTask.IsCompleted;

    public bool Connected => _ssh?.IsConnected == true && _toServer?.IsStarted == true;

    private void Log(string line)
    {
        var stamped = $"{DateTimeOffset.Now:HH:mm:ss}  {line}";
        lock (_logLock)
        {
            _log.AddLast(stamped);
            while (_log.Count > MaxLogLines)
                _log.RemoveFirst();
        }
        _logger?.LogInformation("AI Server Setup: {Line}", line);
    }

    // ── Operations ──────────────────────────────────────────────────

    public async Task<CloudInstance> RentAsync(VastOffer offer, CancellationToken ct)
    {
        await _operationLock.WaitAsync(ct);
        try
        {
            if (_state.Instance is { } existing)
                throw new InvalidOperationException($"Machine {existing.Id} is still rented. Destroy it before renting another.");
            var settings = _state.Settings;
            Log($"Renting {offer.GpuName} ({offer.GpuRamGb:0} GB) for ${offer.PricePerHour:0.000}/hour in {offer.Location}.");
            var id = await Vast().CreateInstanceAsync(offer.Id, settings.Image, settings.DiskGb, "Cove AI server", ct);
            Log($"vast.ai created instance {id}.");
            var instance = new CloudInstance
            {
                Id = id,
                OfferId = offer.Id,
                GpuName = offer.GpuName,
                GpuRamGb = offer.GpuRamGb,
                PricePerHour = offer.PricePerHour,
                Location = offer.Location,
                CreatedAt = DateTimeOffset.UtcNow,
                RunningSince = DateTimeOffset.UtcNow,
                Phase = Phases.Booting,
                Message = "Waiting for the machine to start",
                LocalPort = FreeLocalPort(),
                RemotePort = Random.Shared.Next(20000, 60000),
            };
            await UpdateAsync(state => state.Instance = instance, ct);
            StartWork(token => ProvisionAsync(waitForBoot: true, token));
            return instance;
        }
        finally
        {
            _operationLock.Release();
        }
    }

    /// <summary>Connects again (and reinstalls what is missing) without renting anything.</summary>
    public async Task ReconnectAsync(CancellationToken ct)
    {
        await _operationLock.WaitAsync(ct);
        try
        {
            RequireInstance();
            await UpdateInstanceAsync(i => { i.Phase = Phases.Reconnecting; i.Message = "Connecting again"; }, ct);
            StartWork(token => ProvisionAsync(waitForBoot: true, token));
        }
        finally
        {
            _operationLock.Release();
        }
    }

    public async Task StopAsync(string reason, CancellationToken ct)
    {
        await _operationLock.WaitAsync(ct);
        try
        {
            var instance = RequireInstance();
            await CancelWorkAsync();
            await UpdateInstanceAsync(i => { i.Phase = Phases.Stopping; i.Message = reason; }, ct);
            Log($"Stopping machine {instance.Id}: {reason}");
            await DisconnectAsync();
            await Vast().SetStateAsync(instance.Id, "stopped", ct);
            await UpdateInstanceAsync(i =>
            {
                if (i.RunningSince is { } since)
                    i.EarlierHours += (DateTimeOffset.UtcNow - since).TotalHours;
                i.RunningSince = null;
                i.Phase = Phases.Stopped;
                i.Message = "Stopped. Its disk is kept (billed at the storage rate) so starting again skips the install.";
            }, ct);
            Log("The machine is stopped. GPU billing has ended; storage is still billed until you destroy it.");
        }
        finally
        {
            _operationLock.Release();
        }
    }

    public async Task StartAsync(CancellationToken ct)
    {
        await _operationLock.WaitAsync(ct);
        try
        {
            var instance = RequireInstance();
            Log($"Starting machine {instance.Id} again.");
            await Vast().SetStateAsync(instance.Id, "running", ct);
            await UpdateInstanceAsync(i =>
            {
                i.RunningSince = DateTimeOffset.UtcNow;
                i.Phase = Phases.Starting;
                i.Message = "Waiting for the machine to start";
            }, ct);
            StartWork(token => ProvisionAsync(waitForBoot: true, token));
        }
        finally
        {
            _operationLock.Release();
        }
    }

    public async Task DestroyAsync(string reason, CancellationToken ct)
    {
        await _operationLock.WaitAsync(ct);
        try
        {
            var instance = RequireInstance();
            await CancelWorkAsync();
            Log($"Destroying machine {instance.Id}: {reason}");
            await DisconnectAsync();
            await Vast().DestroyAsync(instance.Id, ct);
            await UpdateAsync(state => state.Instance = null, ct);
            Log("The machine is destroyed. Billing has ended.");
        }
        finally
        {
            _operationLock.Release();
        }
    }

    /// <summary>Forgets a machine that vast.ai no longer has, without calling vast.ai.</summary>
    public async Task ForgetAsync(CancellationToken ct)
    {
        await CancelWorkAsync();
        await DisconnectAsync();
        await UpdateAsync(state => state.Instance = null, ct);
    }

    private CloudInstance RequireInstance()
        => _state.Instance ?? throw new InvalidOperationException("No machine is rented.");

    private void StartWork(Func<CancellationToken, Task> work)
    {
        _work.Cancel();
        _work = new CancellationTokenSource();
        var token = _work.Token;
        var previous = _workTask;
        _workTask = Task.Run(async () =>
        {
            try
            {
                await previous;
            }
            catch
            {
                // The earlier run already reported its own failure.
            }
            try
            {
                await work(token);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
            }
            catch (Exception ex)
            {
                Log($"Failed: {ex.Message}");
                await UpdateInstanceAsync(i => { i.Phase = Phases.Failed; i.Message = ex.Message; }, CancellationToken.None);
            }
        });
    }

    private async Task CancelWorkAsync()
    {
        _work.Cancel();
        try
        {
            await _workTask.WaitAsync(TimeSpan.FromSeconds(20));
        }
        catch
        {
            // Cancelled or failed: either way it has stopped.
        }
    }

    // ── Provisioning ────────────────────────────────────────────────

    private async Task ProvisionAsync(bool waitForBoot, CancellationToken ct)
    {
        var instance = RequireInstance();
        var key = SshKey.LoadOrCreate(Path.Combine(_dataDirectory, "ssh"));
        var vast = Vast();

        // vast.ai puts the key on the machine; trying again is harmless.
        await TryAttachKeyAsync(vast, instance.Id, key, ct);

        if (waitForBoot)
            await WaitForRunningAsync(vast, instance.Id, ct);

        instance = RequireInstance();
        await UpdateInstanceAsync(i => { i.Phase = Phases.Connecting; i.Message = $"Logging in to {i.SshHost}:{i.SshPort}"; }, ct);
        await ConnectWithRetriesAsync(vast, key, ct);

        await UpdateInstanceAsync(i => { i.Phase = Phases.Installing; i.Message = "Uploading the setup files"; }, ct);
        await UploadFilesAsync(ct);
        await RunSetupAsync(ct);

        StartTunnels();
        await UpdateInstanceAsync(i =>
        {
            i.Installed = true;
            i.Phase = Phases.Ready;
            i.Message = $"AI server ready at http://127.0.0.1:{i.LocalPort}";
        }, ct);
        _lastActivity = DateTimeOffset.UtcNow;
        Log($"Ready. AI Core can use http://127.0.0.1:{RequireInstance().LocalPort}.");
        StartMonitor();
    }

    private async Task TryAttachKeyAsync(VastClient vast, long id, SshKey key, CancellationToken ct)
    {
        try
        {
            await vast.AttachSshKeyAsync(id, key.PublicKey, ct);
        }
        catch (VastApiException ex)
        {
            Log($"Adding the SSH key did not work yet ({ex.Message}); trying again once the machine runs.");
        }
    }

    private async Task WaitForRunningAsync(VastClient vast, long id, CancellationToken ct)
    {
        var deadline = DateTimeOffset.UtcNow.AddMinutes(20);
        string? lastStatus = null;
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            var info = await vast.GetInstanceAsync(id, ct)
                ?? throw new InvalidOperationException($"vast.ai no longer has machine {id}. It may have been destroyed on vast.ai's site.");
            var status = $"{info.ActualStatus ?? "starting"}{(string.IsNullOrWhiteSpace(info.StatusMessage) ? "" : ": " + info.StatusMessage.Trim())}";
            if (status != lastStatus)
            {
                Log($"vast.ai: {status}");
                lastStatus = status;
                await UpdateInstanceAsync(i => i.Message = Trim(status, 160), ct);
            }
            if (info.ActualStatus == "running" && info.SshHost is not null && info.SshPort is not null)
            {
                await UpdateInstanceAsync(i =>
                {
                    if (i.SshHost != info.SshHost || i.SshPort != info.SshPort)
                        i.HostKey = null;
                    i.SshHost = info.SshHost;
                    i.SshPort = info.SshPort;
                    if (info.PricePerHour is { } price && price > 0)
                        i.PricePerHour = price;
                }, ct);
                return;
            }
            if (info.ActualStatus is "exited" or "offline" && info.IntendedStatus is "running" && DateTimeOffset.UtcNow > deadline.AddMinutes(-15))
                throw new InvalidOperationException($"The machine did not start ({status}). Destroy it and rent another one.");
            if (DateTimeOffset.UtcNow > deadline)
                throw new InvalidOperationException("The machine did not start within 20 minutes. Destroy it and rent another one.");
            await Task.Delay(TimeSpan.FromSeconds(5), ct);
        }
    }

    private async Task ConnectWithRetriesAsync(VastClient vast, SshKey key, CancellationToken ct)
    {
        await DisconnectAsync();
        var deadline = DateTimeOffset.UtcNow.AddMinutes(6);
        var attempt = 0;
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            attempt++;
            try
            {
                _ssh = await ConnectAsync(key, ct);
                Log($"Logged in to {RequireInstance().SshHost}:{RequireInstance().SshPort}.");
                return;
            }
            catch (Exception ex) when (ex is SshException or SocketException or IOException or TimeoutException && DateTimeOffset.UtcNow < deadline)
            {
                if (attempt == 1 || attempt % 4 == 0)
                    Log($"Login not possible yet ({ex.Message}); trying again.");
                if (ex is SshAuthenticationException)
                    await TryAttachKeyAsync(vast, RequireInstance().Id, key, ct);
                await Task.Delay(TimeSpan.FromSeconds(10), ct);
            }
        }
    }

    private async Task<SshClient> ConnectAsync(SshKey key, CancellationToken ct)
    {
        var instance = RequireInstance();
        using var keyStream = new MemoryStream(Encoding.ASCII.GetBytes(key.PrivateKeyPem));
        var keyFile = new PrivateKeyFile(keyStream);
        var info = new ConnectionInfo(instance.SshHost!, instance.SshPort!.Value, "root", new PrivateKeyAuthenticationMethod("root", keyFile))
        {
            Timeout = TimeSpan.FromSeconds(30),
        };
        var client = new SshClient(info) { KeepAliveInterval = TimeSpan.FromSeconds(20) };
        string? seen = null;
        var expected = instance.HostKey;
        client.HostKeyReceived += (_, e) =>
        {
            seen = e.FingerPrintSHA256;
            // The first login to a machine trusts its key; later logins must see the same one.
            e.CanTrust = expected is null || expected == seen;
        };
        try
        {
            await client.ConnectAsync(ct);
        }
        catch
        {
            client.Dispose();
            if (expected is not null && seen is not null && expected != seen)
                throw new InvalidOperationException("The machine's SSH host key changed since the first login, so Cove did not log in. If you rebuilt the machine on vast.ai, destroy it here and rent a new one.");
            throw;
        }
        if (expected is null && seen is not null)
            await UpdateInstanceAsync(i => i.HostKey = seen, ct);
        client.ErrorOccurred += (_, e) => Log($"SSH connection error: {e.Exception.Message}");
        return client;
    }

    private async Task UploadFilesAsync(CancellationToken ct)
    {
        var instance = RequireInstance();
        using var keyStream = new MemoryStream(Encoding.ASCII.GetBytes(SshKey.LoadOrCreate(Path.Combine(_dataDirectory, "ssh")).PrivateKeyPem));
        var info = new ConnectionInfo(instance.SshHost!, instance.SshPort!.Value, "root", new PrivateKeyAuthenticationMethod("root", new PrivateKeyFile(keyStream)))
        {
            Timeout = TimeSpan.FromSeconds(30),
        };
        using var sftp = new SftpClient(info);
        var expected = instance.HostKey;
        sftp.HostKeyReceived += (_, e) => e.CanTrust = expected is null || expected == e.FingerPrintSHA256;
        await sftp.ConnectAsync(ct);

        RunChecked($"mkdir -p {RemoteRoot}/uploads");
        foreach (var name in RemoteScripts.Names)
        {
            using var stream = RemoteScripts.Open(name);
            await sftp.UploadFileAsync(stream, $"{RemoteRoot}/{name}", ct);
        }

        Directory.CreateDirectory(ModelsDirectory);
        var models = Directory.GetFiles(ModelsDirectory).Select(path => new FileInfo(path)).OrderBy(f => f.Name).ToList();
        if (models.Count == 0)
            Log("No model files were added under Model files, so the AI server starts without models.");
        foreach (var model in models)
        {
            var remote = $"{RemoteRoot}/uploads/{model.Name}";
            if (await sftp.ExistsAsync(remote, ct) && (await sftp.GetAsync(remote, ct)).Length == model.Length)
                continue;
            Log($"Uploading {model.Name} ({model.Length / 1_048_576.0:0} MB).");
            await UpdateInstanceAsync(i => i.Message = $"Uploading {model.Name}", ct);
            await using var file = model.OpenRead();
            var lastReport = DateTimeOffset.UtcNow;
            var progress = new Progress<UploadFileProgressReport>(report =>
            {
                if (DateTimeOffset.UtcNow - lastReport < TimeSpan.FromSeconds(3))
                    return;
                lastReport = DateTimeOffset.UtcNow;
                var percent = model.Length == 0 ? 100 : (double)report.TotalBytesUploaded * 100.0 / model.Length;
                _ = UpdateInstanceAsync(i => i.Message = $"Uploading {model.Name}: {percent:0}%", CancellationToken.None);
            });
            await sftp.UploadFileAsync(file, remote + ".part", progress, ct);
            RunChecked($"mv -f {Quote(remote + ".part")} {Quote(remote)}");
        }

        // Model files removed in Cove are removed from the machine's upload folder too (installed copies stay).
        var keep = models.Select(m => m.Name).ToHashSet();
        await foreach (var entry in sftp.ListDirectoryAsync($"{RemoteRoot}/uploads", ct))
        {
            if (entry.IsRegularFile && !entry.Name.StartsWith('.') && !keep.Contains(entry.Name))
                await sftp.DeleteFileAsync(entry.FullName, ct);
        }
    }

    private async Task RunSetupAsync(CancellationToken ct)
    {
        var settings = _state.Settings;
        // The machine stops itself when Cove has been gone a little longer than Cove's own idle limit.
        var boxIdle = settings.IdleMinutes == 0 ? 0 : settings.IdleMinutes + 10;
        var command = $"SERVER_VERSION={Quote(settings.ServerVersion)} SERVER_PORT={AiServerPort} IDLE_MINUTES={boxIdle} IDLE_ACTION={settings.IdleAction} bash {RemoteRoot}/setup.sh";
        Log("Running the setup on the machine.");
        using var cmd = _ssh!.CreateCommand(command);
        cmd.CommandTimeout = TimeSpan.FromMinutes(45);
        var run = cmd.ExecuteAsync(ct);
        using (var reader = new StreamReader(cmd.OutputStream, Encoding.UTF8))
        {
            string? line;
            while ((line = await reader.ReadLineAsync(ct)) is not null)
            {
                if (line.StartsWith("##step ", StringComparison.Ordinal))
                {
                    var step = line[7..].Trim();
                    Log("▸ " + step);
                    await UpdateInstanceAsync(i => i.Message = step, ct);
                }
                else if (line.Length > 0)
                {
                    Log("  " + Trim(line, 400));
                }
            }
        }
        await run;
        if (cmd.ExitStatus is not 0)
            throw new InvalidOperationException($"The setup on the machine stopped with exit code {cmd.ExitStatus}. The log shows why.");
    }

    private string RunChecked(string command)
    {
        using var cmd = _ssh!.CreateCommand(command);
        cmd.CommandTimeout = TimeSpan.FromMinutes(2);
        var result = cmd.Execute();
        if (cmd.ExitStatus is not 0)
            throw new InvalidOperationException($"'{command}' failed on the machine: {Trim(cmd.Error, 300)}");
        return result;
    }

    /// <summary>The last lines of the AI server's own log on the machine.</summary>
    public string ServerLogTail(int lines)
    {
        if (_ssh?.IsConnected != true)
            throw new InvalidOperationException("Cove is not connected to the machine.");
        using var cmd = _ssh.CreateCommand($"tail -n {Math.Clamp(lines, 10, 2000)} {RemoteRoot}/server.log 2>/dev/null; tail -n 20 {RemoteRoot}/watchdog.log 2>/dev/null");
        cmd.CommandTimeout = TimeSpan.FromSeconds(30);
        return cmd.Execute();
    }

    private void StartTunnels()
    {
        var instance = RequireInstance();
        RemoveTunnels();
        var localPort = instance.LocalPort;
        if (!PortIsFree(localPort))
        {
            localPort = FreeLocalPort();
            Log($"Port {instance.LocalPort} on this computer is taken; using {localPort}. Point AI Core at the new address.");
            _ = UpdateInstanceAsync(i => i.LocalPort = localPort, CancellationToken.None);
        }
        _toServer = new ForwardedPortLocal("127.0.0.1", (uint)localPort, "127.0.0.1", AiServerPort);
        _ssh!.AddForwardedPort(_toServer);
        _toServer.Exception += (_, e) => Log($"Tunnel to the AI server: {e.Exception.Message}");
        _toServer.Start();

        var covePort = _covePort();
        _toCove = new ForwardedPortRemote(IPAddress.Loopback, (uint)instance.RemotePort, IPAddress.Loopback, (uint)covePort);
        _ssh.AddForwardedPort(_toCove);
        _toCove.Exception += (_, e) => Log($"Tunnel back to Cove: {e.Exception.Message}");
        _toCove.Start();
        Log($"Tunnels open: this computer's port {localPort} → AI server; the machine's port {instance.RemotePort} → Cove (port {covePort}).");
    }

    private void RemoveTunnels()
    {
        foreach (var port in new ForwardedPort?[] { _toServer, _toCove })
        {
            if (port is null)
                continue;
            try
            {
                if (port.IsStarted)
                    port.Stop();
                _ssh?.RemoveForwardedPort(port);
            }
            catch
            {
                // The connection is already gone.
            }
            port.Dispose();
        }
        _toServer = null;
        _toCove = null;
    }

    private async Task DisconnectAsync()
    {
        _monitorStop.Cancel();
        if (_monitor is { } monitor)
        {
            try
            {
                await monitor.WaitAsync(TimeSpan.FromSeconds(10));
            }
            catch
            {
                // Stopped.
            }
        }
        _monitor = null;
        RemoveTunnels();
        if (_ssh is { } ssh)
        {
            try
            {
                ssh.Disconnect();
            }
            catch
            {
                // Already disconnected.
            }
            ssh.Dispose();
        }
        _ssh = null;
    }

    // ── While ready: keep the connection, stop when idle ────────────

    private void StartMonitor()
    {
        _monitorStop = new CancellationTokenSource();
        var token = _monitorStop.Token;
        _monitor = Task.Run(() => MonitorAsync(token));
    }

    private async Task MonitorAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                await Task.Delay(TimeSpan.FromSeconds(30), ct);
                if (_ssh?.IsConnected != true)
                {
                    Log("The connection to the machine dropped; connecting again.");
                    await UpdateInstanceAsync(i => { i.Phase = Phases.Reconnecting; i.Message = "Connection dropped; connecting again"; }, ct);
                    _ = Task.Run(() => ReconnectAsync(CancellationToken.None));
                    return;
                }
                if (await AiServerBusyAsync(ct))
                    _lastActivity = DateTimeOffset.UtcNow;

                var settings = _state.Settings;
                if (settings.IdleMinutes > 0 && DateTimeOffset.UtcNow - _lastActivity > TimeSpan.FromMinutes(settings.IdleMinutes))
                {
                    var reason = $"No AI work for {settings.IdleMinutes} minutes";
                    _ = Task.Run(async () =>
                    {
                        try
                        {
                            if (settings.IdleAction == "destroy")
                                await DestroyAsync(reason, CancellationToken.None);
                            else
                                await StopAsync(reason, CancellationToken.None);
                        }
                        catch (Exception ex)
                        {
                            Log($"Stopping the idle machine failed: {ex.Message}. Stop it on vast.ai's site to end billing.");
                        }
                    });
                    return;
                }
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (Exception ex)
            {
                Log($"Checking the machine failed: {ex.Message}");
            }
        }
    }

    /// <summary>
    /// Whether the AI server is working: it counts the requests it is answering in a header, and AI
    /// Core's analyze requests stay open for as long as an item takes. The check itself is one of them.
    /// </summary>
    private async Task<bool> AiServerBusyAsync(CancellationToken ct)
    {
        var instance = _state.Instance;
        if (instance is null)
            return false;
        try
        {
            using var response = await Http.GetAsync($"http://127.0.0.1:{instance.LocalPort}/v4/models/loaded", ct);
            return response.Headers.TryGetValues("X-Outstanding-Requests", out var values)
                && int.TryParse(values.FirstOrDefault(), out var outstanding) && outstanding > 1;
        }
        catch (HttpRequestException)
        {
            return false;
        }
    }

    public async ValueTask DisposeAsync()
    {
        _work.Cancel();
        await DisconnectAsync();
    }

    // ── Helpers ─────────────────────────────────────────────────────

    public static string NewToken()
    {
        var bytes = System.Security.Cryptography.RandomNumberGenerator.GetBytes(24);
        return Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
    }

    private static int FreeLocalPort()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }

    private static bool PortIsFree(int port)
    {
        try
        {
            var listener = new TcpListener(IPAddress.Loopback, port);
            listener.Start();
            listener.Stop();
            return true;
        }
        catch (SocketException)
        {
            return false;
        }
    }

    public static string Quote(string value) => "'" + value.Replace("'", "'\\''") + "'";

    private static string Trim(string? text, int max)
    {
        var t = (text ?? "").Trim();
        return t.Length <= max ? t : t[..max] + "…";
    }
}

/// <summary>The scripts the machine runs, embedded in the extension (see the remote/ folder).</summary>
public static class RemoteScripts
{
    public static readonly string[] Names = ["setup.sh", "install_models.py", "launch.py", "watchdog.py"];

    public static Stream Open(string name)
        => typeof(RemoteScripts).Assembly.GetManifestResourceStream("AiServerSetup.remote." + name)
            ?? throw new InvalidOperationException($"The extension is missing its {name}.");
}
