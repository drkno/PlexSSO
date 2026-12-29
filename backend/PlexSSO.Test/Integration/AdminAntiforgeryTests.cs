using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Security.Claims;
using System.Text;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using NUnit.Framework;
using PlexSSO.Model;
using PlexSSO.Model.Internal;
using PlexSSO.Model.Types;

namespace PlexSSO.Test.Integration;

/// <summary>
/// The signed-in admin panel must be able to save: the CSRF request token handed to the browser has to be issued for
/// the signed-in user, or ASP.NET Core rejects it as "meant for a different claims-based user" with a bare 400.
/// </summary>
public class AdminAntiforgeryTests
{
    private string _configDir;
    private WebApplication _app;

    [SetUp]
    public async Task Setup()
    {
        _configDir = Path.Combine(Path.GetTempPath(), "plexsso-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_configDir);
        File.WriteAllText(Path.Combine(_configDir, "config.json"), """
            {
              "serverIdentifier": "server",
              "cookieDomain": "localhost",
              "adminPanelEnabled": true,
              "adminPanelRequireTwoFactor": false
            }
            """);

        _app = ProgramHost.BuildWebApplication(["--config", _configDir], builder =>
        {
            builder.WebHost.UseTestServer();
            // Skip revalidating the session against plex.tv; this test is only about the CSRF token
            builder.Services.PostConfigure<CookieAuthenticationOptions>(CookieAuthenticationDefaults.AuthenticationScheme,
                options =>
                {
                    options.EventsType = null;
                    options.Events = new CookieAuthenticationEvents();
                });
        });
        await _app.StartAsync();
    }

    [TearDown]
    public async Task TearDown()
    {
        await _app.StopAsync();
        await _app.DisposeAsync();
        Directory.Delete(_configDir, recursive: true);
    }

    [Test]
    public async Task SignedInOwner_CanSaveConfig_WithTheTokenFromAPageLoad()
    {
        var cookies = new Dictionary<string, string>
        {
            [Constants.CookieName] = CreateOwnerAuthCookie(),
            [Constants.HostCookieName] = _app.Services.GetRequiredService<IDataProtectionProvider>()
                .CreateProtector("PlexSSO.HostSession").Protect("session")
        };
        using var client = _app.GetTestClient();

        // Loading the panel: the CSRF cookies come back on the signed-in user's GET requests
        await Send(client, cookies, HttpMethod.Get, "/api/v2/user");
        var config = await Send(client, cookies, HttpMethod.Get, "/api/v2/admin/config");
        Assert.That(config.StatusCode, Is.EqualTo(HttpStatusCode.OK));

        var save = await Send(client, cookies, HttpMethod.Put, "/api/v2/admin/config",
            await config.Content.ReadAsStringAsync());

        Assert.That(save.StatusCode, Is.EqualTo(HttpStatusCode.OK), await save.Content.ReadAsStringAsync());
    }

    private string CreateOwnerAuthCookie()
    {
        var identity = new Identity([])
        {
            UserIdentifier = new UserIdentifier("1"),
            AccessTier = AccessTier.Owner,
            AccessToken = new AccessToken("token"),
            ServerIdentifier = new ServerIdentifier("server"),
            Username = new Username("owner"),
            DisplayName = new DisplayName("Owner"),
            Email = new Email("owner@example.com"),
            SessionId = "session",
            SessionExpiresAt = DateTimeOffset.UtcNow.AddDays(1)
        };
        var principal = new ClaimsPrincipal(new ClaimsIdentity(identity.AsClaims(), CookieAuthenticationDefaults.AuthenticationScheme));
        var options = _app.Services.GetRequiredService<IOptionsMonitor<CookieAuthenticationOptions>>()
            .Get(CookieAuthenticationDefaults.AuthenticationScheme);
        return options.TicketDataFormat.Protect(
            new AuthenticationTicket(principal, CookieAuthenticationDefaults.AuthenticationScheme));
    }

    /// <summary>Sends a request like the browser would: with its cookies, and echoing the CSRF cookie in the header.</summary>
    private static async Task<HttpResponseMessage> Send(HttpClient client, Dictionary<string, string> cookies,
        HttpMethod method, string url, string json = null)
    {
        var request = new HttpRequestMessage(method, url);
        request.Headers.Add("Cookie", string.Join("; ", cookies.Select(c => $"{c.Key}={c.Value}")));
        if (cookies.TryGetValue(Constants.CsrfHeaderName, out var token))
        {
            request.Headers.Add(Constants.CsrfHeaderName, Uri.UnescapeDataString(token));
        }
        if (json != null)
        {
            request.Content = new StringContent(json, Encoding.UTF8, "application/json");
        }

        var response = await client.SendAsync(request);
        if (response.Headers.TryGetValues("Set-Cookie", out var setCookies))
        {
            foreach (var setCookie in setCookies)
            {
                var pair = setCookie.Split(';')[0].Split('=', 2);
                cookies[pair[0]] = pair[1];
            }
        }
        return response;
    }
}
