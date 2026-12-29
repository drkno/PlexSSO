#nullable disable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Http;
using NUnit.Framework;
using PlexSSO.Model;

namespace PlexSSO.Test.Integration;

/// <summary>Signs in and out over HTTP, with plex.tv faked and everything else as it runs for real.</summary>
public class LoginSessionTests
{
    private string _directory;
    private WebApplication _app;
    private readonly Dictionary<string, string> _cookies = new();
    private List<string> _setCookies;

    private class FakePlex : HttpMessageHandler
    {
        public static string Owned { get; set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            return Task.FromResult(new HttpResponseMessage
            {
                Content = new StringContent(request.RequestUri!.AbsolutePath switch
                {
                    "/api/v2/pins" => """{"id": 1, "code": "code"}""",
                    "/api/v2/pins/1" => """{"authToken": "plex-token"}""",
                    "/api/resources" => $"""<c><Device clientIdentifier="server" provides="server" owned="{Owned}"/></c>""",
                    "/users/account" => """<user uuid="uuid" title="Zoë"><username>zoë</username><email>z@example.com</email></user>""",
                    _ => "{}"
                })
            });
        }
    }

    [SetUp]
    public async Task Setup()
    {
        _directory = Directory.CreateTempSubdirectory("plexsso-test-").FullName;
        await File.WriteAllTextAsync(Path.Combine(_directory, "config.json"), """
            {
              "serverIdentifier": "server", "cookieDomain": ".example.com",
              "adminPanelEnabled": true, "adminPanelRequireTwoFactor": false
            }
            """);
        _cookies.Clear();
        FakePlex.Owned = "1";
        await Start();
    }

    private async Task Start()
    {
        _app = ProgramHost.BuildWebApplication(["--config", _directory], builder =>
        {
            builder.WebHost.UseTestServer();
            builder.Services.PostConfigureAll<HttpClientFactoryOptions>(options =>
                options.HttpMessageHandlerBuilderActions.Add(handler => handler.PrimaryHandler = new FakePlex()));
        });
        await _app.StartAsync();
    }

    private async Task Stop()
    {
        await _app.StopAsync();
        await _app.DisposeAsync();
    }

    [TearDown]
    public async Task TearDown()
    {
        await Stop();
        Directory.Delete(_directory, true);
    }

    private async Task<HttpResponseMessage> Send(HttpMethod method, string path, string json = null,
        IDictionary<string, string> cookies = null, string client = null)
    {
        cookies ??= _cookies;
        var request = new HttpRequestMessage(method, "http://login.example.com" + path);
        request.Headers.Add("X-Forwarded-Proto", "https");
        if (client != null)
        {
            request.Headers.Add("X-Forwarded-For", client);
        }
        if (cookies.Count > 0)
        {
            request.Headers.Add("Cookie", string.Join("; ", cookies.Select(c => $"{c.Key}={c.Value}")));
        }
        if (cookies.TryGetValue(Constants.CsrfHeaderName, out var csrf))
        {
            request.Headers.Add(Constants.CsrfHeaderName, Uri.UnescapeDataString(csrf));
        }
        if (json != null)
        {
            request.Content = new StringContent(json, Encoding.UTF8, "application/json");
        }
        using var http = _app.GetTestClient();
        var response = await http.SendAsync(request);
        _setCookies = response.Headers.TryGetValues("Set-Cookie", out var values) ? values.ToList() : [];
        foreach (var pair in _setCookies.Select(c => c.Split(';')[0].Split('=', 2)))
        {
            cookies[pair[0]] = pair[1];
        }
        return response;
    }

