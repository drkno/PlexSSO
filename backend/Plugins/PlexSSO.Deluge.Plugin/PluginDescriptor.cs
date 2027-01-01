using System.Collections.Generic;
using Microsoft.Extensions.DependencyInjection;
using PlexSSO.Deluge.Plugin.Model;
using PlexSSO.Deluge.Plugin.Service.DelugeClient;
using PlexSSO.Extensions;
using PlexSSO.Plugin;
using PlexSSO.Service;
using PlexSSO.Service.Config;

namespace PlexSSO.Deluge.Plugin
{
    public class PluginDescriptor : IPlugin
    {
        public string Name { get; } = DelugeConstants.PluginName;
        public string DisplayName => "Deluge";
        public string Description => "Signs people into Deluge.";
        public IReadOnlyList<PluginConfigField> ConfigFields =>
        [
            new("publicHostname", "Public address",
                Hint: "Where people reach it, and where PlexSSO signs them in. Must be reachable from PlexSSO, without redirecting.",
                Placeholder: "https://app.example.com",
                Type: "url")
        ];

        public void RegisterServices(IServiceCollection services)
        {
            services.AddServiceHttpClient(DelugeTokenService.HttpClientName);
            services.AddSingleton<ITokenService, DelugeTokenService>();
        }

        public void ConfigurePlugin(IConfigurationService configurationService)
        {
            var config = configurationService.GetPluginConfig<DelugeConfig>(DelugeConstants.PluginName);
            var publicHostname = configurationService.Config
                .TryGetPluginConfigValue(DelugeConstants.PluginName, DelugeConstants.PublicHostname);

            if (string.IsNullOrWhiteSpace(config.PublicHostname) &&
                !string.IsNullOrWhiteSpace(publicHostname))
            {
                config.PublicHostname = publicHostname;
                configurationService.SavePluginConfig(DelugeConstants.PluginName, config);
            }
        }
    }
}
