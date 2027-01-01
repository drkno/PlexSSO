using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using PlexSSO.Model;
using PlexSSO.Model.Types;
using PlexSSO.Service;
using PlexSSO.Service.Auth;
using PlexSSO.Service.Config;
using PlexSSO.Service.Plugin;
using static PlexSSO.Model.Internal.PlexSsoConfig;

namespace PlexSSO
{
    public class Startup
    {
        // Only PlexSSO itself may show its pages in a frame. Services under the cookie domain are the same site, so their
        // frames would be signed in, and a compromised one could trick the owner into clicking in the admin panel
        private const string ContentSecurityPolicy =
            "default-src 'self'; img-src 'self' data: https:; font-src 'self' data:; object-src 'none'; base-uri 'none'; " +
            "form-action 'self'; frame-ancestors 'self'";

        private IConfigurationService ConfigurationService { get; }

        public Startup(IConfiguration configuration)
        {
            ConfigurationService = ServiceRegistry.LoadConfiguration(configuration);
            Console.WriteLine(ConfigurationService.Config.ToString());
        }

        public void ConfigureServices(IServiceCollection services)
        {
            services.AddDataProtection()
                .PersistKeysToFileSystem(new DirectoryInfo(ConfigurationService.GetConfigurationDirectory()))
                .SetDefaultKeyLifetime(TimeSpan.FromDays(Constants.KeyLifeSpanDays))
                .SetApplicationName(Constants.ApplicationName);

            services.AddAntiforgery(options =>
            {
                options.Cookie.Name = Constants.CsrfCookieName;
                options.Cookie.SecurePolicy = CookieSecurePolicy.SameAsRequest;
                options.HeaderName = Constants.CsrfHeaderName;
            });

            ServiceRegistry.RegisterServices(services);

            var controllersWithViews = services.AddControllersWithViews()
                .AddJsonOptions(opt => { opt.JsonSerializerOptions.Converters.Add(new JsonStringEnumConverter()); })
                .AddApplicationPart(typeof(Startup).Assembly);
            services.AddSingleton(PluginLoader.LoadPlugins(ConfigurationService, services, controllersWithViews));

            services.AddSpaStaticFiles(configuration => { configuration.RootPath = "ui"; });

            services.AddHttpClient();
            services.AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme)
                .AddCookie(options =>
                {
                    options.AccessDeniedPath = Constants.FourOhThreePath;
                    options.Cookie.Name = Constants.CookieName;
                    options.LoginPath = $"/{Constants.ApiPrefix}login";
                    options.LogoutPath = $"/{Constants.ApiPrefix}logout";
                    options.ExpireTimeSpan = TimeSpan.FromDays(Constants.CookieExpireDays);
                    options.EventsType = typeof(AccessTierRevalidator);
                    var cookieDomain = ConfigurationService.Config.CookieDomain;
                    if (!string.IsNullOrWhiteSpace(cookieDomain))
                    {
                        options.Cookie.Domain = cookieDomain;
                    }
                });
            services.AddHealthChecks();
            services.TryAddSingleton(ConfigurationService);
        }

        public void Configure(IApplicationBuilder app, IWebHostEnvironment env, IAntiforgery antiForgery)
        {
            WarnAboutConfiguration();

            if (env.IsDevelopment())
            {
                app.UseDeveloperExceptionPage();
            }
            else
            {
                app.UseExceptionHandler(Constants.FourOhThreePath);
            }
            // The proxy usually handles HTTPS. Without this, cookies would never be marked as only for HTTPS
            app.Use((context, next) =>
            {
                if (ForwardedProtocol.IsHttps(context.Request))
                {
                    context.Request.Scheme = Uri.UriSchemeHttps;
                }
                return next.Invoke();
            });
            // Authenticate before issuing the CSRF token: the token is tied to the signed-in user, so one minted for an
            // anonymous request is rejected when that user later saves (e.g. in the admin panel).
            app.UseAuthentication();
            app.Use((context, next) =>
            {
                var tokens = antiForgery.GetAndStoreTokens(context);
                context.Response.Cookies.Append(Constants.CsrfHeaderName, tokens.RequestToken, new CookieOptions
                {
                    HttpOnly = false,
                    Secure = context.Request.IsHttps,
                    SameSite = SameSiteMode.Strict
                });
                context.Response.Headers.ContentSecurityPolicy = ContentSecurityPolicy;
                context.Response.Headers.XContentTypeOptions = "nosniff";
                context.Response.Headers.XFrameOptions = "SAMEORIGIN";
                context.Response.Headers["Referrer-Policy"] = "no-referrer";
                context.Response.Headers["Permissions-Policy"] = "camera=(), microphone=(), geolocation=()";
                return next.Invoke();
            });
            app.UseStaticFiles();
            app.UseSpaStaticFiles();
            app.UseRouting();
            app.UseRateLimiter();
            app.UseSpa(spa => { spa.Options.SourcePath = "ui"; });

            app.UseAuthorization();
            app.UseEndpoints(endpoints =>
            {
                endpoints.MapControllerRoute(name: "default", pattern: "{controller}/{action=Index}/{id?}");
                endpoints.MapHealthChecks(Constants.HealthcheckPath);
            });
        }

        private void WarnAboutConfiguration()
        {
            var config = ConfigurationService.Config;
            if (config.AdminPanelEnabled && string.IsNullOrWhiteSpace(config.OwnerIdentifier))
            {
                Console.WriteLine("WARNING: the admin panel is enabled without an ownerIdentifier, so access to it depends " +
                                  "only on what plex.tv lists as your server's owner. See Readme.md.");
            }
            foreach (var service in (config.AccessControls ?? new Dictionary<string, AccessControl[]>())
                     .Where(service => service.Value?.Any(rule => rule?.MinimumAccessTier is null or AccessTier.Failure) == true))
            {
                Console.WriteLine($"WARNING: an accessControls rule for \"{service.Key}\" has no valid minimumAccessTier, so it " +
                                  "blocks everyone except its exempt users.");
            }
        }
    }
}
