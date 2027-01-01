#nullable disable
using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging;
using NSubstitute;
using NUnit.Framework;
using PlexSSO.Model.Internal;
using PlexSSO.Model.Types;
using PlexSSO.Service.PlexClient;
using PlexSSO.Test.Service.Config;

namespace PlexSSO.Test.Service;

public class PlexHttpClientTest
{
    private readonly ServerIdentifier _server = new("server");
    private readonly AccessToken _token = new("plex-secret-token");
    private FakePlex _plex;
    private PlexSsoConfig _config;
    private MemoryCache _cache;
    private List<string> _log;
    private PlexHttpClient _client;

    private class FakePlex : HttpMessageHandler
    {
        public Dictionary<string, string> Responses { get; } = new();
        public List<HttpRequestMessage> Requests { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add(request);
            return Task.FromResult(Responses.TryGetValue(request.RequestUri!.AbsolutePath, out var body)
                ? new HttpResponseMessage { Content = new StringContent(body) }
                : new HttpResponseMessage(HttpStatusCode.NotFound));
        }
    }

    private class ListLogger(List<string> log) : ILogger<PlexHttpClient>
    {
        public IDisposable BeginScope<TState>(TState state) => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception exception,
            Func<TState, Exception, string> formatter) => log.Add(formatter(state, exception) + exception);
    }

    [SetUp]
    public void Setup()
    {
        _plex = new FakePlex();
        _plex.Responses["/users/account"] = "<user uuid=\"owner-uuid\" title=\"Owner\"><username>owner</username></user>";
        _config = new PlexSsoConfig { PlexClientIdentifier = "this-install" };
        _cache = new MemoryCache(new MemoryCacheOptions());
        _log = [];
        var factory = Substitute.For<IHttpClientFactory>();
        factory.CreateClient(Arg.Any<string>()).Returns(new HttpClient(_plex, false));
        _client = new PlexHttpClient(new ListLogger(_log), factory, new TestConfigurationService(_config), _cache);
    }

    [TearDown]
    public void TearDown()
    {
        _cache.Dispose();
        _plex.Dispose();
    }

    private void SetDevice(string attributes) =>
        _plex.Responses["/api/resources"] = $"<MediaContainer><Device clientIdentifier=\"server\" {attributes}/></MediaContainer>";

    [TestCase("provides=\"server\" owned=\"1\"", AccessTier.Owner)]
    [TestCase("provides=\"client, Server\" owned=\"0\" home=\"1\"", AccessTier.HomeUser)]
    [TestCase("provides=\"server\"", AccessTier.NormalUser)]
    // Anyone can give a player of their own the server's identifier
    [TestCase("provides=\"player\" owned=\"1\"", AccessTier.NoAccess)]
    [TestCase("provides=\"client,pubsub-player,not-a-server\" owned=\"1\"", AccessTier.NoAccess)]
    [TestCase("provides=\"\" owned=\"1\"", AccessTier.NoAccess)]
    [TestCase("owned=\"1\"", AccessTier.NoAccess)]
    public async Task GetAccessTier_OnlyTrustsServers(string device, AccessTier expected)
    {
        SetDevice(device);

        Assert.That(await _client.GetAccessTier(_server, _token), Is.EqualTo(expected));
    }

    [TestCase("OWNER-uuid", "owned=\"1\"", AccessTier.Owner)]
    [TestCase("someone-else", "owned=\"1\"", AccessTier.NoAccess)]
    [TestCase("someone-else", "owned=\"0\"", AccessTier.NormalUser)]
    public async Task GetAccessTier_WithOwnerIdentifier_OnlyThatAccountIsOwner(string owner, string device, AccessTier expected)
    {
        _config.OwnerIdentifier = owner;
        SetDevice("provides=\"server\" " + device);

        Assert.That(await _client.GetAccessTier(_server, _token), Is.EqualTo(expected));
    }

    [Test]
    public async Task GetAccessTier_RemembersTheAccountIdOfTheConfiguredOwnerOnly()
    {
        SetDevice("provides=\"server\" owned=\"1\"");
        _plex.Responses["/api/v2/user"] = "{\"id\": 7, \"uuid\": \"owner-uuid\"}";

        _config.OwnerIdentifier = "someone-else";
        await _client.GetAccessTier(_server, _token);
        Assert.That(_config.OwnerAccountId, Is.Null);

        _config.OwnerIdentifier = "OWNER-uuid";
        Assert.That(await _client.GetAccessTier(_server, _token), Is.EqualTo(AccessTier.Owner));
        Assert.That(_config.OwnerAccountId, Is.EqualTo(7));
    }

    [TestCase("{\"clientIdentifier\": \"server\", \"ownerId\": 7}", AccessTier.NormalUser)]
    // Someone else's server, set up with the same identifier
    [TestCase("{\"clientIdentifier\": \"server\", \"ownerId\": 8}", AccessTier.NoAccess)]
    [TestCase("{\"clientIdentifier\": \"server\", \"ownerId\": 8}, {\"clientIdentifier\": \"server\", \"ownerId\": 7}", AccessTier.NormalUser)]
    [TestCase("{\"clientIdentifier\": \"server\", \"ownerId\": 8}, {\"clientIdentifier\": \"other\", \"ownerId\": 7}", AccessTier.NoAccess)]
    [TestCase("{\"clientIdentifier\": \"server\", \"ownerId\": null}", AccessTier.NormalUser)]
    // Empty resources list must fail closed, never vacuously pass
    [TestCase("", AccessTier.NoAccess)]
    // Player/client device with the same clientIdentifier must not count as a server
    [TestCase("{\"clientIdentifier\": \"server\", \"ownerId\": 7, \"provides\": \"player\"}", AccessTier.NoAccess)]
    public async Task GetAccessTier_SharedServer_MustBelongToTheConfiguredOwner(string resources, AccessTier expected)
    {
        _config.OwnerIdentifier = "owner-uuid";
        _config.OwnerAccountId = 7;
        SetDevice("provides=\"server\" owned=\"0\"");
        _plex.Responses["/api/v2/resources"] = $"[{resources}]";

        Assert.That(await _client.GetAccessTier(_server, _token), Is.EqualTo(expected));
    }

    [Test]
    public async Task GetAccessTier_SpoofedHomeServerCannotEscalateNormalUserToHomeUser()
    {
        _config.OwnerIdentifier = "owner-uuid";
        _config.OwnerAccountId = 7;
        // Attacker's spoofed server appears first in /api/resources XML with home="1"
        _plex.Responses["/api/resources"] =
            "<MediaContainer>" +
            "<Device clientIdentifier=\"server\" provides=\"server\" owned=\"0\" home=\"1\" />" +
            "<Device clientIdentifier=\"server\" provides=\"server\" owned=\"0\" home=\"0\" />" +
            "</MediaContainer>";
        // /api/v2/resources reveals ownerId=7's real server has home=false while attacker's (ownerId=8) has home=true
        _plex.Responses["/api/v2/resources"] =
            "[{\"clientIdentifier\": \"server\", \"provides\": \"server\", \"ownerId\": 8, \"home\": true}," +
            " {\"clientIdentifier\": \"server\", \"provides\": \"server\", \"ownerId\": 7, \"home\": false}]";

        Assert.That(await _client.GetAccessTier(_server, _token), Is.EqualTo(AccessTier.NormalUser));
    }

    [TestCase("owner-uuid", AccessTier.NormalUser)]
    [TestCase(null, AccessTier.HomeUser)]
    public async Task GetAccessTier_HomeUser_NeedsTheOwnerToBeKnownIfConfigured(string owner, AccessTier expected)
    {
        _config.OwnerIdentifier = owner;
        SetDevice("provides=\"server\" home=\"1\"");

        Assert.That(await _client.GetAccessTier(_server, _token), Is.EqualTo(expected));
    }

    [TestCase("home=\"1\"", "home=\"0\"", AccessTier.NormalUser)]
    [TestCase("home=\"0\"", "home=\"1\"", AccessTier.NormalUser)]
    [TestCase("home=\"0\"", "owned=\"1\"", AccessTier.Owner)]
    public async Task GetAccessTier_SeveralServersWithTheIdentifier_DoesNotDependOnTheirOrder(string first, string second, AccessTier expected)
    {
        _plex.Responses["/api/resources"] =
            $"<c><Device clientIdentifier=\"server\" provides=\"server\" {first}/><Device clientIdentifier=\"server\" provides=\"server\" {second}/></c>";

        Assert.That(await _client.GetAccessTier(_server, _token), Is.EqualTo(expected));
    }

    [Test]
    public async Task GetAccessTier_WhenWhoSharedTheServerCannotBeChecked_IsAFailure()
    {
        _config.OwnerIdentifier = "owner-uuid";
        _config.OwnerAccountId = 7;
        SetDevice("provides=\"server\" owned=\"0\"");

        Assert.That(await _client.GetAccessTier(_server, _token), Is.EqualTo(AccessTier.Failure));
    }

    [Test]
    public async Task GetAccessTier_WhenTheOwnerCannotBeChecked_IsAFailure()
    {
        _config.OwnerIdentifier = "owner-uuid";
        SetDevice("provides=\"server\" owned=\"1\"");
        _plex.Responses.Remove("/users/account");

        Assert.That(await _client.GetAccessTier(_server, _token), Is.EqualTo(AccessTier.Failure));
    }

    [Test]
    public async Task LoginPin_IsForThisInstallation()
    {
        _plex.Responses["/api/v2/pins"] = "{\"id\": 42, \"code\": \"a code\"}";
        _plex.Responses["/api/v2/pins/42"] = "{\"id\": 42, \"authToken\": null}";

        var pin = await _client.CreateLoginPin();
        Assert.That(_client.GetLoginUrl(pin), Is.EqualTo("https://app.plex.tv/auth/#!?clientID=this-install&code=a%20code"));
        Assert.That(await _client.GetLoginToken(pin), Is.Null);
        _plex.Responses["/api/v2/pins/42"] = "{\"id\": 42, \"authToken\": \"issued\"}";
        Assert.That(await _client.GetLoginToken(pin), Is.EqualTo(new AccessToken("issued")));

        Assert.That(_plex.Requests[0].Method, Is.EqualTo(HttpMethod.Post));
        foreach (var request in _plex.Requests)
        {
            Assert.That(request.Headers.GetValues("X-Plex-Client-Identifier"), Is.EqualTo(new[] { "this-install" }));
        }
        Assert.That(string.Join("\n", _log), Does.Not.Contain("issued").And.Not.Contain("a%20code"));
    }

    [Test]
    public async Task IsEmailConfirmed_RemembersOnlyConfirmedAddresses()
    {
        var email = new Email("a@example.com");
        _plex.Responses["/api/v2/user"] = "{\"confirmed\": false, \"email\": \"a@example.com\"}";
        Assert.That(await _client.IsEmailConfirmed(_token, email), Is.False);
        _plex.Responses["/api/v2/user"] = "{\"confirmed\": true, \"email\": \"a@example.com\"}";
        Assert.That(await _client.IsEmailConfirmed(_token, email), Is.True);
        Assert.That(await _client.IsEmailConfirmed(_token, email), Is.True);
        Assert.That(await _client.IsEmailConfirmed(_token, new Email("b@example.com")), Is.False);

        Assert.That(_plex.Requests, Has.Count.EqualTo(3));
        Assert.That(string.Join("\n", _log), Does.Not.Contain("plex-secret-token").And.Not.Contain("a@example.com"));
    }
}
