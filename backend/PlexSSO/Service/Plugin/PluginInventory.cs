using System.Collections.Generic;

namespace PlexSSO.Service.Plugin
{
    public record DiscoveredPlugin(string Name, bool Enabled);

    /// <summary>Every plugin found in the plugin directory at startup, and whether it was loaded.</summary>
    public class PluginInventory
    {
        private readonly List<DiscoveredPlugin> _plugins = [];

        public IReadOnlyList<DiscoveredPlugin> Plugins => _plugins;

        public void Add(string name, bool enabled)
        {
            _plugins.Add(new DiscoveredPlugin(name, enabled));
        }

        public bool IsLoaded(string name)
        {
            return _plugins.Exists(plugin => plugin.Enabled && plugin.Name == name);
        }
    }
}
