#nullable disable
using System.IO;
using System.Net.Http;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;
using NUnit.Framework;
using PlexSSO.Service.Config;

namespace PlexSSO.Test.Integration;

public class OidcTokenValidationTests
{
    private string _directory;
    private WebApplication _app;

    [SetUp]
    public async Task Setup()
    {
        _directory = Directory.CreateTempSubdirectory("plexsso-test-").FullName;
        _app = ProgramHost.BuildWebApplication(["--config", _directory], builder => builder.WebHost.UseTestServer());
        await _app.StartAsync();
    }

    [TearDown]
    public async Task TearDown()
    {
        await _app.StopAsync();
        await _app.DisposeAsync();
        Directory.Delete(_directory, true);
    }

    [Test]
    public void Issuer_IsCheckedAgainstTheCurrentConfiguration()
    {
        var parameters = _app.Services.GetRequiredService<IOptionsMonitor<JwtBearerOptions>>()
            .Get(JwtBearerDefaults.AuthenticationScheme).TokenValidationParameters;
        string Validate(string issuer) => parameters.IssuerValidator(issuer, null, parameters);

        Assert.That(Validate("https://any.example.com"), Is.EqualTo("https://any.example.com"));

        // As the admin panel does
        _app.Services.GetRequiredService<IConfigurationService>()
            .ReplacePluginConfigJson("oidc", new JsonObject { ["issuer"] = "https://login.example.com/" });
        Assert.That(Validate("https://login.example.com"), Is.EqualTo("https://login.example.com"));
        Assert.That(() => Validate("https://any.example.com"), Throws.InstanceOf<SecurityTokenInvalidIssuerException>());
        Assert.That(() => Validate(null), Throws.InstanceOf<SecurityTokenInvalidIssuerException>());
    }

    [Test]
    public void SigningKeyGeneration_SurvivesAPartialUpdate()
    {
        var configuration = _app.Services.GetRequiredService<IConfigurationService>();

        configuration.ReplacePluginConfigJson("oidc", new JsonObject { ["enabled"] = true });

        Assert.That(configuration.GetPluginConfigJson("oidc")!["signingKeyGeneration"]!.GetValue<int>(), Is.EqualTo(1));
    }

    [TestCase("PlexSSO.Deluge")]
    [TestCase("PlexSSO.Ombi")]
    [TestCase("PlexSSO.Overseerr")]
    [TestCase("PlexSSO.Tautulli")]
    public void ServiceClients_DoNotFollowRedirectsShareCookiesOrPinConnections(string name)
    {
        HttpMessageHandler handler = _app.Services.GetRequiredService<IHttpMessageHandlerFactory>().CreateHandler(name);
        while (handler is DelegatingHandler outer)
        {
            handler = outer.InnerHandler;
        }

        var sockets = (SocketsHttpHandler)handler;
        Assert.That(sockets.AllowAutoRedirect, Is.False);
        Assert.That(sockets.UseCookies, Is.False);
        Assert.That(sockets.PooledConnectionLifetime, Is.LessThan(System.TimeSpan.FromMinutes(10)).And.GreaterThan(System.TimeSpan.Zero));
    }
}
