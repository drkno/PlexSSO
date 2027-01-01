using System.Collections.Generic;
using System.Security.Claims;
using NSubstitute;
using NUnit.Framework;
using System.IdentityModel.Tokens.Jwt;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using Microsoft.IdentityModel.Tokens;
using PlexSSO.Model;
using PlexSSO.Model.Internal;
using PlexSSO.Model.Types;
using PlexSSO.Oidc.Plugin.Model;
using PlexSSO.Oidc.Plugin.Service;
using PlexSSO.Service.Config;

namespace PlexSSO.Test.Service;

public class OidcServiceTest
{
    private OidcConfig _oidcConfig;
    private IConfigurationService _configurationService;
    private Identity _identity;

    [SetUp]
    public void Setup()
    {
        _oidcConfig = new OidcConfig();

        var plexSsoConfig = new PlexSsoConfig { CookieDomain = ".example.com" };

        _configurationService = Substitute.For<IConfigurationService>();
        _configurationService.Config.Returns(plexSsoConfig);
        _configurationService.GetPluginConfig<OidcConfig>(OidcConstants.PluginName).Returns(_oidcConfig);

        _identity = new Identity(new List<Claim>
        {
            new Claim(ClaimTypes.NameIdentifier, "victim-uuid-0001"),
            new Claim(Constants.AccessTierClaim, "NormalUser"),
            new Claim(Constants.AccessTokenClaim, "plex-access-token"),
            new Claim(Constants.ServerIdentifierClaim, "server-id"),
            new Claim(Constants.UsernameClaim, "victim"),
            new Claim(Constants.DisplayNameClaim, "Victim User"),
            new Claim(Constants.EmailClaim, "victim@example.invalid"),
        });
    }

    private OidcService CreateService() => new(_configurationService);

    // --- Client registry: exact-match only, closed by default -------------------------------

    [Test]
    public void GetJsonWebPublicKeySet_ExposesOnlyPublicParameters_AndNeverPrivateKey()
    {
        var service = CreateService();
        var jwks = service.GetJsonWebPublicKeySet();

        Assert.That(jwks.Keys, Has.Count.EqualTo(1));
        var jwk = jwks.Keys[0];
        Assert.That(jwk.Kty, Is.EqualTo("RSA"));
        Assert.That(jwk.Kid, Is.Not.Null.And.Not.EqualTo("plexsso-signing-key"));
        Assert.That(jwk.N, Is.Not.Null.And.Not.Empty);
        Assert.That(jwk.E, Is.Not.Null.And.Not.Empty);
        Assert.That(jwk.HasPrivateKey, Is.False);
        Assert.That(jwk.D, Is.Null);
        Assert.That(jwk.P, Is.Null);
        Assert.That(jwk.Q, Is.Null);
        Assert.That(jwk.DP, Is.Null);
        Assert.That(jwk.DQ, Is.Null);
        Assert.That(jwk.QI, Is.Null);

        var serialized = System.Text.Json.JsonSerializer.Serialize(jwks);
        foreach (var privateParam in new[] { "\"d\":", "\"p\":", "\"q\":", "\"dp\":", "\"dq\":", "\"qi\":" })
        {
            Assert.That(serialized, Does.Not.Contain(privateParam), privateParam);
        }
    }

    [Test]
    public void IsRedirectUriAllowed_EmptyRegistry_RejectsEverything()
    {
        var service = CreateService();

        Assert.That(service.IsRedirectUriAllowed("jellyfin", "https://jellyfin.example.com/cb"), Is.False);
    }

    [Test]
    public void IsRedirectUriAllowed_RegisteredClientExactMatch_IsAllowed()
    {
        _oidcConfig.Clients.Add(new OidcClient
        {
            ClientId = "jellyfin",
            RedirectUris = new[] { "https://jellyfin.example.com/cb" }
        });
        var service = CreateService();

        Assert.That(service.IsRedirectUriAllowed("jellyfin", "https://jellyfin.example.com/cb"), Is.True);
    }

