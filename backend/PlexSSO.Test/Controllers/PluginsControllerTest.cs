using System.Linq;
using NUnit.Framework;
using PlexSSO.Controllers;
using PlexSSO.Plugin;
using PlexSSO.Service.Plugin;

namespace PlexSSO.Test.Controllers;

public class PluginsControllerTest
{
    [Test]
    public void GetUiManifest_OnlyExposesEnabledPublicUiPluginsAndSafeReturnPaths()
    {
        var inventory = new PluginInventory();
        inventory.Add("oidc", enabled: true, displayName: "OIDC", description: "OIDC login",
            allowedLoginReturnPaths: ["/oidc/authorize", "/oidc/authorize", "//evil.example/cb", "/\\evil.example", "https://evil.example/cb", "relative"],
            hasPublicUiRoutes: true);
        inventory.Add("disabled-plugin", enabled: false, displayName: "Disabled", description: "Should stay hidden",
            allowedLoginReturnPaths: ["/secret/callback"], hasPublicUiRoutes: true);
        inventory.Add("ombi", enabled: true, displayName: "Ombi",
            configFields: [new PluginConfigField("publicHostname", "Public address", Type: "url")]);
        inventory.Add("custom-page", enabled: true, hasPublicUiRoutes: true);

        var manifest = new PluginsController(inventory).GetUiManifest();

        // Backend-only plugins like Ombi and disabled plugins are omitted from the public endpoint
        Assert.That(manifest.Enabled, Is.EqualTo(new[] { "oidc", "custom-page" }));
        Assert.That(manifest.LoginReturnPaths.Select(p => (p.Plugin, p.Path)),
            Is.EqualTo(new[] { ("oidc", "/oidc/authorize") }));
    }
}
