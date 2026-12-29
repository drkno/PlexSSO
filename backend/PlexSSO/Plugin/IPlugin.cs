using System.Collections.Generic;
using Microsoft.Extensions.DependencyInjection;
using PlexSSO.Service.Config;

namespace PlexSSO.Plugin
{
    public interface IPlugin
    {
        string Name { get; }
        string DisplayName => Name;
        string Description => null;
        IReadOnlyList<PluginConfigField> ConfigFields => [];
        /// <summary>
        /// Same-origin paths (e.g. "/oidc/authorize") that the login page may return users to via ?returnUrl=...
        /// when this plugin is enabled.
        /// </summary>
        IReadOnlyList<string> AllowedLoginReturnPaths => [];
        /// <summary>
        /// True if this plugin owns standalone UI routes (such as /sso/logout) that need to be advertised publicly
        /// when the plugin is enabled. Backend-only plugins leave this false so they aren't listed to anonymous callers.
        /// </summary>
        bool HasPublicUiRoutes => false;
        void RegisterServices(IServiceCollection services);
        void ConfigurePlugin(IConfigurationService configurationService) {}
    }
}