    [Test]
    public void IsRedirectUriAllowed_UnregisteredClientId_IsRejected()
    {
        _oidcConfig.Clients.Add(new OidcClient
        {
            ClientId = "jellyfin",
            RedirectUris = new[] { "https://jellyfin.example.com/cb" }
        });
        var service = CreateService();

        Assert.That(service.IsRedirectUriAllowed("jellyfin-evil", "https://attacker.example/cb"), Is.False);
    }

    [Test]
    public void IsRedirectUriAllowed_RegisteredClientDifferentRedirectUri_IsRejected()
    {
        _oidcConfig.Clients.Add(new OidcClient
        {
            ClientId = "jellyfin",
            RedirectUris = new[] { "https://jellyfin.example.com/cb" }
        });
        var service = CreateService();

        // Same registered client_id, but an unregistered redirect_uri (e.g. an attacker's origin).
        Assert.That(service.IsRedirectUriAllowed("jellyfin", "https://attacker.example/cb"), Is.False);
    }

    [Test]
    public void IsRedirectUriAllowed_SubstringLookalikeHost_IsNotTreatedAsAMatch()
    {
        _oidcConfig.Clients.Add(new OidcClient
        {
            ClientId = "jellyfin",
            RedirectUris = new[] { "https://jellyfin.example.com/cb" }
        });
        var service = CreateService();

        // "jellyfin.example.com.attacker.com" is a different, unregistered origin - must not be
        // accepted just because it contains the registered host as a substring/prefix.
        Assert.That(
            service.IsRedirectUriAllowed("jellyfin", "https://jellyfin.example.com.attacker.com/cb"),
            Is.False);
    }

    [Test]
    public void IsRedirectUriAllowed_RegisteredClient_NotWeakenedByTrustCookieDomainClients()
    {
        _oidcConfig.TrustCookieDomainClients = true;
        _oidcConfig.Clients.Add(new OidcClient
        {
            ClientId = "jellyfin",
            RedirectUris = new[] { "https://jellyfin.example.com/cb" }
        });
        var service = CreateService();

        Assert.That(service.IsRedirectUriAllowed("jellyfin", "https://jellyfin.example.com/cb"), Is.True);
        Assert.That(service.IsRedirectUriAllowed("jellyfin", "https://other.example.com/cb"), Is.False);
        // Fragments and userinfo must be rejected even for cookie-domain trusted unregistered clients
        Assert.That(service.IsRedirectUriAllowed("unregistered", "https://app.example.com/cb#frag"), Is.False);
        Assert.That(service.IsRedirectUriAllowed("unregistered", "https://user@app.example.com/cb"), Is.False);
    }

    [Test]
    public void SigningKey_FromVersionsThatPublishedIt_IsReplacedOnce()
    {
        // As saved by those versions, which wrote out their default size
        using var leaked = RSA.Create(4096);
        _oidcConfig.SigningKey = leaked.ToXmlString(true);
        _oidcConfig.SigningKeySizeBits = 2048;
        _oidcConfig.SessionIdKey = "old";

        var service = CreateService();

        var key = (RsaSecurityKey)service.GetSigningKey();
        Assert.That(key.KeySize, Is.EqualTo(4096));
        Assert.That(key.Rsa.ExportParameters(false).Modulus, Is.Not.EqualTo(leaked.ExportParameters(false).Modulus));
        Assert.That(service.GetJsonWebPublicKeySet().Keys, Has.Count.EqualTo(1));
        Assert.That(_oidcConfig.SessionIdKey, Is.Not.EqualTo("old"));
        _configurationService.Received(1).SavePluginConfig(OidcConstants.PluginName, _oidcConfig);

        Assert.That(CreateService().GetSigningKey().KeyId, Is.EqualTo(key.KeyId));
        _configurationService.Received(1).SavePluginConfig(OidcConstants.PluginName, _oidcConfig);
    }

