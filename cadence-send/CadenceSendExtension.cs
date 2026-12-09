using Cove.Plugins;
using Cove.Sdk;

namespace CadenceSend;

/// <summary>
/// Send to Cadence: a button on a video's page and on selected videos that
/// hands the videos to Cadence Studio. The work happens in the browser
/// (assets/cadence-send.mjs): Cadence runs on the computer where Cove is
/// opened, usually at http://127.0.0.1:8765, which the Cove server itself
/// often cannot reach. Identity and the bundle path come from extension.json.
/// </summary>
public sealed class CadenceSendExtension : CoveExtensionBase
{
    private static readonly string[] Videos = ["video"];
    private const string SettingsTab = "cadence-send";

    public override UIManifest GetUIManifest() => ManifestBuilder()
        .AddAction("send-to-cadence", "Send to Cadence", "toolbar", Videos,
            icon: "send", handlerName: "sendToCadence", order: 50, suppressSuccessAlert: false)
        .AddAction("send-selected-to-cadence", "Send to Cadence", "bulk", Videos,
            icon: "send", handlerName: "sendToCadence", order: 50, suppressSuccessAlert: false)
        // Its own entry under Settings → Extensions (route /settings/cadence-send).
        .AddSettingsTab(SettingsTab, "Send to Cadence", icon: "upload",
            description: "Cadence's address as your browser reaches it, with a connection test.")
        .AddSettingsSection(SettingsTab, "Send to Cadence", "CadenceSettings", id: "cadence-address")
        .Build();
}
