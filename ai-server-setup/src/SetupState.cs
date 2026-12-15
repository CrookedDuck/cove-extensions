namespace AiServerSetup;

public static class Phases
{
    public const string Renting = "renting";
    public const string Booting = "booting";
    public const string Connecting = "connecting";
    public const string Installing = "installing";
    public const string Ready = "ready";
    public const string Reconnecting = "reconnecting";
    public const string Stopping = "stopping";
    public const string Stopped = "stopped";
    public const string Starting = "starting";
    public const string Failed = "failed";
}

public sealed class CloudSettings
{
    public const string DefaultImage = "vastai/base-image:cuda-13.2.1-auto";

    /// <summary>Minutes without AI work after which the machine is stopped; 0 never stops it.</summary>
    public int IdleMinutes { get; set; } = 20;

    /// <summary>"stop" keeps the disk (a few cents a day) so the next start skips the install; "destroy" removes it.</summary>
    public string IdleAction { get; set; } = "stop";

    public string Image { get; set; } = DefaultImage;
    public int DiskGb { get; set; } = 40;

    /// <summary>A release tag of nsfw_ai_model_server, "latest" or "main".</summary>
    public string ServerVersion { get; set; } = "latest";

    public CloudSettings Normalize()
    {
        IdleMinutes = Math.Clamp(IdleMinutes, 0, 24 * 60);
        IdleAction = IdleAction == "destroy" ? "destroy" : "stop";
        Image = string.IsNullOrWhiteSpace(Image) ? DefaultImage : Image.Trim();
        DiskGb = Math.Clamp(DiskGb, 30, 500);
        ServerVersion = string.IsNullOrWhiteSpace(ServerVersion) ? "latest" : ServerVersion.Trim();
        if (!System.Text.RegularExpressions.Regex.IsMatch(ServerVersion, "^[A-Za-z0-9._-]{1,40}$"))
            ServerVersion = "latest";
        return this;
    }
}

public sealed class CloudInstance
{
    public long Id { get; set; }
    public long OfferId { get; set; }
    public string GpuName { get; set; } = "";
    public double GpuRamGb { get; set; }
    public double PricePerHour { get; set; }
    public string Location { get; set; } = "";
    public DateTimeOffset CreatedAt { get; set; }

    /// <summary>When the machine last started running, for the cost so far of this run.</summary>
    public DateTimeOffset? RunningSince { get; set; }

    /// <summary>Hours billed before <see cref="RunningSince"/> (earlier runs of the same rental).</summary>
    public double EarlierHours { get; set; }

    public string Phase { get; set; } = Phases.Renting;
    public string? Message { get; set; }
    public string? SshHost { get; set; }
    public int? SshPort { get; set; }
    public string? HostKey { get; set; }

    /// <summary>Port on Cove's computer that leads to the AI server (AI Core's server URL).</summary>
    public int LocalPort { get; set; }

    /// <summary>Port on the rented machine that leads back to Cove (the media URLs).</summary>
    public int RemotePort { get; set; }

    public bool Installed { get; set; }
}

public sealed class SetupState
{
    public string? VastApiKey { get; set; }
    public CloudSettings Settings { get; set; } = new();
    public CloudInstance? Instance { get; set; }

    /// <summary>Secret part of the media URLs. Anyone who has it can read the library's files.</summary>
    public string MediaToken { get; set; } = "";

    /// <summary>The library folders the media URLs number, as they were when mappings were last made.</summary>
    public List<string> MediaRoots { get; set; } = [];

    /// <summary>AI Core's settings before this extension first changed them, to put them back.</summary>
    public string? PreviousAiCoreSettings { get; set; }
}