    [Test]
    public void SigningKey_OnANewInstall_HasTheConfiguredSize()
    {
        _oidcConfig.SigningKeySizeBits = 2048;

        Assert.That(CreateService().GetSigningKey().KeySize, Is.EqualTo(2048));
        Assert.That(_oidcConfig.SigningKeySizeBits, Is.EqualTo(2048));
    }

    [TestCase(2048, 2048)]
    [TestCase(3072, 3072)]
    public void SigningKey_IsOnlyReplacedIfSmallerThanConfigured(int configured, int expected)
    {
        using var current = RSA.Create(2048);
        _oidcConfig.SigningKey = current.ToXmlString(true);
        _oidcConfig.SigningKeyGeneration = OidcConfig.CurrentSigningKeyGeneration;
        _oidcConfig.SigningKeySizeBits = configured;

        Assert.That(CreateService().GetSigningKey().KeySize, Is.EqualTo(expected));
        Assert.That(_oidcConfig.SigningKey == current.ToXmlString(true), Is.EqualTo(configured == 2048));
    }

    // --- Opt-in cookie-domain trust mode -----------------------------------------------------

    [Test]
    public void IsRedirectUriAllowed_TrustCookieDomainDisabled_UnregisteredSameDomainUriIsStillRejected()
    {
        _oidcConfig.TrustCookieDomainClients = false;
        var service = CreateService();

        Assert.That(service.IsRedirectUriAllowed("jellyfin", "https://jellyfin.example.com/cb"), Is.False);
    }

    [Test]
    public void IsRedirectUriAllowed_TrustCookieDomainEnabled_SubdomainOfCookieDomainIsAllowed()
    {
        _oidcConfig.TrustCookieDomainClients = true;
        var service = CreateService();

        Assert.That(service.IsRedirectUriAllowed("anything", "https://jellyfin.example.com/cb"), Is.True);
        Assert.That(service.IsRedirectUriAllowed("anything", "http://jellyfin.example.com/cb"), Is.False);
    }

    [Test]
    public void IsRedirectUriAllowed_TrustCookieDomainEnabled_BareCookieDomainIsAllowed()
    {
        _oidcConfig.TrustCookieDomainClients = true;
        var service = CreateService();

        // cookieDomain = ".example.com" should also match the bare "example.com" host itself.
        Assert.That(service.IsRedirectUriAllowed("anything", "https://example.com/cb"), Is.True);
    }

    [Test]
    public void IsRedirectUriAllowed_TrustCookieDomainEnabled_UnrelatedHostIsStillRejected()
    {
        _oidcConfig.TrustCookieDomainClients = true;
        var service = CreateService();

        Assert.That(service.IsRedirectUriAllowed("anything", "https://attacker.example/cb"), Is.False);
    }

    [Test]
    public void IsRedirectUriAllowed_TrustCookieDomainEnabled_LookalikeSuffixHostIsStillRejected()
    {
        _oidcConfig.TrustCookieDomainClients = true;
        var service = CreateService();

        // "notexample.com" ends with "example.com" as a raw string but is not a subdomain of it.
        Assert.That(service.IsRedirectUriAllowed("anything", "https://notexample.com/cb"), Is.False);
    }

    // --- CreateAuthorizationCode / ExchangeCodeForToken must honour the same validation --------

    [Test]
    public void CreateAuthorizationCode_UnregisteredClient_ReturnsNull()
    {
        var service = CreateService();

        var code = service.CreateAuthorizationCode(_identity, "jellyfin-evil", "https://attacker.example/cb", "nonce");

        Assert.That(code, Is.Null);
    }

