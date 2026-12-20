using Cove.Plugins;
using Microsoft.Extensions.DependencyInjection;

namespace Cove.SegmentCleanup;

public sealed class SegmentCleanupExtension : IExtension, IUIExtension
{
    public string Id => "io.github.crookedduck.segment-cleanup";
    public string Name => "Segment Cleanup";
    public string Version => "0.1.2";
    public string Description => "Preview and repair video segment timestamps.";
    public string Author => "CrookedDuck";
    public string Url => "https://github.com/CrookedDuck/cove-extensions";
    public string? IconUrl => null;

    public void ConfigureServices(IServiceCollection services, ExtensionContext context) { }

    private const string SettingsTab = "segment-cleanup";

    // Its own entry under Settings → Operations, beneath Maintenance (route /settings/segment-cleanup),
    // holding the panel, instead of a panel below the installed-extension list.
    public UIManifest GetUIManifest() => new()
    {
        SettingsTabs = [new UISettingsTab(
            SettingsTab, Name, Id, Order: 280, Icon: "layers", ParentTabKey: "operations-maintenance",
            Description: "Preview and repair video segment timestamps.")],
        SettingsPanels = [new UISettingsPanel(
            $"{Id}:settings", Name, Id, "SegmentCleanupPanel", 280, SettingsTab)]
    };
}
