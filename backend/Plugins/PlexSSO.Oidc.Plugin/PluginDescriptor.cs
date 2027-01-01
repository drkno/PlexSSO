using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.IdentityModel.Tokens;
using PlexSSO.Extensions;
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
        services.AddServiceHttpClient(OidcSessionMonitor.HttpClientName);

        services.AddAuthentication()
            .AddJwtBearer(JwtBearerDefaults.AuthenticationScheme, _ => { });

        services.AddOptions<JwtBearerOptions>(JwtBearerDefaults.AuthenticationScheme)
            .Configure<IOidcService, IConfigurationService>((options, oidcService, configurationService) =>
            {
                // Keep the standard OIDC claim names (sub, email, ...) rather than mapping them to WS-* URIs
                options.MapInboundClaims = false;
                options.TokenValidationParameters = new TokenValidationParameters
                {
                    // Validate issuer dynamically against live config so Admin Panel updates take effect immediately
                    ValidateIssuer = true,
                    IssuerValidator = (tokenIssuer, _, _) =>
                    {
                        var configured = configurationService.GetPluginConfig<OidcConfig>(OidcConstants.PluginName).Issuer;
                        if (string.IsNullOrWhiteSpace(configured))
                        {
                            return tokenIssuer;
                        }
                        var expected = configured.TrimEnd('/');
                        if (string.Equals(tokenIssuer?.TrimEnd('/'), expected, StringComparison.Ordinal))
                        {
                            return tokenIssuer;
                        }
                        throw new SecurityTokenInvalidIssuerException($"Token issuer '{tokenIssuer}' does not match configured issuer.");
                    },
                    ValidateAudience = true,
                    AudienceValidator = (audiences, _, _) => audiences.Any(oidcService.IsKnownAudience),
                    ValidateLifetime = true,
                    ClockSkew = TimeSpan.FromSeconds(30),
                    // Not ID or logout tokens, which have the same issuer, audience and key
                    ValidTypes = [OidcService.AccessTokenType],
                    ValidAlgorithms = [SecurityAlgorithms.RsaSha256],
                    ValidateIssuerSigningKey = true,
                    IssuerSigningKey = oidcService.GetSigningKey()
                };
            });
    }
}