    [Test]
    public void CreateAuthorizationCode_RegisteredClient_ReturnsCodeExchangeableForToken()
    {
        _oidcConfig.Clients.Add(new OidcClient
        {
            ClientId = "jellyfin",
            RedirectUris = new[] { "https://jellyfin.example.com/cb" }
        });
        var service = CreateService();

        var code = service.CreateAuthorizationCode(_identity, "jellyfin", "https://jellyfin.example.com/cb", "nonce123");
        Assert.That(code, Is.Not.Null);

        var token = service.ExchangeCodeForToken(
            "http://127.0.0.1:4200", code, "jellyfin", "https://jellyfin.example.com/cb");

        Assert.That(token, Is.Not.Null);
        Assert.That(token.AccessToken, Is.Not.Null.And.Not.Empty);
    }

    [Test]
    public void ExchangeCodeForToken_MismatchedRedirectUriAtExchangeTime_IsRejected()
    {
        _oidcConfig.Clients.Add(new OidcClient
        {
            ClientId = "jellyfin",
            RedirectUris = new[] { "https://jellyfin.example.com/cb" }
        });
        var service = CreateService();

        var code = service.CreateAuthorizationCode(_identity, "jellyfin", "https://jellyfin.example.com/cb", "nonce123");
        Assert.That(code, Is.Not.Null);

        // Even a legitimately-issued code must not redeem against a different redirect_uri than the
        // one it was issued for.
        var token = service.ExchangeCodeForToken(
            "http://127.0.0.1:4200", code, "jellyfin", "https://attacker.example/cb");

        Assert.That(token, Is.Null);
    }

    [Test]
    public void ExchangeCodeForToken_UnknownCode_IsRejected()
    {
        var service = CreateService();

        var token = service.ExchangeCodeForToken(
            "http://127.0.0.1:4200", "not-a-real-code", "jellyfin", "https://jellyfin.example.com/cb");

        Assert.That(token, Is.Null);
    }

    // --- Token contents and client authentication -------------------------------------------

    private OidcService CreateServiceWithClient(string? secret = null)
    {
        _oidcConfig.Clients.Add(new OidcClient
        {
            ClientId = "jellyfin",
            RedirectUris = new[] { "https://jellyfin.example.com/cb" },
            ClientSecret = secret
        });
        return CreateService();
    }

    [Test]
    public void ExchangeCodeForToken_NeverIncludesThePlexAccessToken()
    {
        var service = CreateServiceWithClient();
        var code = service.CreateAuthorizationCode(_identity, "jellyfin", "https://jellyfin.example.com/cb", "n");

        var token = service.ExchangeCodeForToken("https://login.example.com", code, "jellyfin", "https://jellyfin.example.com/cb");

        var jwt = new JwtSecurityTokenHandler().ReadJwtToken(token.IdToken);
        Assert.That(jwt.RawData, Does.Not.Contain("plex-access-token"));
        Assert.That(jwt.Claims.Select(c => c.Value), Does.Not.Contain("plex-access-token"));
        Assert.That(jwt.Claims.Any(c => c.Type == Constants.AccessTokenClaim), Is.False);
        Assert.That(jwt.Subject, Is.EqualTo("victim-uuid-0001"));
    }

    [Test]
    public void ExchangeCodeForToken_ClientWithSecret_RequiresCorrectSecret()
    {
        var service = CreateServiceWithClient("s3cret");

        var code1 = service.CreateAuthorizationCode(_identity, "jellyfin", "https://jellyfin.example.com/cb", "n");
        Assert.That(service.ExchangeCodeForToken("i", code1, "jellyfin", "https://jellyfin.example.com/cb"), Is.Null);

        var code2 = service.CreateAuthorizationCode(_identity, "jellyfin", "https://jellyfin.example.com/cb", "n");
        Assert.That(service.ExchangeCodeForToken("i", code2, "jellyfin", "https://jellyfin.example.com/cb", "wrong"), Is.Null);

        var code3 = service.CreateAuthorizationCode(_identity, "jellyfin", "https://jellyfin.example.com/cb", "n");
        Assert.That(service.ExchangeCodeForToken("i", code3, "jellyfin", "https://jellyfin.example.com/cb", "s3cret"), Is.Not.Null);
    }

