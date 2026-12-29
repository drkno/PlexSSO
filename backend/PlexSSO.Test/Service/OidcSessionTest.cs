#nullable disable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using System.Web;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.IdentityModel.JsonWebTokens;
using NSubstitute;
using NUnit.Framework;
using PlexSSO.Model.Internal;
using PlexSSO.Model.Types;
using PlexSSO.Oidc.Plugin.Model;
using PlexSSO.Oidc.Plugin.Service;
using PlexSSO.Service.Auth;
using PlexSSO.Service.Config;
using PlexSSO.Service.PlexClient;
using PlexSSO.Test.Service.Auth;

namespace PlexSSO.Test.Service;

/// <summary>Remembering sessions at OIDC clients, and ending them when the user signs out or loses access.</summary>
public class OidcSessionTest
{
    private string _directory;
    private PlexSsoConfig _config;
    private OidcConfig _oidcConfig;
    private IConfigurationService _configurationService;
    private IDataProtectionProvider _dataProtection;
    private IPlexClient _plexClient;
    private MemoryCache _cache;
    private OidcSessionStore _store;
    private OidcSessionMonitor _monitor;
    private FakeClient _client;

    private class FakeClient : HttpMessageHandler
    {
        public HttpStatusCode Status { get; set; } = HttpStatusCode.OK;
        public string RejectSessionId { get; set; }
        public List<(Uri Uri, JsonWebToken Token)> Received { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var form = HttpUtility.ParseQueryString(await request.Content!.ReadAsStringAsync(cancellationToken));
            var token = new JsonWebToken(form["logout_token"]);
            Received.Add((request.RequestUri, token));
            return new HttpResponseMessage(token.GetPayloadValue<string>("sid") == RejectSessionId ? HttpStatusCode.BadRequest : Status);
        }
    }

    [SetUp]
    public void Setup()
    {
        _directory = Directory.CreateTempSubdirectory("plexsso-test-").FullName;
        _config = new PlexSsoConfig { ServerIdentifier = new ServerIdentifier("server") };
        _oidcConfig = new OidcConfig
        {
            Clients = [new OidcClient { ClientId = "radarr", BackchannelLogoutUri = "http://radarr:7878/logout/backchannel" }]
        };
        _configurationService = Substitute.For<IConfigurationService>();
        _configurationService.Config.Returns(_config);
        _configurationService.GetConfigurationDirectory().Returns(_directory);
        _configurationService.GetPluginConfig<OidcConfig>(OidcConstants.PluginName).Returns(_oidcConfig);
        _dataProtection = new EphemeralDataProtectionProvider();
        _store = CreateStore();

        _plexClient = Substitute.For<IPlexClient>();
        _plexClient.GetPlexServerIdentifier().Returns(new ServerIdentifier("server"));
        SetTier(AccessTier.NormalUser);
        _cache = new MemoryCache(new MemoryCacheOptions());
        _client = new FakeClient();
        var httpClientFactory = Substitute.For<IHttpClientFactory>();
        httpClientFactory.CreateClient(OidcSessionMonitor.HttpClientName).Returns(_ => new HttpClient(_client, false));
        _monitor = new OidcSessionMonitor(_store, new OidcService(_configurationService),
            new AccessTierRevalidator(_plexClient, TwoFactorPolicyFactory.Create(_plexClient, false),
                SessionServiceFactory.Create(), _cache,
                NullLogger<AccessTierRevalidator>.Instance),
            new AuthenticationValidator(_configurationService, NullLogger<AuthenticationValidator>.Instance),
            _configurationService, httpClientFactory, NullLogger<OidcSessionMonitor>.Instance);
    }

    [TearDown]
    public void TearDown()
    {
        _monitor.Dispose();
        _client.Dispose();
        _cache.Dispose();
        Directory.Delete(_directory, true);
    }

    private OidcSessionStore CreateStore() => new(_configurationService, _dataProtection, NullLogger<OidcSessionStore>.Instance);