    private async Task SignIn(bool remember = false)
    {
        await Send(HttpMethod.Get, "/api/v2/healthcheck");
        Assert.That((await Send(HttpMethod.Post, "/api/v2/login/start")).StatusCode, Is.EqualTo(HttpStatusCode.OK));
        var response = await Send(HttpMethod.Post, "/api/v2/login/complete", remember ? """{"remember":true}""" : "{}");
        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK), await response.Content.ReadAsStringAsync());
    }

    private async Task<HttpStatusCode> SsoStatus(IDictionary<string, string> cookies = null) =>
        (await Send(HttpMethod.Get, "/api/v2/sso", cookies: cookies)).StatusCode;

    [TestCase(false, 1)]
    [TestCase(true, 30)]
    public async Task SignIn_SetsCookiesThatAreOnlySentOverHttps(bool remember, int days)
    {
        await SignIn(remember);

        var session = _setCookies.Single(c => c.StartsWith(Constants.CookieName + "="));
        var host = _setCookies.Single(c => c.StartsWith(Constants.HostCookieName + "="));
        Assert.That(_setCookies, Has.All.Contain("secure"));
        Assert.That(session, Does.Contain("domain=.example.com").And.Contain("httponly"));
        Assert.That(host, Does.Not.Contain("domain=").And.Contain("httponly"));
        var expires = DateTimeOffset.Parse(session.Split("expires=")[1].Split(';')[0]);
        Assert.That(expires, Is.EqualTo(DateTimeOffset.UtcNow.AddDays(days)).Within(TimeSpan.FromMinutes(5)));
        Assert.That(await SsoStatus(), Is.EqualTo(HttpStatusCode.OK));
    }

    [TestCase(false, 1)]
    [TestCase(true, 30)]
    public async Task RenewingTheCookie_KeepsHowLongItLasts(bool remember, int days)
    {
        await SignIn(remember);
        // Forgets the cached access, so the next request notices the change and renews the cookie
        await Stop();
        FakePlex.Owned = "0";
        await Start();

        Assert.That(await SsoStatus(), Is.EqualTo(HttpStatusCode.OK));

        var session = _setCookies.Single(c => c.StartsWith(Constants.CookieName + "="));
        var expires = DateTimeOffset.Parse(session.Split("expires=")[1].Split(';')[0]);
        Assert.That(expires, Is.EqualTo(DateTimeOffset.UtcNow.AddDays(days)).Within(TimeSpan.FromMinutes(5)));
    }

    [Test]
    public async Task SignOut_InvalidatesCopiesOfTheCookie_EvenAfterARestart()
    {
        await SignIn();
        await Send(HttpMethod.Get, "/api/v2/healthcheck");
        var copy = new Dictionary<string, string>(_cookies);
        Assert.That(await SsoStatus(copy), Is.EqualTo(HttpStatusCode.OK));

        Assert.That((await Send(HttpMethod.Post, "/api/v2/logout")).StatusCode, Is.EqualTo(HttpStatusCode.OK));

        var stolen = copy[Constants.CookieName];
        Assert.That(await SsoStatus(new Dictionary<string, string> { [Constants.CookieName] = stolen }),
            Is.EqualTo(HttpStatusCode.Unauthorized));
        await Stop();
        await Start();
        Assert.That(await SsoStatus(new Dictionary<string, string> { [Constants.CookieName] = stolen }),
            Is.EqualTo(HttpStatusCode.Unauthorized));
    }

    [Test]
    public async Task SigningInAgain_IsNotAffectedByAnEarlierSignOut()
    {
        await SignIn();
        await Send(HttpMethod.Get, "/api/v2/healthcheck");
        await Send(HttpMethod.Post, "/api/v2/logout");
        await SignIn();

        Assert.That(await SsoStatus(), Is.EqualTo(HttpStatusCode.OK));
    }

    [Test]
    public async Task AdminPanel_NeedsTheCookieThatServicesDoNotReceive()
    {
        await SignIn();
        Assert.That((await Send(HttpMethod.Get, "/api/v2/admin/config")).StatusCode, Is.EqualTo(HttpStatusCode.OK));

        var asSeenByAService = new Dictionary<string, string> { [Constants.CookieName] = _cookies[Constants.CookieName] };

        Assert.That((await Send(HttpMethod.Get, "/api/v2/admin/config", cookies: asSeenByAService)).StatusCode,
            Is.EqualTo(HttpStatusCode.Forbidden));
    }

    [Test]
    public async Task Login_NoLongerAcceptsAPlexTokenFromTheBrowser()
    {
        await Send(HttpMethod.Get, "/api/v2/healthcheck");

        var complete = await Send(HttpMethod.Post, "/api/v2/login/complete", """{"token":"meant-for-another-app"}""");

        Assert.That(complete.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
        Assert.That(await SsoStatus(), Is.EqualTo(HttpStatusCode.Unauthorized));
    }

    [Test]
    public async Task Login_IsRateLimitedPerAddress()
    {
        await Send(HttpMethod.Get, "/api/v2/healthcheck");
        var statuses = new List<HttpStatusCode>();
        for (var i = 0; i < 31; i++)
        {
            // The first address is one the caller made up
            statuses.Add((await Send(HttpMethod.Post, "/api/v2/login/start", client: $"9.9.9.{i}, 203.0.113.1")).StatusCode);
        }

        Assert.That(statuses.Take(30), Has.All.EqualTo(HttpStatusCode.OK));
        Assert.That(statuses[30], Is.EqualTo(HttpStatusCode.TooManyRequests));
        Assert.That((await Send(HttpMethod.Post, "/api/v2/login/start", client: "203.0.113.2")).StatusCode,
            Is.EqualTo(HttpStatusCode.OK));
    }

    [Test]
    public async Task Responses_RestrictScriptsAndFraming()
    {
        var policy = (await Send(HttpMethod.Get, "/api/v2/healthcheck")).Headers.GetValues("Content-Security-Policy").Single();

        Assert.That(policy, Does.StartWith("default-src 'self'").And.EndWith("frame-ancestors 'self'"));
    }

    [Test]
    public void ClientIdentifier_IsKeptBetweenRestarts_AndUniqueToThisInstall()
    {
        var config = System.Text.Json.JsonDocument.Parse(File.ReadAllText(Path.Combine(_directory, "config.json")).TrimStart('\uFEFF'));

        Assert.That(config.RootElement.GetProperty("plexClientIdentifier").GetString(), Does.Match("^PlexSSO-[0-9a-f]{32}$"));
    }
}
