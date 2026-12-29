using System;
using System.Collections.Generic;
using System.Linq;
using PlexSSO.Plugin;

namespace PlexSSO.Service.Plugin
{
    public record DiscoveredPlugin(
        string Name,
        bool Enabled,
        string DisplayName = null,
        string Description = null,
        IReadOnlyList<PluginConfigField> ConfigFields = null,
        IReadOnlyList<string> AllowedLoginReturnPaths = null,
        bool HasPublicUiRoutes = false)
    {
        public string DisplayName { get; init; } = DisplayName ?? Name;
        public IReadOnlyList<PluginConfigField> ConfigFields { get; init; } = ConfigFields ?? [];
        public IReadOnlyList<string> AllowedLoginReturnPaths { get; init; } = AllowedLoginReturnPaths ?? [];
    }

    /// <summary>Every plugin found in the plugin directory at startup, and whether it was loaded.</summary>
    public class PluginInventory
    {
        private readonly List<DiscoveredPlugin> _plugins = [];

        public IReadOnlyList<DiscoveredPlugin> Plugins => _plugins;

        public void Add(string name, bool enabled, string displayName = null, string description = null,
            IReadOnlyList<PluginConfigField> configFields = null, IReadOnlyList<string> allowedLoginReturnPaths = null,
            bool hasPublicUiRoutes = false)
        {
            var safeReturnPaths = (allowedLoginReturnPaths ?? [])
                .Where(IsSafeReturnPath)
                .Distinct(StringComparer.Ordinal)
                .ToArray();
            _plugins.Add(new DiscoveredPlugin(name, enabled, displayName, description, configFields ?? [], safeReturnPaths,
                hasPublicUiRoutes));
        }

        public bool IsLoaded(string name)
        {
            return _plugins.Exists(plugin => plugin.Enabled && plugin.Name == name);
        }

        public DiscoveredPlugin FindLoaded(string name)
        {
            return _plugins.FirstOrDefault(plugin => plugin.Enabled && plugin.Name == name);
        }

        // Only same-origin absolute paths ("/x", never "//host" or "/\host")
        private static bool IsSafeReturnPath(string path) =>
            !string.IsNullOrEmpty(path) && path.StartsWith('/') && !path.StartsWith("//") && !path.StartsWith("/\\");
    }
}
