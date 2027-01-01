using System.Collections.Generic;
using Microsoft.Extensions.DependencyInjection;
using PlexSSO.Overseerr.Plugin.Model;
using PlexSSO.Overseerr.Plugin.OverseerrClient;
using PlexSSO.Extensions;
using PlexSSO.Plugin;
using PlexSSO.Service;
using PlexSSO.Service.Config;

namespace PlexSSO.Overseerr.Plugin
{
    public class PluginDescriptor : IPlugin
    {
        public string Name { get; } = OverseerrConstants.PluginName;
        public string DisplayName => "Overseerr";
        public string Description => "Signs people into Overseerr with their own account.";
        public IReadOnlyList<PluginConfigField> ConfigFields =>
        [
            new("publicHostname", "Public address",
                Hint: "Where people reach it, and where PlexSSO signs them in. Must be reachable from PlexSSO, without redirecting.",
                Placeholder: "https://app.example.com",
                Type: "url")
        ];

        public void RegisterServices(IServiceCollection services)
        {
            services.AddServiceHttpClient(OverseerrTokenService.HttpClientName);
            services.AddSingleton<ITokenService, OverseerrTokenService>();
        }

        public void ConfigurePlugin(IConfigurationService configurationService)
        {
            var config = configurationService.GetPluginConfig<OverseerrConfig>(OverseerrConstants.PluginName);
            var publicHostname = configurationService.Config
                .TryGetPluginConfigValue(OverseerrConstants.PluginName, OverseerrConstants.PublicHostname);

            if (string.IsNullOrWhiteSpace(config.PublicHostname) &&
                !string.IsNullOrWhiteSpace(publicHostname))
            {
                config.PublicHostname = publicHostname;
                configurationService.SavePluginConfig(OverseerrConstants.PluginName, config);
            }
        }
    }
}
