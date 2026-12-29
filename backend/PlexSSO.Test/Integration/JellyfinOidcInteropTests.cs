#nullable disable
using System;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Security.Claims;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Duende.IdentityModel.OidcClient;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Http;
using Microsoft.Extensions.Options;
using NUnit.Framework;
using PlexSSO.Model;
using PlexSSO.Model.Internal;
using PlexSSO.Model.Types;

namespace PlexSSO.Test.Integration;

/// <summary>
/// Signs in with the library Jellyfin's SSO plugin uses, set up the way the plugin does, and applies the role settings
/// recommended in docs/jellyfin.md the way it does: each claim whose type is roleClaim is one role.
/// </summary>
public class JellyfinOidcInteropTests
{
    private const string Login = "https://login.example.com";
    private const string Callback = "https://jellyfin.example.com/sso/OID/redirect/plexsso";
    private const string RoleClaim = "roles";
    private static readonly string[] Roles = ["NormalUser"];
    private static readonly string[] AdminRoles = ["Owner"];

    private string _directory;
    private WebApplication _plexSso;

    private class Offline : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            throw new HttpRequestException("Tests must not call plex.tv");
    }

    [SetUp]
    public async Task SetUp()
    {
        _directory = Directory.CreateTempSubdirectory("plexsso-test-").FullName;
        await File.WriteAllTextAsync(Path.Combine(_directory, "config.json"),
            JsonSerializer.Serialize(new { serverIdentifier = "server", cookieDomain = ".example.com" }));
        await File.WriteAllTextAsync(Path.Combine(_directory, "oidc.config.json"), JsonSerializer.Serialize(new
        {
            issuer = Login,
            requirePkce = true,
            clients = new[] { new { clientId = "jellyfin", clientSecret = "s3cret", redirectUris = new[] { Callback } } }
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
            builder.Services.PostConfigureAll<HttpClientFactoryOptions>(options =>
                options.HttpMessageHandlerBuilderActions.Add(handler => handler.PrimaryHandler = new Offline()));
        });
        await _plexSso.StartAsync();
    }

    [TearDown]
    public async Task TearDown()
    {
        await _plexSso.DisposeAsync();
        Directory.Delete(_directory, true);
    }

    private string CreatePlexSsoCookie(AccessTier tier)
    {
        var identity = new Identity([])
        {
            UserIdentifier = new UserIdentifier("0123456789abcdef"),
            AccessTier = tier,
            AccessToken = new AccessToken("token"),
            ServerIdentifier = new ServerIdentifier("server"),
            Username = new Username("pat"),
            DisplayName = new DisplayName("Pat"),
            Email = new Email("pat@example.com")
        };
        var options = _plexSso.Services.GetRequiredService<IOptionsMonitor<CookieAuthenticationOptions>>()
            .Get(CookieAuthenticationDefaults.AuthenticationScheme);
        return options.TicketDataFormat.Protect(new AuthenticationTicket(
            new ClaimsPrincipal(new ClaimsIdentity(identity.AsClaims(), CookieAuthenticationDefaults.AuthenticationScheme)),
            CookieAuthenticationDefaults.AuthenticationScheme));
    }

    private async Task<LoginResult> SignIn(AccessTier tier, bool loadProfile)
    {
        var client = new OidcClient(new OidcClientOptions
        {
            Authority = Login,
            ClientId = "jellyfin",
            ClientSecret = "s3cret",
            RedirectUri = Callback,
            Scope = "openid profile",
            LoadProfile = loadProfile,
            HttpClientFactory = _ => _plexSso.GetTestClient()
        });
        var state = await client.PrepareLoginAsync();
        Assert.That(state.IsError, Is.False, state.Error);

        var request = new HttpRequestMessage(HttpMethod.Get, state.StartUrl);
        request.Headers.Add("Cookie", $"{Constants.CookieName}={CreatePlexSsoCookie(tier)}");
        var response = await new HttpMessageInvoker(_plexSso.GetTestServer().CreateHandler()).SendAsync(request, default);

        Assert.That(response.Headers.Location!.AbsoluteUri, Does.StartWith(Callback + "?"));
        return await client.ProcessResponseAsync(response.Headers.Location.Query, state);
    }

    [TestCase(AccessTier.Owner, true, true)]
    [TestCase(AccessTier.Owner, true, false)]
    [TestCase(AccessTier.HomeUser, false, true)]
    [TestCase(AccessTier.NormalUser, false, true)]
    [TestCase(AccessTier.NormalUser, false, false)]
    public async Task OnlyTheOwnerIsAnAdministrator(AccessTier tier, bool isAdministrator, bool loadProfile)
    {
        var result = await SignIn(tier, loadProfile);

        Assert.That(result.IsError, Is.False, $"{result.Error} {result.ErrorDescription}");
        var roles = result.User.Claims.Where(c => c.Type == RoleClaim).Select(c => c.Value).ToArray();
        Assert.That(roles.Any(Roles.Contains), Is.True, "allowed in");
        Assert.That(roles.Any(AdminRoles.Contains), Is.EqualTo(isAdministrator), "administrator");
        Assert.That(result.User.FindFirst("preferred_username")?.Value, Is.EqualTo("pat"));
        // Not asked for, and Jellyfin has no use for it
        Assert.That(result.User.FindFirst("email"), Is.Null);
    }

    [Test]
    public async Task UsersWithoutAccess_CannotSignIn()
    {
        var result = await SignIn(AccessTier.NoAccess, true);

        Assert.That(result.IsError, Is.True);
        Assert.That(result.Error, Does.Contain("access_denied"));
        Assert.That(result.User, Is.Null);
    }
}
