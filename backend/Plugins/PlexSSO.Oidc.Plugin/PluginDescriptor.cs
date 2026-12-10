using System.Linq;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.IdentityModel.Tokens;
using PlexSSO.Oidc.Plugin.Model;
using PlexSSO.Oidc.Plugin.Service;
using PlexSSO.Plugin;
using PlexSSO.Service.Config;

namespace PlexSSO.Oidc.Plugin;

public class PluginDescriptor : IPlugin
{
    public string Name { get; } = OidcConstants.PluginName;

    public void RegisterServices(IServiceCollection services)
    {
        services.AddSingleton<IOidcService, OidcService>();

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
                    ValidateIssuerSigningKey = true,
                    IssuerSigningKey = oidcService.GetSigningKey()
                };
            });
    }
}
