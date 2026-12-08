using Cove.Plugins;
using Microsoft.Extensions.DependencyInjection;

namespace Cove.SegmentCleanup;

public sealed class SegmentCleanupExtension : IExtension, IUIExtension
{
    public string Id => "io.github.crookedduck.segment-cleanup";
    public string Name => "Segment Cleanup";
    public string Version => "0.1.1";
    public string Description => "Preview and repair video segment timestamps.";
    public string Author => "CrookedDuck";
    public string Url => "https://github.com/CrookedDuck/cove-extensions";
    public string? IconUrl => null;

    public void ConfigureServices(IServiceCollection services, ExtensionContext context) { }

    public UIManifest GetUIManifest() => new()
    {
        SettingsPanels = [new UISettingsPanel(
            $"{Id}:settings", Name, Id, "SegmentCleanupPanel", 280, "extensions")]
    };
}
