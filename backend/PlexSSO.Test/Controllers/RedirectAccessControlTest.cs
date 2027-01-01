using System;
using System.Collections.Generic;
using System.Net.Http;
using System.Security.Claims;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using NUnit.Framework;
using PlexSSO.Controllers;
using PlexSSO.Deluge.Plugin.Model;
using PlexSSO.Deluge.Plugin.Service.DelugeClient;
using PlexSSO.Model;
using PlexSSO.Model.Internal;
using PlexSSO.Model.Types;
using PlexSSO.Ombi.Plugin.Model;
using PlexSSO.Ombi.Plugin.Service.OmbiClient;
using PlexSSO.Overseerr.Plugin.Model;
using PlexSSO.Overseerr.Plugin.OverseerrClient;
using PlexSSO.Service;
using PlexSSO.Service.Auth;
using PlexSSO.Tautulli.Plugin.Model;
using PlexSSO.Tautulli.Plugin.TautulliClient;
using PlexSSO.Test.Service.Config;

namespace PlexSSO.Test.Controllers;

/// <summary>
/// Runs redirects through the real access rules and the real plugins' host matching, as a bypass can come from the two
/// disagreeing about which service is being requested. Only the call to the upstream service is faked.
/// </summary>
public class RedirectAccessControlTest
{
    private class FakeUpstream(ITokenService plugin) : ITokenService
    {
        public ServiceName ServiceName => plugin.ServiceName;

        public bool Matches((Protocol, string, string) redirectComponents) => plugin.Matches(redirectComponents);

        public Task<AuthenticationToken> GetServiceToken(Identity identity) =>
            Task.FromResult(new AuthenticationToken("svc", "secret", DateTimeOffset.Now.AddDays(1), "/"));
    }

    private static async Task<HttpResponse> Redirect(string service, string? subdomain, string ruleName, string location)
    {
        var config = new TestConfigurationService(new PlexSsoConfig
        {
            CookieDomain = ".example.com",
            AccessControls = new Dictionary<string, PlexSsoConfig.AccessControl[]>
            {
                [ruleName] = [new PlexSsoConfig.AccessControl { MinimumAccessTier = AccessTier.HomeUser }]
            }
        });
        var publicHostname = subdomain == null ? null : $"https://{subdomain}.example.com";
        var clientFactory = Substitute.For<IHttpClientFactory>();

        ITokenService plugin;
        switch (service)
        {
            case "deluge":
                config.SavePluginConfig(service, new DelugeConfig { PublicHostname = publicHostname });
                plugin = new DelugeTokenService(clientFactory, config);
                break;
            case "ombi":
                config.SavePluginConfig(service, new OmbiConfig { PublicHostname = publicHostname });
                plugin = new OmbiTokenService(clientFactory, config);
                break;
            case "overseerr":
                config.SavePluginConfig(service, new OverseerrConfig { PublicHostname = publicHostname });
                plugin = new OverseerrTokenService(clientFactory, config, NullLogger<OverseerrTokenService>.Instance);
                break;
            case "tautulli":
                config.SavePluginConfig(service, new TautulliConfig { PublicHostname = publicHostname });
                plugin = new TautulliTokenService(clientFactory, config);
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(service));
        }

        var httpContext = new DefaultHttpContext
        {
            User = new ClaimsPrincipal(new ClaimsIdentity(
            [
                new Claim(Constants.AccessTokenClaim, "plex-token"),
                new Claim(Constants.UsernameClaim, "user"),
                new Claim(Constants.AccessTierClaim, "NormalUser")
            ], "Test"))
        };
        httpContext.Request.Host = new HostString("login.example.com");
        httpContext.Request.Scheme = "https";

        var controller = new RedirectController(
            config,
            [new FakeUpstream(plugin)],
            new AuthenticationValidator(config, NullLogger<AuthenticationValidator>.Instance),
            NullLogger<RedirectController>.Instance)
        {
            ControllerContext = new ControllerContext { HttpContext = httpContext }
        };
        await controller.Get(location);
        return httpContext.Response;
    }

    [Test]
    public async Task AllowedUser_IsSignedInToService(
        [Values("deluge", "ombi", "overseerr", "tautulli")] string service)
    {
        var response = await Redirect(service, service, "another-service", service);

        Assert.That(response.Headers["Set-Cookie"].ToString(), Does.StartWith("svc=secret"));
    }

    [Test]
    public async Task BlockedUser_IsNotSignedIn_UsingAnySuffixOfTheSubdomain(
        [Values("deluge", "ombi", "overseerr", "tautulli")] string service)
    {
        for (var i = 0; i < service.Length; i++)
        {
            var response = await Redirect(service, service, service, service[i..]);

            Assert.That(response.StatusCode, Is.EqualTo(302), service[i..]);
            Assert.That(response.Headers.ContainsKey("Set-Cookie"), Is.False, service[i..]);
        }
    }

    [Test]
    public async Task BlockedUser_IsNotSignedIn_WhenSubdomainDiffersFromServiceName(
        [Values("deluge", "ombi", "overseerr", "tautulli")] string service,
        [Values] bool ruleUsesSubdomain)
    {
        var response = await Redirect(service, "custom", ruleUsesSubdomain ? "custom" : service, "custom/home");

        Assert.That(response.StatusCode, Is.EqualTo(302));
        Assert.That(response.Headers.ContainsKey("Set-Cookie"), Is.False);
    }

    [Test]
    public async Task BlockedUser_IsNotSignedIn_UsingDifferentSubdomainCasing(
        [Values("deluge", "ombi", "overseerr", "tautulli")] string service)
    {
        var variants = new[]
        {
            service.ToUpperInvariant(),
            char.ToUpperInvariant(service[0]) + service[1..]
        };

        foreach (var variant in variants)
        {
            var response = await Redirect(service, service, service, variant);

            Assert.That(response.StatusCode, Is.EqualTo(302), variant);
            Assert.That(response.Headers.ContainsKey("Set-Cookie"), Is.False, variant);
        }
    }

    [Test]
    public async Task BlockedUser_IsNotSignedIn_WhenRuleNameDiffersInCase(
        [Values("deluge", "ombi", "overseerr", "tautulli")] string service)
    {
        var ruleName = char.ToUpperInvariant(service[0]) + service[1..];
        var response = await Redirect(service, service, ruleName, service);

        Assert.That(response.StatusCode, Is.EqualTo(302));
        Assert.That(response.Headers.ContainsKey("Set-Cookie"), Is.False);
    }

    [Test]
    public async Task UnconfiguredPlugin_DoesNotBreakOtherRedirects(
        [Values("deluge", "ombi", "overseerr", "tautulli")] string service)
    {
        var response = await Redirect(service, null, "another-service", "sonarr/calendar");

        Assert.That(response.StatusCode, Is.EqualTo(302));
        Assert.That(response.Headers["Location"].ToString(), Is.EqualTo("https://sonarr.example.com/calendar"));
        Assert.That(response.Headers.ContainsKey("Set-Cookie"), Is.False);
    }
}
