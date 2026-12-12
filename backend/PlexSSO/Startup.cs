using System;
using System.IO;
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
using PlexSSO.Service;
using PlexSSO.Service.Auth;
using PlexSSO.Service.Config;
using PlexSSO.Service.Plugin;

namespace PlexSSO
{
    public class Startup
    {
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
            if (env.IsDevelopment())
            {
                app.UseDeveloperExceptionPage();
            }
            else
            {
                app.UseExceptionHandler(Constants.FourOhThreePath);
            }
            // Authenticate before issuing the CSRF token: the token is tied to the signed-in user, so one minted for an
            // anonymous request is rejected when that user later saves (e.g. in the admin panel).
            app.UseAuthentication();
            app.Use((context, next) =>
            {
                var tokens = antiForgery.GetAndStoreTokens(context);
                context.Response.Cookies.Append(Constants.CsrfHeaderName, tokens.RequestToken, new CookieOptions { HttpOnly = false });
                context.Response.Headers.Append(Constants.PoweredByHeaderName, Constants.PoweredByHeaderValue);
                return next.Invoke();
            });
            app.UseStaticFiles();
            app.UseSpaStaticFiles();
            app.UseRouting();
            app.UseSpa(spa => { spa.Options.SourcePath = "ui"; });

            app.UseAuthorization();
            app.UseEndpoints(endpoints =>
            {
                endpoints.MapControllerRoute(name: "default", pattern: "{controller}/{action=Index}/{id?}");
                endpoints.MapHealthChecks(Constants.HealthcheckPath);
            });
        }
    }
}
