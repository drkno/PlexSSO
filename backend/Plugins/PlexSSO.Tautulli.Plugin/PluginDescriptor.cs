using System.Collections.Generic;
using Microsoft.Extensions.DependencyInjection;
using PlexSSO.Extensions;
using PlexSSO.Plugin;
using PlexSSO.Service;
using PlexSSO.Service.Config;
using PlexSSO.Tautulli.Plugin.Model;
using PlexSSO.Tautulli.Plugin.TautulliClient;

namespace PlexSSO.Tautulli.Plugin
{
    public class PluginDescriptor : IPlugin
    {
        public string Name { get; } = TautulliConstants.PluginName;
        public string DisplayName => "Tautulli";
        public string Description => "Signs people into Tautulli with their own account.";
        public IReadOnlyList<PluginConfigField> ConfigFields =>
        [
            new("publicHostname", "Public address",
                Hint: "Where people reach it, and where PlexSSO signs them in. Must be reachable from PlexSSO, without redirecting.",
                Placeholder: "https://app.example.com",
                Type: "url"),
            new("apiKey", "API key",
                Hint: "Needed for Tautulli 2.17.1 and later. Leave as is to keep the saved key, unless you change the address.",
                Type: "password",
                Secret: true)
        ];

        public void RegisterServices(IServiceCollection services)
        {
            services.AddServiceHttpClient(TautulliTokenService.HttpClientName);
            services.AddSingleton<ITokenService, TautulliTokenService>();
        }

        public void ConfigurePlugin(IConfigurationService configurationService)
        {
            var config = configurationService.GetPluginConfig<TautulliConfig>(TautulliConstants.PluginName);
            var publicHostname = configurationService.Config
                .TryGetPluginConfigValue(TautulliConstants.PluginName, TautulliConstants.PublicHostname);

            if (string.IsNullOrWhiteSpace(config.PublicHostname) &&
                !string.IsNullOrWhiteSpace(publicHostname))
            {
                config.PublicHostname = publicHostname;
                configurationService.SavePluginConfig(TautulliConstants.PluginName, config);
            }
        }
    }
}