    private void SetTier(AccessTier tier) => _plexClient.GetAccessTier(default!, default!).ReturnsForAnyArgs(tier);

    private static OidcSession Session(string id, string user = "uuid", string client = "radarr") => new()
    {
        SessionId = id, ClientId = client, Issuer = "https://login.example.com", UserIdentifier = user, Username = user,
        AccessTier = "NormalUser", AccessToken = "plex-secret-token", ServerIdentifier = "server",
        BackchannelLogoutUri = "http://radarr:7878/logout/backchannel", CreatedAt = DateTime.UtcNow
    };

    private Task Check() => _monitor.CheckSessions(CancellationToken.None);

    [Test]
    public void Store_SurvivesARestart_AndIsEncrypted()
    {
        _store.Add(Session("a"));

        var file = Path.Combine(_directory, OidcSessionStore.FileName);
        Assert.That(File.ReadAllText(file), Does.Not.Contain("plex-secret-token").And.Not.Contain("uuid"));
        if (!OperatingSystem.IsWindows())
        {
            Assert.That(File.GetUnixFileMode(file), Is.EqualTo(UnixFileMode.UserRead | UnixFileMode.UserWrite));
        }
        Assert.That(CreateStore().GetAll().Single(), Is.EqualTo(_store.GetAll().Single()));
    }

    [Test]
    public void Store_UnreadableFile_StartsEmpty_AndKeepsTheOriginal()
    {
        File.WriteAllText(Path.Combine(_directory, OidcSessionStore.FileName), "garbage");

        var store = CreateStore();
        store.Add(Session("a"));

        Assert.That(store.GetAll(), Has.Count.EqualTo(1));
        var backup = Directory.GetFiles(_directory, OidcSessionStore.FileName + ".unreadable-*").Single();
        Assert.That(File.ReadAllText(backup), Is.EqualTo("garbage"));
    }

    [Test]
    public void Store_EndedSession_ForgetsThePlexToken()
    {
        _store.Add(Session("a"));
        _store.End(_ => true);

        Assert.That(_store.GetAll().Single().AccessToken, Is.Null);
    }

    [Test]
    public void Store_IsBounded_EvenWhenLogoutsCannotBeDelivered()
    {
        for (var i = 0; i < 150; i++)
        {
            _store.Add(Session($"s{i}") with { CreatedAt = DateTime.UtcNow.AddMinutes(i) });
        }

        Assert.That(_store.GetAll().Count, Is.LessThanOrEqualTo(OidcSessionStore.MaxRecordsPerUserAndClient + 1));
        Assert.That(_store.GetAll().Count(s => s.EndedAt == null), Is.EqualTo(OidcSessionStore.MaxSessionsPerUserAndClient));
    }

    [Test]
    public void Store_EndsTheOldestSessions_WhenOneUserHasTooMany()
    {
        for (var i = 0; i < OidcSessionStore.MaxSessionsPerUserAndClient + 1; i++)
        {
            _store.Add(Session($"s{i}") with { CreatedAt = DateTime.UtcNow.AddMinutes(i) });
        }
        _store.Add(Session("other", "someone-else"));

        Assert.That(_store.GetAll().Where(s => s.EndedAt != null).Select(s => s.SessionId), Is.EqualTo(new[] { "s0" }));
    }

    [Test]
    public async Task Check_UserStillAllowed_KeepsSession()
    {
        _store.Add(Session("a"));

        await Check();

        Assert.That(_client.Received, Is.Empty);
        Assert.That(_store.GetAll(), Has.Count.EqualTo(1));
    }

    [Test]
    public async Task Check_PlexUnavailable_KeepsSession()
    {
        SetTier(AccessTier.Failure);
        _store.Add(Session("a"));

        await Check();

        Assert.That(_client.Received, Is.Empty);
    }

