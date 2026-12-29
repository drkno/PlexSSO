#nullable disable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Json;
using System.Threading.Tasks;
using System.Web;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Http;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.JsonWebTokens;
using NUnit.Framework;
using PlexSSO.Model;
using PlexSSO.Model.Internal;
using PlexSSO.Model.Types;

namespace PlexSSO.Test.Integration;

/// <summary>
/// Signs in to and out of a client configured the way Radarr and Sonarr configure theirs (AddOidc, TryAuthorize and
/// OidcBackchannelLogoutService in their Http/Authentication folder), over HTTP, to catch changes that break them.
/// </summary>
public class ArrOidcInteropTests
{
    private const string Login = "https://login.example.com";
    private const string Radarr = "https://radarr.example.com";
    private const string Uuid = "0123456789abcdef";

    private string _directory;
    private WebApplication _plexSso;
    private WebApplication _radarr;
    private string _oidcUser;
    private string _failure;
    private string _idToken;
    private string _accessToken;
    private string _logoutToken;
    private ClaimsPrincipal _signedInAs;
    private TaskCompletionSource<string> _backchannelSid;

    private async Task Start(string oidcUser, string sharedSubject = null, string minimumTier = "NormalUser")
    {
        _oidcUser = oidcUser;
        _backchannelSid = new TaskCompletionSource<string>();
        _directory = Directory.CreateTempSubdirectory("plexsso-test-").FullName;
        await File.WriteAllTextAsync(Path.Combine(_directory, "config.json"), JsonSerializer.Serialize(new
        {
            serverIdentifier = "server",
            cookieDomain = ".example.com",
            accessControls = new { radarr = new[] { new { path = "/", minimumAccessTier = minimumTier } } }
        }));
        await File.WriteAllTextAsync(Path.Combine(_directory, "oidc.config.json"), JsonSerializer.Serialize(new
        {
            issuer = Login,
            requirePkce = true,
            clients = new[]
            {
                new
                {
                    clientId = "radarr", clientSecret = "s3cret", sharedSubject,
                    redirectUris = new[] { $"{Radarr}/signin-oidc" },
                    postLogoutRedirectUris = new[] { $"{Radarr}/signout-callback-oidc" },
                    backchannelLogoutUri = $"{Radarr}/logout/backchannel"
                }
            }
        }));

        _plexSso = ProgramHost.BuildWebApplication(["--config", _directory], builder =>
        {
            builder.WebHost.UseTestServer();
            builder.Services.PostConfigure<CookieAuthenticationOptions>(CookieAuthenticationDefaults.AuthenticationScheme,
                options =>
                {
                    options.EventsType = null;
                    options.Events = new CookieAuthenticationEvents();
                });
            // Everything PlexSSO sends goes to the fake Radarr or nowhere: tests must not call plex.tv
            builder.Services.PostConfigureAll<HttpClientFactoryOptions>(options =>
                options.HttpMessageHandlerBuilderActions.Add(handler => handler.PrimaryHandler = new RadarrOnlyHandler(() => _radarr)));
        });
        await _plexSso.StartAsync();

        var radarr = WebApplication.CreateBuilder();
        radarr.WebHost.UseTestServer();
        radarr.Services.AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme)
            .AddCookie()
            .AddOpenIdConnect("Oidc", ConfigureLikeRadarr);
        _radarr = radarr.Build();
        _radarr.UseAuthentication();
        _radarr.MapGet("/login/sso", () => Results.Challenge(new AuthenticationProperties { RedirectUri = "/" }, ["Oidc"]));
        _radarr.MapGet("/logout", () => Results.SignOut(new AuthenticationProperties { RedirectUri = "/loggedout" }, ["Oidc"]));
        _radarr.MapPost("/logout/backchannel", BackchannelLogout);
        await _radarr.StartAsync();
    }

    private class RadarrOnlyHandler(Func<WebApplication> radarr) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, System.Threading.CancellationToken cancellationToken)
        {
            return request.RequestUri!.Host == new Uri(Radarr).Host
                ? new HttpMessageInvoker(radarr().GetTestServer().CreateHandler()).SendAsync(request, cancellationToken)
                : Task.FromResult(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable));
        }
    }

    private void ConfigureLikeRadarr(OpenIdConnectOptions options)
    {
        options.Authority = Login;
        options.ClientId = "radarr";
        options.ClientSecret = "s3cret";
        options.ResponseType = "code";
        options.ResponseMode = "query";
        options.BackchannelHttpHandler = _plexSso.GetTestServer().CreateHandler();
        options.Scope.Clear();
        options.Scope.Add("openid");
        options.Scope.Add("profile");
        options.Scope.Add("email");
        options.MapInboundClaims = false;
        options.GetClaimsFromUserInfoEndpoint = true;
        options.SaveTokens = true;
        options.CorrelationCookie.SameSite = SameSiteMode.Lax;
        options.NonceCookie.SameSite = SameSiteMode.Lax;
        options.Events.OnUserInformationReceived = context =>
        {
            var user = context.User.RootElement;
            var identifiers = new List<string> { user.GetProperty("sub").GetString() };
            if (user.TryGetProperty("email_verified", out var verified) && verified.ValueKind == JsonValueKind.True)
            {
                identifiers.Add(user.GetProperty("email").GetString());
            }
            if (!identifiers.Contains(_oidcUser, StringComparer.OrdinalIgnoreCase))
            {
                context.Fail("User is not authorized to access this application");
            }
            return Task.CompletedTask;
        };
        options.Events.OnTicketReceived = context =>
        {
            _signedInAs = context.Principal;
            _idToken = context.Properties!.GetTokenValue("id_token");
            _accessToken = context.Properties!.GetTokenValue("access_token");
            context.Properties!.StoreTokens(context.Properties.GetTokens().Where(token => token.Name == "id_token").ToArray());
            return Task.CompletedTask;
        };
        options.Events.OnRemoteFailure = context =>
        {
            _failure = context.Failure!.Message;
            context.HandleResponse();
            context.Response.Redirect("/login?ssoFailed=true");
            return Task.CompletedTask;
        };
    }

    private async Task<IResult> BackchannelLogout(HttpContext context, IOptionsMonitor<OpenIdConnectOptions> monitor)
    {
        var options = monitor.Get("Oidc");
        var configuration = await options.ConfigurationManager!.GetConfigurationAsync(context.RequestAborted);
        var parameters = options.TokenValidationParameters.Clone();
        parameters.ValidIssuer = configuration.Issuer;
        parameters.ValidAudience = options.ClientId;
        parameters.IssuerSigningKeys = configuration.SigningKeys;
        parameters.RequireExpirationTime = false;
        _logoutToken = (await context.Request.ReadFormAsync())["logout_token"];
        var result = await new JsonWebTokenHandler().ValidateTokenAsync(_logoutToken, parameters);
        if (!result.IsValid)
        {
            _backchannelSid.TrySetException(result.Exception);
            return Results.BadRequest();
        }
        var token = (JsonWebToken)result.SecurityToken;
        var valid = token.TryGetPayloadValue<long>("iat", out _)
                    && !token.TryGetPayloadValue<object>("nonce", out _)
                    && token.GetPayloadValue<JsonElement>("events")
                        .GetProperty("http://schemas.openid.net/event/backchannel-logout").ValueKind == JsonValueKind.Object;
        _backchannelSid.TrySetResult(valid ? token.GetPayloadValue<string>("sid") : null);
        return Results.Ok();
    }

    [TearDown]
    public async Task TearDown()
    {
        await _radarr.DisposeAsync();
        await _plexSso.StopAsync();
        await _plexSso.DisposeAsync();
        Directory.Delete(_directory, true);
    }

    /// <summary>One user's browser: follows redirects by hand, keeping each site's cookies.</summary>
    private class Browser(ArrOidcInteropTests test, string plexUuid)
    {
        private readonly Dictionary<string, string> _cookies = new()
        {
            [Constants.CookieName] = test.CreatePlexSsoCookie(plexUuid)
        };

        public void Forget(string name) => _cookies.Remove(name);

        public string Cookie(string name) => _cookies.GetValueOrDefault(name);

        public async Task<HttpResponseMessage> Send(HttpMethod method, string url, string csrfToken = null, string form = null)
        {
            var site = url.StartsWith(Login) ? test._plexSso : test._radarr;
            var request = new HttpRequestMessage(method, url);
            request.Headers.Add("Cookie", string.Join("; ", _cookies.Select(c => $"{c.Key}={c.Value}")));
            if (csrfToken != null)
            {
                request.Headers.Add(Constants.CsrfHeaderName, csrfToken);
            }
            if (form != null)
            {
                request.Content = new StringContent(form, System.Text.Encoding.UTF8, "application/x-www-form-urlencoded");
            }
            var response = await new HttpMessageInvoker(site.GetTestServer().CreateHandler()).SendAsync(request, default);
            if (response.Headers.TryGetValues("Set-Cookie", out var setCookies))
            {
                foreach (var pair in setCookies.Select(c => c.Split(';')[0].Split('=', 2)))
                {
                    _cookies[pair[0]] = pair[1];
                }
            }
            return response;
        }

        public Task<HttpResponseMessage> Get(string url) => Send(HttpMethod.Get, url);

        public async Task<string> SignIn()
        {
            var challenge = await Get($"{Radarr}/login/sso");
            var authorize = await Get(challenge.Headers.Location!.AbsoluteUri);
            Assert.That(authorize.StatusCode, Is.EqualTo(HttpStatusCode.Redirect), await authorize.Content.ReadAsStringAsync());
            return (await Get(authorize.Headers.Location!.AbsoluteUri)).Headers.Location!.ToString();
        }
    }

    private string CreatePlexSsoCookie(string uuid)
    {
        var identity = new Identity([])
        {
            UserIdentifier = new UserIdentifier(uuid),
            AccessTier = AccessTier.NormalUser,
            AccessToken = new AccessToken("token-" + uuid),
            ServerIdentifier = new ServerIdentifier("server"),
            Username = new Username("user-" + uuid),
            DisplayName = new DisplayName("User"),
            Email = new Email("user@example.com")
        };
        var options = _plexSso.Services.GetRequiredService<IOptionsMonitor<CookieAuthenticationOptions>>()
            .Get(CookieAuthenticationDefaults.AuthenticationScheme);
        return options.TicketDataFormat.Protect(new AuthenticationTicket(
            new ClaimsPrincipal(new ClaimsIdentity(identity.AsClaims(), CookieAuthenticationDefaults.AuthenticationScheme)),
            CookieAuthenticationDefaults.AuthenticationScheme));
    }

    [Test]
    public async Task OidcUserIsTheirPlexUuid_SignsIn()
    {
        await Start(Uuid);

        Assert.That(await new Browser(this, Uuid).SignIn(), Is.EqualTo("/"), _failure);
    }

    [Test]
    public async Task AnotherPlexUser_IsRejectedByRadarr()
    {
        await Start(Uuid);

        Assert.That(await new Browser(this, "someone-else").SignIn(), Does.Contain("ssoFailed"));
    }

    [Test]
    public async Task UnconfirmedEmail_IsNotAccepted()
    {
        // plex.tv is unreachable in this test, so the address can't be confirmed
        await Start("user@example.com");

        Assert.That(await new Browser(this, Uuid).SignIn(), Does.Contain("ssoFailed"));
    }

    [Test]
    public async Task SharedIdentity_SignsInEveryone_AsTheSameUser()
    {
        await Start("household", sharedSubject: "household");

        foreach (var user in new[] { Uuid, "someone-else" })
        {
            Assert.That(await new Browser(this, user).SignIn(), Is.EqualTo("/"), _failure);
            Assert.That(_signedInAs.FindFirst("sub")!.Value, Is.EqualTo("household"));
            Assert.That(_signedInAs.Claims.Select(c => c.Value), Has.None.Contains(user));
        }
    }

    [Test]
    public async Task SharedIdentity_StillAppliesAccessRules()
    {
        await Start("household", sharedSubject: "household", minimumTier: "Owner");

        Assert.That(await new Browser(this, Uuid).SignIn(), Does.Contain("ssoFailed"));
        Assert.That(_failure, Does.Contain("access_denied"));
    }

    [TestCase(false)]
    [TestCase(true)]
    public async Task SigningOutOfRadarr_SignsOutOfPlexSso_AndEndsTheRadarrSession(bool plexSsoSessionExpired)
    {
        await Start("household", sharedSubject: "household");
        var browser = new Browser(this, Uuid);
        await browser.SignIn();
        if (plexSsoSessionExpired)
        {
            browser.Forget(Constants.CookieName);
        }

        // Radarr sends the browser to the end_session_endpoint, which hands over to the sign-out page
        var endSession = (await browser.Get($"{Radarr}/logout")).Headers.Location!;
        Assert.That(endSession.AbsoluteUri, Does.StartWith($"{Login}/oidc/logout?"));
        var page = (await browser.Get(endSession.AbsoluteUri)).Headers.Location!.ToString();
        Assert.That(page, Does.StartWith("/sso/logout#"));

        // What the sign-out page does
        var parameters = page.Split('#', 2)[1];
        var request = await (await browser.Send(HttpMethod.Post, $"{Login}/oidc/logout/request", form: parameters)).Content
            .ReadFromJsonAsync<JsonElement>();
        Assert.That(request.GetProperty("confirmed").GetBoolean(), Is.EqualTo(!plexSsoSessionExpired));
        Assert.That(request.GetProperty("nobodySignedIn").GetBoolean(), Is.EqualTo(plexSsoSessionExpired));
        Assert.That(request.GetProperty("redirectUri").GetString(), Does.StartWith($"{Radarr}/signout-callback-oidc?state="));
        var signOut = await browser.Send(HttpMethod.Post, $"{Login}/api/v2/logout",
            HttpUtility.UrlDecode(browser.Cookie(Constants.CsrfHeaderName)));
        Assert.That(signOut.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        Assert.That(browser.Cookie(Constants.CookieName), Is.Null.Or.Empty);
        // The CSRF token is tied to who is signed in, so get a new one
        await browser.Get($"{Login}/api/v2/healthcheck");
        var endSessions = await browser.Send(HttpMethod.Post, $"{Login}/oidc/logout/session",
            HttpUtility.UrlDecode(browser.Cookie(Constants.CsrfHeaderName)), parameters);
        Assert.That(endSessions.StatusCode, Is.EqualTo(HttpStatusCode.NoContent));
        Assert.That((await browser.Send(HttpMethod.Post, $"{Login}/oidc/logout/session", form: parameters)).StatusCode,
            Is.EqualTo(HttpStatusCode.BadRequest), "must need a CSRF token");

        Assert.That(await _backchannelSid.Task.WaitAsync(TimeSpan.FromSeconds(10)),
            Is.EqualTo(_signedInAs.FindFirst("sid")!.Value));
        var loggedOut = await browser.Get(request.GetProperty("redirectUri").GetString());
        Assert.That(loggedOut.Headers.Location!.ToString(), Is.EqualTo("/loggedout"));

        // They share a key, issuer and audience, but only the access token is for reading user info
        Assert.That(await GetUserInfoStatus(_accessToken), Is.EqualTo(HttpStatusCode.OK));
        Assert.That(await GetUserInfoStatus(_idToken), Is.Not.EqualTo(HttpStatusCode.OK));
        Assert.That(await GetUserInfoStatus(_logoutToken), Is.Not.EqualTo(HttpStatusCode.OK));
    }

    private async Task<HttpStatusCode> GetUserInfoStatus(string bearerToken)
    {
        using var client = _plexSso.GetTestClient();
        client.DefaultRequestHeaders.Authorization = new("Bearer", bearerToken);
        return (await client.GetAsync("/oidc/userinfo")).StatusCode;
    }
}
