using System.Collections.Generic;
using System.Linq;
using Microsoft.AspNetCore.Mvc;
using PlexSSO.Model;
using PlexSSO.Service.Plugin;

namespace PlexSSO.Controllers
{
    public record PluginLoginReturnPath(string Plugin, string Path);

    public record PluginUiManifest(
        IReadOnlyList<string> Enabled,
        IReadOnlyList<PluginLoginReturnPath> LoginReturnPaths);

    /// <summary>
    /// Minimal public metadata the UI needs to activate plugin routes and validate plugin login return paths.
    /// Never exposes disabled plugins or plugin configuration.
    /// </summary>
    [ApiController]
    [Route(Constants.ControllerPath)]
    public class PluginsController(PluginInventory pluginInventory) : ControllerBase
    {
        [HttpGet("ui")]
        public PluginUiManifest GetUiManifest()
        {
            // Only advertise enabled plugins that actually have public UI routes or login return paths
            var publicPlugins = pluginInventory.Plugins
                .Where(plugin => plugin.Enabled && (plugin.HasPublicUiRoutes || plugin.AllowedLoginReturnPaths.Count > 0))
                .ToList();
            return new PluginUiManifest(
                publicPlugins.Select(plugin => plugin.Name).ToArray(),
                publicPlugins.SelectMany(plugin => plugin.AllowedLoginReturnPaths
                    .Select(path => new PluginLoginReturnPath(plugin.Name, path))).ToArray());
        }
    }
}