    [Test]
    public async Task Check_PlexAccessLost_SendsLogoutToken()
    {
        SetTier(AccessTier.NoAccess);
        _store.Add(Session("a"));

        await Check();

        var (uri, token) = _client.Received.Single();
        Assert.That(uri.ToString(), Is.EqualTo("http://radarr:7878/logout/backchannel"));
        Assert.That(token.Typ, Is.EqualTo("logout+jwt"));
        Assert.That(token.Issuer, Is.EqualTo("https://login.example.com"));
        Assert.That(token.Audiences, Is.EqualTo(new[] { "radarr" }));
        Assert.That(token.GetPayloadValue<string>("sid"), Is.EqualTo("a"));
        Assert.That(token.TryGetPayloadValue<string>("sub", out _), Is.False, "a shared subject must not be named");
        Assert.That(token.TryGetPayloadValue<string>("nonce", out _), Is.False);
        Assert.That(_store.GetAll(), Is.Empty);
    }

    [Test]
    public async Task Check_AccessRuleAdded_EndsSession()
    {
        _store.Add(Session("a"));
        _config.AccessControls = new Dictionary<string, PlexSsoConfig.AccessControl[]>
        {
            ["radarr"] = [new PlexSsoConfig.AccessControl { MinimumAccessTier = AccessTier.Owner }]
        };

        await Check();

        Assert.That(_client.Received, Has.Count.EqualTo(1));
    }

    [Test]
    public async Task Check_LifetimeReached_EndsSession()
    {
        _store.Add(Session("a") with { CreatedAt = DateTime.UtcNow.AddDays(-31) });

        await Check();

        Assert.That(_client.Received, Has.Count.EqualTo(1));
    }

    [Test]
    public async Task Check_ClientUnreachable_RetriesLater_EvenIfAccessComesBack()
    {
        SetTier(AccessTier.NoAccess);
        _client.Status = HttpStatusCode.BadGateway;
        _store.Add(Session("a"));

        await Check();
        Assert.That(_store.GetAll().Single().EndedAt, Is.Not.Null);

        SetTier(AccessTier.NormalUser);
        _client.Status = HttpStatusCode.OK;
        await Check();
        Assert.That(_store.GetAll(), Is.Empty);
        Assert.That(_client.Received, Has.Count.EqualTo(2));
    }

    [TestCase(null)]
    [TestCase("radarr:7878/logout/backchannel")]
    public async Task Check_LogoutAddressRemovedOrBroken_EndsSessionsAtTheOldOne(string newAddress)
    {
        _store.Add(Session("a"));
        _oidcConfig.Clients[0].BackchannelLogoutUri = newAddress;

        await Check();

        Assert.That(_client.Received.Single().Uri.ToString(), Is.EqualTo("http://radarr:7878/logout/backchannel"));
        Assert.That(_store.GetAll(), Is.Empty);
    }

    [Test]
    public async Task Check_ClientRemoved_EndsItsSessions()
    {
        _store.Add(Session("a"));
        _oidcConfig.Clients.Clear();

        await Check();

        Assert.That(_client.Received, Has.Count.EqualTo(1));
    }

    [Test]
    public async Task Check_OneSessionRejected_StillEndsTheOthers()
    {
        SetTier(AccessTier.NoAccess);
        _client.RejectSessionId = "a";
        _store.Add(Session("a"));
        _store.Add(Session("b"));

        await Check();

        Assert.That(_store.GetAll().Select(s => s.SessionId), Is.EqualTo(new[] { "a" }));
    }

    [Test]
    public async Task Check_AccessCheckFails_StillEndsSignedOutSessions()
    {
        _store.Add(Session("broken", "someone-else") with { AccessTier = "not a tier" });
        _store.Add(Session("a"));
        _monitor.OnSignedOut(new Identity([]) { UserIdentifier = new UserIdentifier("uuid") });

        await Check();

        Assert.That(_store.GetAll().Select(s => s.SessionId), Is.EqualTo(new[] { "broken" }));
    }

