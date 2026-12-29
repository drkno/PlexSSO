using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.IdentityModel.Tokens;
using PlexSSO.Oidc.Plugin.Model;
using PlexSSO.Oidc.Plugin.Service;
using PlexSSO.Plugin;
using PlexSSO.Service;
using PlexSSO.Service.Auth;
using PlexSSO.Service.Config;

namespace PlexSSO.Oidc.Plugin;

public class PluginDescriptor : IPlugin
{
    public string Name { get; } = OidcConstants.PluginName;
    public string DisplayName => "OIDC";
    public string Description => "Lets other apps use this site as their OpenID Connect login.";
    public IReadOnlyList<string> AllowedLoginReturnPaths => ["/oidc/authorize"];
    public bool HasPublicUiRoutes => true;

    public void RegisterServices(IServiceCollection services)
    {
        RateLimits.AddPolicy(services, OidcConstants.TokenRateLimitPolicy, 120);
        services.AddSingleton<IOidcService, OidcService>();
        services.AddSingleton<IOidcSessionStore, OidcSessionStore>();
        services.AddSingleton<OidcSessionMonitor>();
        services.AddSingleton<IOidcSessionMonitor>(provider => provider.GetRequiredService<OidcSessionMonitor>());
        services.AddSingleton<ISignOutHandler>(provider => provider.GetRequiredService<OidcSessionMonitor>());
        services.AddHostedService(provider => provider.GetRequiredService<OidcSessionMonitor>());
        services.AddHttpClient(OidcSessionMonitor.HttpClientName, client => client.Timeout = TimeSpan.FromSeconds(10))
            .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler { AllowAutoRedirect = false, UseCookies = false });

        services.AddAuthentication()
            .AddJwtBearer(JwtBearerDefaults.AuthenticationScheme, _ => { });

        services.AddOptions<JwtBearerOptions>(JwtBearerDefaults.AuthenticationScheme)
            .Configure<IOidcService, IConfigurationService>((options, oidcService, configurationService) =>
            {
                var issuer = configurationService.GetPluginConfig<OidcConfig>(OidcConstants.PluginName).Issuer;
                // Keep the standard OIDC claim names (sub, email, ...) rather than mapping them to WS-* URIs
                options.MapInboundClaims = false;
                options.TokenValidationParameters = new TokenValidationParameters
                {
                    // The issuer can only be pinned when configured; otherwise it is derived per-request from Host
                    ValidateIssuer = !string.IsNullOrWhiteSpace(issuer),
                    ValidIssuer = issuer?.TrimEnd('/'),
                    ValidateAudience = true,
                    AudienceValidator = (audiences, _, _) => audiences.Any(oidcService.IsKnownAudience),
                    ValidateLifetime = true,
                    // Not ID or logout tokens, which have the same issuer, audience and key
                    ValidTypes = [OidcService.AccessTokenType],
                    ValidateIssuerSigningKey = true,
                    IssuerSigningKey = oidcService.GetSigningKey()
                };
            });
    }
}
