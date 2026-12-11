using System.Text.Json.Nodes;
using PlexSSO.Model.Internal;

namespace PlexSSO.Service.Config
{
    public interface IConfigurationService
    {
        PlexSsoConfig Config { get; }
        string GetConfigurationDirectory();
        T GetPluginConfig<T>(string key);
        void SavePluginConfig<T>(string key, T value);

        /// <summary>Writes the current <see cref="Config"/> back to config.json.</summary>
        void SaveConfig() {}

        /// <summary>True when the named config property was supplied on the command line, which wins on every start.</summary>
        bool IsSetOnCommandLine(string propertyName) => false;

        /// <summary>The plugin's config as stored on disk, or null if it has none.</summary>
        JsonObject GetPluginConfigJson(string key) => null;

        /// <summary>
        /// Replaces a plugin's config. A config object already handed out by <see cref="GetPluginConfig{T}"/> is
        /// updated in place, so services that hold on to it see the change without a restart.
        /// </summary>
        void ReplacePluginConfigJson(string key, JsonObject value) {}

        /// <summary>The type a plugin loaded its config as, or null if it hasn't been loaded.</summary>
        System.Type GetPluginConfigType(string key) => null;
    }
}
