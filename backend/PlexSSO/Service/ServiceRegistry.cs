using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using PlexSSO.Service.Auth;
using PlexSSO.Service.Config;
using PlexSSO.Service.PlexClient;

namespace PlexSSO.Service
{
    public static class ServiceRegistry
    {
        public static IConfigurationService LoadConfiguration(IConfiguration configuration)
        {
            return new ConfigurationService(configuration);
        }

        public static void RegisterServices(IServiceCollection services)
        {
            services.AddSingleton<IPlexClient, PlexHttpClient>();
            services.AddSingleton<IAuthValidator, AuthenticationValidator>();
            services.AddSingleton<TwoFactorPolicy>();
            services.AddSingleton<SessionService>();
            RateLimits.Register(services);
            services.AddMemoryCache();
            services.AddSingleton<AccessTierRevalidator>();
        }
    }
}