    [Test]
    public void ExchangeCodeForToken_PkceChallenge_RequiresMatchingVerifier()
    {
        var service = CreateServiceWithClient();
        const string verifier = "dBjftJeZ4CVP-mB92K27uhbUJU1p1r_wW1gFWFOEjXk";
        var challenge = Base64UrlEncoder.Encode(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)));

        var code1 = service.CreateAuthorizationCode(_identity, "jellyfin", "https://jellyfin.example.com/cb", "n", challenge);
        Assert.That(service.ExchangeCodeForToken("i", code1, "jellyfin", "https://jellyfin.example.com/cb"), Is.Null);

        var code2 = service.CreateAuthorizationCode(_identity, "jellyfin", "https://jellyfin.example.com/cb", "n", challenge);
        Assert.That(service.ExchangeCodeForToken("i", code2, "jellyfin", "https://jellyfin.example.com/cb", null, "wrong-verifier"), Is.Null);

        var code3 = service.CreateAuthorizationCode(_identity, "jellyfin", "https://jellyfin.example.com/cb", "n", challenge);
        Assert.That(service.ExchangeCodeForToken("i", code3, "jellyfin", "https://jellyfin.example.com/cb", null, verifier), Is.Not.Null);
    }

    [Test]
    public void CreateAuthorizationCode_RequirePkceWithoutChallenge_ReturnsNull()
    {
        _oidcConfig.RequirePkce = true;
        var service = CreateServiceWithClient();

        Assert.That(service.CreateAuthorizationCode(_identity, "jellyfin", "https://jellyfin.example.com/cb", "n"), Is.Null);
    }

    [Test]
    public void IsKnownAudience_OnlyRegisteredClientsUnlessCookieDomainTrusted()
    {
        var service = CreateServiceWithClient();
        Assert.That(service.IsKnownAudience("jellyfin"), Is.True);
        Assert.That(service.IsKnownAudience("other"), Is.False);
    }

    // --- Shared identity --------------------------------------------------------------------

    private const string RadarrCallback = "https://radarr.example.com/signin-oidc";
    private const string RadarrLoggedOut = "https://radarr.example.com/signout-callback-oidc";

    private void AddClient(string id, string? sharedSubject = null, string? backchannelLogoutUri = null)
    {
        _oidcConfig.Clients.Add(new OidcClient
        {
            ClientId = id,
            RedirectUris = [$"https://{id}.example.com/signin-oidc"],
            PostLogoutRedirectUris = [$"https://{id}.example.com/signout-callback-oidc"],
            SharedSubject = sharedSubject,
            BackchannelLogoutUri = backchannelLogoutUri
        });
    }

    private JwtSecurityToken SignIn(OidcService service, string client, Identity? identity = null)
    {
        var redirect = $"https://{client}.example.com/signin-oidc";
        var code = service.CreateAuthorizationCode(identity ?? _identity, client, redirect, "n");
        return new JwtSecurityTokenHandler().ReadJwtToken(
            service.ExchangeCodeForToken("https://login.example.com", code, client, redirect).IdToken);
    }

    [TestCase(null, true, true)]
    [TestCase("openid", false, false)]
    [TestCase("openid email", false, true)]
    [TestCase("openid profile", true, false)]
    [TestCase("openid Profile emails", false, false)]
    [TestCase("openid roles", false, false)]
    public void Tokens_OnlyIncludeWhatWasAskedFor(string? scope, bool profile, bool email)
    {
        AddClient("jellyfin");
        _identity.Thumbnail = new Thumbnail("https://plex.tv/users/1/avatar");
        var service = CreateService();
        const string redirect = "https://jellyfin.example.com/signin-oidc";

        var code = service.CreateAuthorizationCode(_identity, "jellyfin", redirect, "n", scope: scope);
        var response = service.ExchangeCodeForToken("https://login.example.com", code, "jellyfin", redirect);

        foreach (var token in new[] { response.IdToken, response.AccessToken })
        {
            var claims = new JwtSecurityTokenHandler().ReadJwtToken(token).Claims.Select(c => c.Type).ToArray();
            Assert.That(claims, Is.SupersetOf(new[] { "sub", "sid", "nonce" }));
            Assert.That(claims.Contains("roles"), Is.EqualTo(profile || scope == "openid roles"));
            foreach (var claim in new[] { "preferred_username", "name", "picture", Constants.AccessTierClaim })
            {
                Assert.That(claims.Contains(claim), Is.EqualTo(profile), claim);
            }
            foreach (var claim in new[] { "email", "email_verified" })
            {
                Assert.That(claims.Contains(claim), Is.EqualTo(email), claim);
            }
        }
    }

    [TestCase(AccessTier.Owner, "[\"Owner\",\"HomeUser\",\"NormalUser\"]")]
    [TestCase(AccessTier.HomeUser, "[\"HomeUser\",\"NormalUser\"]")]
    [TestCase(AccessTier.NormalUser, "[\"NormalUser\"]")]
    [TestCase(AccessTier.NoAccess, "[]")]
    [TestCase(AccessTier.Failure, "[]")]
    [TestCase((AccessTier)3, "[]")]
    public void Roles_AreAListOfTheTierAndThoseBelowIt(AccessTier tier, string expected)
    {
        AddClient("jellyfin");
        _identity.AccessTier = tier;

        var payload = SignIn(CreateService(), "jellyfin").Payload.SerializeToJson();

        Assert.That(payload, Does.Contain($"\"roles\":{expected}"));
    }

    [Test]
    public void SharedSubject_IsSetPerClient_AndHidesTheRealUser()
    {
        AddClient("radarr", "movies");
        AddClient("sonarr", "shows");
        AddClient("jellyfin");
        var service = CreateService();

        var radarr = SignIn(service, "radarr");
        Assert.That(radarr.Subject, Is.EqualTo("movies"));
        Assert.That(SignIn(service, "sonarr").Subject, Is.EqualTo("shows"));
        Assert.That(SignIn(service, "jellyfin").Subject, Is.EqualTo("victim-uuid-0001"));

        var values = string.Join('\n', radarr.Claims.Select(c => c.Value));
        Assert.That(values, Does.Not.Contain("victim").IgnoreCase);
        Assert.That(radarr.Claims.Any(c => c.Type is "email" or "picture" or "roles" or Constants.AccessTierClaim), Is.False);
    }

    [TestCase("")]
    [TestCase("  ")]
    public void SharedSubject_Blank_IsOff(string sharedSubject)
    {
        AddClient("radarr", sharedSubject);
        var service = CreateService();

        Assert.That(service.UsesSharedIdentity("radarr"), Is.False);
        Assert.That(SignIn(service, "radarr").Subject, Is.EqualTo("victim-uuid-0001"));
    }

    [Test]
    public void SharedSubject_IsNeverSentToAnUnregisteredAddress_EvenOnATrustedCookieDomain()
    {
        _oidcConfig.TrustCookieDomainClients = true;
        AddClient("radarr", "movies");
        var service = CreateService();

        Assert.That(service.IsRedirectUriAllowed("radarr", "https://wiki.example.com/cb"), Is.False);
        Assert.That(service.IsRedirectUriAllowed("radarr", RadarrCallback), Is.True);
    }

    [TestCase(true, "true")]
    [TestCase(false, "false")]
    public void EmailVerified_ReflectsPlex(bool confirmed, string expected)
    {
        AddClient("jellyfin");
        _identity.EmailVerified = confirmed;

        var token = SignIn(CreateService(), "jellyfin");

        Assert.That(token.Claims.Single(c => c.Type == "email_verified").Value, Is.EqualTo(expected));
    }

    // --- Logout requests ----------------------------------------------------------------------

    [Test]
    public void LogoutRequest_HintForTheSignedInUser_IsConfirmedAndRedirects()
    {
        AddClient("radarr", "movies");
        var service = CreateService();
        var hint = SignIn(service, "radarr").RawData;

        var request = service.ValidateLogoutRequest(_identity, null, hint, RadarrLoggedOut, "a&b");

        Assert.That(request.Confirmed, Is.True);
        Assert.That(request.RedirectUri, Is.EqualTo(RadarrLoggedOut + "?state=a%26b"));
    }

    [Test]
    public void LogoutRequest_HintForAnotherUserOfTheSameSharedIdentity_IsNotConfirmed()
    {
        AddClient("radarr", "movies");
        var service = CreateService();
        var other = new Identity(_identity.AsClaims()) { UserIdentifier = new UserIdentifier("attacker") };
        var hint = SignIn(service, "radarr", other).RawData;

        Assert.That(service.ValidateLogoutRequest(_identity, null, hint, null, null).Confirmed, Is.False);
    }

    [Test]
    public void LogoutRequest_WithoutAValidHint_IsNotConfirmed()
    {
        AddClient("radarr");
        AddClient("sonarr");
        var service = CreateService();
        var hint = SignIn(service, "radarr").RawData;
        var logoutToken = service.CreateLogoutToken(new OidcSession
            { SessionId = "s", ClientId = "radarr", Issuer = "https://login.example.com" });

        Assert.That(service.ValidateLogoutRequest(_identity, "radarr", null, RadarrLoggedOut, null).Confirmed, Is.False);
        Assert.That(service.ValidateLogoutRequest(_identity, null, "rubbish", null, null).Confirmed, Is.False);
        Assert.That(service.ValidateLogoutRequest(_identity, null, hint[..^8] + "AAAAAAAA", null, null).Confirmed, Is.False);
        Assert.That(service.ValidateLogoutRequest(_identity, null, logoutToken, null, null).Confirmed, Is.False);
        Assert.That(service.ValidateLogoutRequest(_identity, "sonarr", hint, null, null).Confirmed, Is.False);
    }

    [Test]
    public void LogoutRequest_OnlyRedirectsToTheClientsOwnRegisteredAddresses()
    {
        AddClient("radarr");
        AddClient("sonarr");
        var service = CreateService();
        var hint = SignIn(service, "sonarr").RawData;

        Assert.That(service.ValidateLogoutRequest(_identity, "radarr", null, RadarrLoggedOut, null).RedirectUri, Is.EqualTo(RadarrLoggedOut));
        Assert.That(service.ValidateLogoutRequest(_identity, "radarr", null, "https://attacker.example/", null).RedirectUri, Is.Null);
        Assert.That(service.ValidateLogoutRequest(_identity, "radarr", null, RadarrLoggedOut + "/x", null).RedirectUri, Is.Null);
        Assert.That(service.ValidateLogoutRequest(_identity, null, null, RadarrLoggedOut, null).RedirectUri, Is.Null);
        Assert.That(service.ValidateLogoutRequest(_identity, null, hint, RadarrLoggedOut, null).RedirectUri, Is.Null);
    }

    // --- Remembering sessions -------------------------------------------------------------------

    [Test]
    public void Sessions_AreOnlyRememberedForClientsWithBackchannelLogout()
    {
        AddClient("radarr", "movies", "http://radarr:7878/logout/backchannel");
        AddClient("sonarr", "shows");
        AddClient("prowlarr", null, "file:///etc/passwd");
        var store = Substitute.For<IOidcSessionStore>();
        var service = new OidcService(_configurationService, store);

        var token = SignIn(service, "radarr");
        SignIn(service, "sonarr");
        SignIn(service, "prowlarr");

        store.Received(1).Add(Arg.Any<OidcSession>());
        store.Received(1).Add(Arg.Is<OidcSession>(s =>
            s.ClientId == "radarr" && s.UserIdentifier == "victim-uuid-0001" && s.Subject == null
            && s.SessionId == token.Claims.Single(c => c.Type == "sid").Value));
    }

    [Test]
    public void ExchangeCodeForToken_VerifierWithoutAChallenge_IsRejected()
    {
        var service = CreateServiceWithClient();
        var code = service.CreateAuthorizationCode(_identity, "jellyfin", "https://jellyfin.example.com/cb", "n");

        Assert.That(service.ExchangeCodeForToken("i", code, "jellyfin", "https://jellyfin.example.com/cb", null, "verifier"), Is.Null);
    }

    [Test]
    public void RevokeAuthorizationCodes_OnlyAffectsThatUsersEarlierCodes()
    {
        AddClient("radarr");
        var service = CreateService();
        var other = new Identity(_identity.AsClaims()) { UserIdentifier = new UserIdentifier("other") };
        string Code(Identity identity) => service.CreateAuthorizationCode(identity, "radarr", RadarrCallback, "n");
        var (before, others) = (Code(_identity), Code(other));

        service.RevokeAuthorizationCodes("victim-uuid-0001");
        var after = Code(_identity);

        Assert.That(service.ExchangeCodeForToken("i", before, "radarr", RadarrCallback), Is.Null);
        Assert.That(service.ExchangeCodeForToken("i", others, "radarr", RadarrCallback), Is.Not.Null);
        Assert.That(service.ExchangeCodeForToken("i", after, "radarr", RadarrCallback), Is.Not.Null);
    }

    [Test]
    public void LogoutRequest_NobodySignedIn_IsNotConfirmed()
    {
        // Anyone can send a browser here with their own ID token, so this must not count as proof of whose browser it is
        AddClient("radarr");
        var service = CreateService();
        var hint = SignIn(service, "radarr").RawData;

        var request = service.ValidateLogoutRequest(new Identity([]), null, hint, null, null);

        Assert.That(request.Confirmed, Is.False);
        Assert.That(request.NobodySignedIn, Is.True);
        Assert.That(service.ValidateLogoutRequest(new Identity([]), null, "rubbish", null, null).NobodySignedIn, Is.False);
    }

    [Test]
    public void ExchangeCodeForToken_SignedOutMeanwhile_IssuesNothing()
    {
        AddClient("radarr", null, "http://radarr:7878/logout/backchannel");
        var store = Substitute.For<IOidcSessionStore>();
        var service = new OidcService(_configurationService, store);
        store.When(s => s.Add(Arg.Any<OidcSession>())).Do(_ => service.RevokeAuthorizationCodes("victim-uuid-0001"));
        var code = service.CreateAuthorizationCode(_identity, "radarr", RadarrCallback, "n");

        Assert.That(service.ExchangeCodeForToken("i", code, "radarr", RadarrCallback), Is.Null);
        store.Received(1).Remove(Arg.Any<string>());
    }

    [Test]
    public void RevokeAuthorizationCodes_ForOneClient_LeavesTheOthers()
    {
        AddClient("radarr");
        AddClient("jellyfin");
        var service = CreateService();
        var radarr = service.CreateAuthorizationCode(_identity, "radarr", RadarrCallback, "n");
        var other = _oidcConfig.Clients.Find(c => c.ClientId == "jellyfin")!.RedirectUris[0];
        var jellyfin = service.CreateAuthorizationCode(_identity, "jellyfin", other, "n");

        service.RevokeAuthorizationCodes("victim-uuid-0001", "radarr");

        Assert.That(service.ExchangeCodeForToken("i", radarr, "radarr", RadarrCallback), Is.Null);
        Assert.That(service.ExchangeCodeForToken("i", jellyfin, "jellyfin", other), Is.Not.Null);
    }
}