    [Test]
    public async Task Check_AbsurdLifetime_IsClamped()
    {
        _oidcConfig.ClientSessionLifetimeDays = int.MaxValue;
        SetTier(AccessTier.NoAccess);
        _store.Add(Session("a"));

        await Check();

        Assert.That(_store.GetAll(), Is.Empty);
    }

    [Test]
    public async Task LogoutToken_UsesTheConfiguredIssuer_EvenIfItChanged()
    {
        _oidcConfig.Issuer = "https://new.example.com/";
        SetTier(AccessTier.NoAccess);
        _store.Add(Session("a"));

        await Check();

        Assert.That(_client.Received.Single().Token.Issuer, Is.EqualTo("https://new.example.com"));
    }

    [Test]
    public async Task EndSession_EndsOnlyThatSession_EvenIfRepeated()
    {
        _client.Status = HttpStatusCode.BadGateway;
        _store.Add(Session("a"));
        _store.Add(Session("b"));

        _monitor.EndSession("a");
        await Check();
        _store.Add(Session("c"));
        _monitor.EndSession("a");
        _monitor.EndSession("unknown");

        Assert.That(_store.GetAll().Where(s => s.EndedAt == null).Select(s => s.SessionId), Is.EqualTo(new[] { "b", "c" }));
    }

    [Test]
    public async Task EndSession_OnlyWakesTheMonitor_WhenItEndedSomething()
    {
        // Every run retries this one, so the number of attempts shows how often the monitor ran
        _client.Status = HttpStatusCode.BadGateway;
        _store.Add(Session("ended"));
        _store.End(_ => true);
        _store.Add(Session("active"));
        await _monitor.StartAsync(CancellationToken.None);
        try
        {
            await Task.Delay(300);
            var attempts = _client.Received.Count;
            Assert.That(attempts, Is.GreaterThan(0));

            _monitor.EndSession("ended");
            _monitor.EndSession("unknown");
            await Task.Delay(300);
            Assert.That(_client.Received, Has.Count.EqualTo(attempts));

            _monitor.EndSession("active");
            Assert.That(() => _client.Received.Count, Is.GreaterThan(attempts).After(5000, 50));
        }
        finally
        {
            await _monitor.StopAsync(CancellationToken.None);
        }
    }

    [Test]
    public async Task TooManySessions_EndsTheOldestStraightAway()
    {
        await _monitor.StartAsync(CancellationToken.None);
        try
        {
            await Task.Delay(200);
            for (var i = 0; i <= OidcSessionStore.MaxSessionsPerUserAndClient; i++)
            {
                _store.Add(Session($"s{i}") with { CreatedAt = DateTime.UtcNow.AddMinutes(i - 60) });
            }
            Assert.That(() => _client.Received.Count, Is.EqualTo(1).After(5000, 50));
            Assert.That(_client.Received[0].Token.GetPayloadValue<string>("sid"), Is.EqualTo("s0"));
        }
        finally
        {
            await _monitor.StopAsync(CancellationToken.None);
        }
    }

    [Test]
    public async Task Check_RemembersADemotion_ForWhenPlexIsUnavailable()
    {
        _store.Add(Session("a") with { AccessTier = "Owner" });
        await Check();

        _cache.Clear();
        SetTier(AccessTier.Failure);
        _config.AccessControls = new Dictionary<string, PlexSsoConfig.AccessControl[]>
        {
            ["radarr"] = [new PlexSsoConfig.AccessControl { MinimumAccessTier = AccessTier.Owner }]
        };
        await Check();

        Assert.That(_client.Received, Has.Count.EqualTo(1));
    }

    [Test]
    public async Task SignedOut_EndsOnlyThatUsersSessions()
    {
        _store.Add(Session("a"));
        _store.Add(Session("b"));
        _store.Add(Session("c", "someone-else"));

        _monitor.OnSignedOut(new Identity([]) { UserIdentifier = new UserIdentifier("uuid") });
        await Check();

        Assert.That(_store.GetAll().Select(s => s.SessionId), Is.EqualTo(new[] { "c" }));
    }
}
