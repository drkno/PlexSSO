using System.Collections.Generic;
using Microsoft.Extensions.DependencyInjection;
using PlexSSO.Ombi.Plugin.Model;
using PlexSSO.Ombi.Plugin.Service.OmbiClient;
using PlexSSO.Extensions;
using PlexSSO.Plugin;
using PlexSSO.Service;
using PlexSSO.Service.Config;

namespace PlexSSO.Ombi.Plugin
{
    public class PluginDescriptor : IPlugin
    {
        public string Name { get; } = OmbiConstants.PluginName;
        public string DisplayName => "Ombi";
        public string Description => "Signs people into Ombi with their own account.";
        public IReadOnlyList<PluginConfigField> ConfigFields =>
        [
            new("publicHostname", "Public address",
                Hint: "Where people reach it, and where PlexSSO signs them in. Must be reachable from PlexSSO, without redirecting.",
                Placeholder: "https://app.example.com",
                Type: "url")
        ];

        public void RegisterServices(IServiceCollection services)
        {
            services.AddServiceHttpClient(OmbiTokenService.HttpClientName);
            services.AddSingleton<ITokenService, OmbiTokenService>();
        }

        public void ConfigurePlugin(IConfigurationService configurationService)
        {
            var config = configurationService.GetPluginConfig<OmbiConfig>(OmbiConstants.PluginName);
            var publicHostname = configurationService.Config
                .TryGetPluginConfigValue(OmbiConstants.PluginName, OmbiConstants.PublicHostname);

            if (string.IsNullOrWhiteSpace(config.PublicHostname) &&
                !string.IsNullOrWhiteSpace(publicHostname))
            {
                config.PublicHostname = publicHostname;
                configurationService.SavePluginConfig(OmbiConstants.PluginName, config);
            }
        }
    }
}
