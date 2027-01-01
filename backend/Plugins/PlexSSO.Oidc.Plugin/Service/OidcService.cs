using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Threading;
using System.IdentityModel.Tokens.Jwt;
using System.Linq;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using PlexSSO.Model;
using PlexSSO.Model.Internal;
using PlexSSO.Model.Types;
using PlexSSO.Oidc.Plugin.Model;
using PlexSSO.Service.Config;
using JsonClaimValueTypes = Microsoft.IdentityModel.JsonWebTokens.JsonClaimValueTypes;
using JwtRegisteredClaimNames = Microsoft.IdentityModel.JsonWebTokens.JwtRegisteredClaimNames;

namespace PlexSSO.Oidc.Plugin.Service;

public class OidcService : IOidcService
{
    public const string IdTokenType = "JWT";
    public const string AccessTokenType = "at+jwt";
    public const string LogoutTokenType = "logout+jwt";
    public const string RolesClaim = "roles";
    private const string BackchannelLogoutEvent = "http://schemas.openid.net/event/backchannel-logout";

    private readonly OidcConfig _config;
    private readonly string _cookieDomain;
    private readonly RsaSecurityKey _signingKey;
    private readonly byte[] _sessionIdKey;
    private readonly IOidcSessionStore _sessionStore;
        
    private readonly IMemoryCache _authCodes;
    private readonly ConcurrentDictionary<(string User, string Client), (long IssueNumber, DateTime At)> _codesRevoked = new();
    private long _lastIssueNumber;

    public OidcService(IConfigurationService configService, IOidcSessionStore sessionStore = null)
    {
        _sessionStore = sessionStore;
        _config = configService
            .GetPluginConfig<OidcConfig>(OidcConstants.PluginName);
        _cookieDomain = configService.Config?.CookieDomain;

        if (_config.TrustCookieDomainClients)
        {
            Console.WriteLine(
                "WARNING: oidc plugin has trustCookieDomainClients enabled - any application " +
                $"reachable under cookieDomain ({_cookieDomain}) can receive OIDC authorization " +
                "codes and be issued tokens for any client_id it requests, without being listed " +
                "in the oidc \"clients\" registry. Only leave this enabled if every service on " +
                "that domain is fully trusted. See docs/oidc-plugin.md.");
        }
            
        var configChanged = false;
        if (_config.SigningKeyGeneration < OidcConfig.CurrentSigningKeyGeneration)
        {
            if (!string.IsNullOrWhiteSpace(_config.SigningKey))
            {
                Console.WriteLine(
                    "WARNING: replacing the oidc signing key. Earlier versions published the private key at /oidc/jwks, so anyone " +
                    "who could reach it could forge sign-ins. Restart OIDC clients that don't pick up the new key. " +
                    "See docs/oidc-plugin.md.");
                // Those versions saved their default of 2048, so it says nothing about what was wanted
                _config.SigningKeySizeBits = Math.Max(_config.SigningKeySizeBits, 4096);
            }
            // The old key is not kept for tokens it already signed, as forged ones would be accepted too
            _config.SigningKey = null;
            _config.SessionIdKey = null;
            _config.SigningKeyGeneration = OidcConfig.CurrentSigningKeyGeneration;
            configChanged = true;
        }

        var targetKeyBits = Math.Clamp(_config.SigningKeySizeBits, 2048, 8192);
        RSA rsa = null;
        if (!string.IsNullOrWhiteSpace(_config.SigningKey))
        {
            rsa = RSA.Create();
            rsa.FromXmlString(_config.SigningKey);
            if (rsa.KeySize < targetKeyBits)
            {
                rsa.Dispose();
                rsa = null;
            }
        }
        if (rsa == null)
        {
            rsa = RSA.Create(targetKeyBits);
            _config.SigningKey = rsa.ToXmlString(true);
            configChanged = true;
        }

        // RFC 7638 JWK thumbprint kid so key rotation works cleanly with JWKS-caching clients
        var publicOnlyKey = new RsaSecurityKey(rsa.ExportParameters(includePrivateParameters: false));
        var publicJwk = JsonWebKeyConverter.ConvertFromRSASecurityKey(publicOnlyKey);
        var thumbprintKid = Base64UrlEncoder.Encode(publicJwk.ComputeJwkThumbprint());
        _signingKey = new RsaSecurityKey(rsa) { KeyId = thumbprintKid };

        // Dedicated symmetric key for session-ID HMACs (decoupled from the asymmetric signing key)
        if (!string.IsNullOrWhiteSpace(_config.SessionIdKey))
        {
            _sessionIdKey = Convert.FromBase64String(_config.SessionIdKey);
        }
        else
        {
            _sessionIdKey = RandomNumberGenerator.GetBytes(32);
            _config.SessionIdKey = Convert.ToBase64String(_sessionIdKey);
            configChanged = true;
        }
        if (configChanged)
        {
            configService.SavePluginConfig(OidcConstants.PluginName, _config);
        }
        
        var authCodeLifetimeSeconds = Math.Clamp(_config.AuthorizationCodeLifetimeSeconds, 10, 600);
        _authCodes = new MemoryCache(new MemoryCacheOptions
        {
            ExpirationScanFrequency = TimeSpan.FromSeconds(authCodeLifetimeSeconds)
        });

        foreach (var duplicate in (_config.Clients ?? []).GroupBy(c => c.ClientId).Where(group => group.Count() > 1))
        {
            Console.WriteLine(
                $"WARNING: oidc client \"{duplicate.Key}\" is listed more than once. Only the redirectUris of the later entries " +
                "are used: every other setting comes from the first.");
        }

        foreach (var client in (_config.Clients ?? []).Where(c => c.RedirectUris?.Any(uri => !string.IsNullOrWhiteSpace(uri)) != true))
        {
            Console.WriteLine(
                $"WARNING: oidc client \"{client.ClientId}\" has no redirectUris, so nobody can sign in to it. " +
                "trustCookieDomainClients only applies to clients that aren't listed.");
        }

        foreach (var client in (_config.Clients ?? []).Where(c =>
                     !string.IsNullOrWhiteSpace(c.BackchannelLogoutUri) && GetBackchannelLogoutUri(c.ClientId) == null))
        {
            Console.WriteLine(
                $"WARNING: the backchannelLogoutUri of oidc client \"{client.ClientId}\" is not an http(s) address, so its " +
                "sessions can't be ended when users sign out or lose access.");
        }

        foreach (var client in (_config.Clients ?? []).Where(c => GetSharedSubject(c) != null))
        {
            var service = GetServiceName(client.ClientId);
            if (configService.Config?.AccessControls?.Any(rules =>
                    string.Equals(rules.Key, service, StringComparison.OrdinalIgnoreCase) &&
                    rules.Value?.Any(rule => rule.Path is null or "/") == true) != true)
            {
                Console.WriteLine(
                    $"WARNING: oidc client \"{client.ClientId}\" has a sharedSubject but there is no accessControls rule for path / of " +
                    $"\"{service}\" - everyone with access to your Plex server can sign in to it as that user. " +
                    "See docs/oidc-plugin.md.");
            }
        }

        foreach (var client in (_config.Clients ?? []).Where(c => string.IsNullOrEmpty(c.ClientSecret)))
        {
            if (!_config.RequirePkce)
            {
                Console.WriteLine(
                    $"WARNING: oidc client \"{client.ClientId}\" has no clientSecret and requirePkce is disabled - " +
                    "anyone who obtains one of its authorization codes can redeem it. See docs/oidc-plugin.md.");
            }
        }
    }

    public JsonWebKeySet GetJsonWebPublicKeySet()
    {
        // Export ONLY public parameters (n, e): passing _signingKey directly leaks the private RSA key (d, p, q, ...)
        var publicKey = new RsaSecurityKey(_signingKey.Rsa.ExportParameters(includePrivateParameters: false))
        {
            KeyId = _signingKey.KeyId
        };
        var jwk = JsonWebKeyConverter.ConvertFromRSASecurityKey(publicKey);
        jwk.Use = JsonWebKeyUseNames.Sig;
        jwk.Alg = SecurityAlgorithms.RsaSha256;
        return new JsonWebKeySet { Keys = { jwk } };
    }

    public SecurityKey GetSigningKey()
    {
        return _signingKey;
    }

    public bool IsRedirectUriAllowed(string clientId, string redirectUri)
    {
        if (string.IsNullOrWhiteSpace(clientId) || string.IsNullOrWhiteSpace(redirectUri))
        {
            return false;
        }

        // Exact, case-sensitive match against the registered client/redirect-uri registry only.
        // Never prefix/substring match - "https://good.example.com.evil.com" must not match
        // "https://good.example.com".
        var registeredMatch = _config.Clients != null && _config.Clients.Any(client =>
            string.Equals(client.ClientId, clientId, StringComparison.Ordinal) &&
            client.RedirectUris != null &&
            client.RedirectUris.Any(uri => string.Equals(uri, redirectUri, StringComparison.Ordinal)));
        if (registeredMatch)
        {
            return true;
        }

        // If the client_id is explicitly registered, only its own registered RedirectUris are allowed
        // (never weaken a registered client's redirect_uri pinning via TrustCookieDomainClients).
        var registeredClient = FindClient(clientId);
        if (registeredClient != null)
        {
            return false;
        }

        // A shared identity is only ever handed to that client's own registered addresses
        return _config.TrustCookieDomainClients
               && IsWithinCookieDomain(redirectUri);
    }

    private bool IsWithinCookieDomain(string redirectUri)
    {
        if (string.IsNullOrWhiteSpace(_cookieDomain))
        {
            return false;
        }
        if (!Uri.TryCreate(redirectUri, UriKind.Absolute, out var uri))
        {
            return false;
        }
        // Anyone on the network could read a code sent over plain HTTP. Clients that need it can be registered
        if (uri.Scheme != Uri.UriSchemeHttps)
        {
            return false;
        }
        // Reject fragments and embedded credentials per RFC 6749 §3.1.2
        if (!string.IsNullOrEmpty(uri.Fragment) || !string.IsNullOrEmpty(uri.UserInfo))
        {
            return false;
        }

        var domain = _cookieDomain.Trim();
        if (domain.StartsWith('.'))
        {
            // Leading-dot cookie domain convention (see PlexSsoConfig.CookieDomain): matches the
            // bare domain itself and any subdomain of it.
            var bareDomain = domain[1..];
            return string.Equals(uri.Host, bareDomain, StringComparison.OrdinalIgnoreCase)
                   || uri.Host.EndsWith("." + bareDomain, StringComparison.OrdinalIgnoreCase);
        }

        return string.Equals(uri.Host, domain, StringComparison.OrdinalIgnoreCase);
    }

    public string GetServiceName(string clientId)
    {
        var client = FindClient(clientId);
        return string.IsNullOrWhiteSpace(client?.ServiceName) ? clientId : client.ServiceName;
    }

    public bool IsKnownAudience(string audience)
    {
        return !string.IsNullOrWhiteSpace(audience)
               && (_config.TrustCookieDomainClients || FindClient(audience) != null);
    }

    public bool UsesSharedIdentity(string clientId)
    {
        return GetSharedSubject(FindClient(clientId)) != null;
    }

    public bool IncludesScope(string scope, string wanted)
    {
        return string.IsNullOrWhiteSpace(scope) || scope.Split(' ').Contains(wanted, StringComparer.Ordinal);
    }

    public Uri GetBackchannelLogoutUri(string clientId)
    {
        return Uri.TryCreate(FindClient(clientId)?.BackchannelLogoutUri?.Trim(), UriKind.Absolute, out var uri) && IsHttp(uri)
            ? uri
            : null;
    }

    public string CreateLogoutToken(OidcSession session)
    {
        var now = DateTime.UtcNow;
        var claims = new Dictionary<string, object>
        {
            [JwtRegisteredClaimNames.Jti] = Base64UrlEncoder.Encode(RandomNumberGenerator.GetBytes(16)),
            [JwtRegisteredClaimNames.Sid] = session.SessionId,
            ["events"] = new Dictionary<string, object> { [BackchannelLogoutEvent] = new Dictionary<string, object>() }
        };
        if (session.Subject != null)
        {
            claims[JwtRegisteredClaimNames.Sub] = session.Subject;
        }
        return new JsonWebTokenHandler().CreateToken(new SecurityTokenDescriptor
        {
            // Distinguishes it from ID tokens, which are otherwise signed by the same key for the same audience
            TokenType = LogoutTokenType,
            // Clients follow the current issuer, so one set since this session began wins
            Issuer = string.IsNullOrWhiteSpace(_config.Issuer) ? session.Issuer : _config.Issuer.TrimEnd('/'),
            Audience = session.ClientId,
            IssuedAt = now,
            NotBefore = now,
            Expires = now.AddMinutes(2),
            Claims = claims,
            SigningCredentials = new SigningCredentials(_signingKey, SecurityAlgorithms.RsaSha256)
        });
    }

    public OidcLogoutRequest ValidateLogoutRequest(Identity identity, string clientId, string idTokenHint,
                                                   string postLogoutRedirectUri, string state)
    {
        var request = new OidcLogoutRequest();
        if (!string.IsNullOrEmpty(idTokenHint))
        {
            var hint = ReadIdTokenHint(idTokenHint);
            if (hint == null || (!string.IsNullOrEmpty(clientId) && !hint.Audiences.Contains(clientId)))
            {
                return request;
            }
            clientId = hint.Audiences.First();
            // Other sites can send the browser here too, so skip asking only if the token belongs to this user
            request.NobodySignedIn = !identity.IsAuthenticated;
            request.Confirmed = identity.IsAuthenticated
                                && IsSessionIdFor(hint.Claims.FirstOrDefault(c => c.Type == JwtRegisteredClaimNames.Sid)?.Value,
                                    identity.UserIdentifier?.Value);
        }

        if (FindClient(clientId)?.PostLogoutRedirectUris?.Contains(postLogoutRedirectUri, StringComparer.Ordinal) == true
            && Uri.TryCreate(postLogoutRedirectUri, UriKind.Absolute, out var uri) && IsHttp(uri))
        {
            request.RedirectUri = string.IsNullOrEmpty(state)
                ? postLogoutRedirectUri
                : $"{postLogoutRedirectUri}{(postLogoutRedirectUri.Contains('?') ? "&" : "?")}state={Uri.EscapeDataString(state)}";
        }
        return request;
    }

    public string GetSessionId(string idTokenHint)
    {
        var hint = string.IsNullOrEmpty(idTokenHint) ? null : ReadIdTokenHint(idTokenHint);
        return hint?.Claims.FirstOrDefault(c => c.Type == JwtRegisteredClaimNames.Sid)?.Value;
    }

    private bool IsRevoked(OidcAuthCodeItem item)
    {
        return new[] { item.ClientId, null }.Any(client =>
            _codesRevoked.TryGetValue((item.Identity.UserIdentifier.Value, client), out var revoked)
            && item.IssueNumber <= revoked.IssueNumber);
    }

    public void RevokeAuthorizationCodes(string userIdentifier, string clientId = null)
    {
        _codesRevoked[(userIdentifier, clientId)] = (Interlocked.Read(ref _lastIssueNumber), DateTime.UtcNow);
        // Entries only matter while a code from before them could still be valid
        var expired = DateTime.UtcNow.AddSeconds(-_config.AuthorizationCodeLifetimeSeconds);
        foreach (var entry in _codesRevoked.Where(entry => entry.Value.At < expired))
        {
            _codesRevoked.TryRemove(entry);
        }
    }

    private JwtSecurityToken ReadIdTokenHint(string idToken)
    {
        try
        {
            new JwtSecurityTokenHandler().ValidateToken(idToken, new TokenValidationParameters
            {
                // Users routinely sign out long after the ID token expired
                ValidateLifetime = false,
                ValidateIssuer = !string.IsNullOrWhiteSpace(_config.Issuer),
                ValidIssuer = _config.Issuer?.TrimEnd('/'),
                AudienceValidator = (audiences, _, _) => audiences.Any(IsKnownAudience),
                ValidTypes = [IdTokenType],
                ValidAlgorithms = [SecurityAlgorithms.RsaSha256],
                IssuerSigningKey = _signingKey
            }, out var token);
            return token as JwtSecurityToken;
        }
        catch (Exception e) when (e is SecurityTokenException or ArgumentException)
        {
            return null;
        }
    }

    // Unique per sign-in and opaque to clients, but lets us recognise whose it is without storing it
    private string CreateSessionId(string userIdentifier)
    {
        var nonce = Base64UrlEncoder.Encode(RandomNumberGenerator.GetBytes(16));
        return $"{nonce}.{SignSessionId(nonce, userIdentifier)}";
    }

    private bool IsSessionIdFor(string sessionId, string userIdentifier)
    {
        var parts = sessionId?.Split('.');
        return parts?.Length == 2 && !string.IsNullOrEmpty(userIdentifier) && CryptographicOperations.FixedTimeEquals(
            Encoding.UTF8.GetBytes(parts[1]), Encoding.UTF8.GetBytes(SignSessionId(parts[0], userIdentifier)));
    }

    private string SignSessionId(string nonce, string userIdentifier)
    {
        return Base64UrlEncoder.Encode(HMACSHA256.HashData(_sessionIdKey, Encoding.UTF8.GetBytes($"{nonce}.{userIdentifier}")));
    }

    private static bool IsHttp(Uri uri) => uri.Scheme == Uri.UriSchemeHttps || uri.Scheme == Uri.UriSchemeHttp;

    private static string GetSharedSubject(OidcClient client)
    {
        return string.IsNullOrWhiteSpace(client?.SharedSubject) ? null : client.SharedSubject.Trim();
    }

    private static string GetDisplayName(Identity identity)
    {
        return string.IsNullOrWhiteSpace(identity.DisplayName?.Value) ? identity.Username.Value : identity.DisplayName.Value;
    }

    /// <summary>
    /// The user's access tier and all those below it, so that a client can name the lowest one it lets in, like
    /// minimumAccessTier does.
    /// </summary>
    private static string[] GetRoles(AccessTier tier)
    {
        // Clients make people administrators based on this, so anything unexpected gets nothing
        return tier switch
        {
            AccessTier.Owner => [nameof(AccessTier.Owner), nameof(AccessTier.HomeUser), nameof(AccessTier.NormalUser)],
            AccessTier.HomeUser => [nameof(AccessTier.HomeUser), nameof(AccessTier.NormalUser)],
            AccessTier.NormalUser => [nameof(AccessTier.NormalUser)],
            _ => []
        };
    }

    private OidcClient FindClient(string clientId)
    {
        return _config.Clients?.FirstOrDefault(client =>
            string.Equals(client.ClientId, clientId, StringComparison.Ordinal));
    }

    private bool IsClientAuthenticated(string clientId, string clientSecret)
    {
        // Registered clients may require a secret; clients without one (including cookie-domain trusted
        // clients) are public clients and should use PKCE instead.
        var expected = FindClient(clientId)?.ClientSecret;
        if (string.IsNullOrEmpty(expected))
        {
            return true;
        }
        return clientSecret != null && CryptographicOperations.FixedTimeEquals(
            Encoding.UTF8.GetBytes(expected), Encoding.UTF8.GetBytes(clientSecret));
    }

    private static bool IsPkceSatisfied(string codeChallenge, string codeVerifier)
    {
        if (string.IsNullOrEmpty(codeChallenge))
        {
            // A client that sends a verifier also sent a challenge, so someone removed it on the way (RFC 9700 4.8.2)
            return string.IsNullOrEmpty(codeVerifier);
        }
        if (string.IsNullOrEmpty(codeVerifier))
        {
            return false;
        }
        var computed = Base64UrlEncoder.Encode(SHA256.HashData(Encoding.ASCII.GetBytes(codeVerifier)));
        return CryptographicOperations.FixedTimeEquals(
            Encoding.ASCII.GetBytes(computed), Encoding.ASCII.GetBytes(codeChallenge));
    }

    public string CreateAuthorizationCode(Identity identity, string clientId, string redirectUri, string nonce,
                                          string codeChallenge = null, string scope = null)
    {
        if (!IsRedirectUriAllowed(clientId, redirectUri))
        {
            return null;
        }
        if (_config.RequirePkce && string.IsNullOrEmpty(codeChallenge))
        {
            return null;
        }

        var code = Base64UrlEncoder.Encode(RandomNumberGenerator.GetBytes(32));
        var codeLifetime = Math.Clamp(_config.AuthorizationCodeLifetimeSeconds, 10, 600);
        var item = new OidcAuthCodeItem
        {
            ClientId = clientId,
            RedirectUri = redirectUri,
            Identity = identity,
            Nonce = nonce,
            CodeChallenge = codeChallenge,
            Scope = scope,
            IssueNumber = Interlocked.Increment(ref _lastIssueNumber),
            ExpiresAt = DateTime.UtcNow.AddSeconds(codeLifetime)
        };

        _authCodes.Set(code, item, new MemoryCacheEntryOptions
        {
            AbsoluteExpirationRelativeToNow = TimeSpan.FromSeconds(codeLifetime)
        });
        return code;
    }

    public OidcTokenResponse ExchangeCodeForToken(
        string issuer,
        string code,
        string clientId,
        string redirectUri,
        string clientSecret = null,
        string codeVerifier = null)
    {
        if (string.IsNullOrEmpty(code))
        {
            return null;
        }
        OidcAuthCodeItem item;
        // Codes are single use, including when redeemed twice at the same moment
        lock (_authCodes)
        {
            if (!_authCodes.TryGetValue(code, out item))
            {
                return null;
            }
            _authCodes.Remove(code);
        }

        if (item.ExpiresAt < DateTime.UtcNow || item.ClientId != clientId || item.RedirectUri != redirectUri)
        {
            return null;
        }
        if (IsRevoked(item))
        {
            return null;
        }
        if (!IsClientAuthenticated(clientId, clientSecret) || !IsPkceSatisfied(item.CodeChallenge, codeVerifier))
        {
            return null;
        }

        var tokenHandler = new JwtSecurityTokenHandler();
        var now = DateTime.UtcNow;

        // Only standard claims, plus the access tier. Never put the user's Plex access token (or other internal session
        // state) into a token handed to a relying party: it is a credential for the user's whole Plex account.
        var client = FindClient(clientId);
        var sharedSubject = GetSharedSubject(client);
        var userIdentifier = item.Identity.UserIdentifier.Value;
        var subject = sharedSubject ?? userIdentifier;
        var sessionId = CreateSessionId(userIdentifier);
        var claims = new List<Claim>
        {
            new Claim(JwtRegisteredClaimNames.Sub, subject),
            new Claim(JwtRegisteredClaimNames.Sid, sessionId),
            new Claim(JwtRegisteredClaimNames.Iss, issuer),
            new Claim(JwtRegisteredClaimNames.Aud, clientId),
            new Claim(JwtRegisteredClaimNames.Iat, new DateTimeOffset(now).ToUnixTimeSeconds().ToString(), ClaimValueTypes.Integer64),
            new Claim(JwtRegisteredClaimNames.Exp, new DateTimeOffset(now.AddSeconds(_config.AccessTokenLifetimeSeconds)).ToUnixTimeSeconds().ToString(), ClaimValueTypes.Integer64),
        };

        if (!string.IsNullOrEmpty(item.Nonce))
        {
            claims.Add(new Claim(JwtRegisteredClaimNames.Nonce, item.Nonce));
        }
        var includeProfile = IncludesScope(item.Scope, "profile");
        if (includeProfile)
        {
            claims.Add(new Claim(JwtRegisteredClaimNames.PreferredUsername, sharedSubject ?? item.Identity.Username.Value));
            claims.Add(new Claim(JwtRegisteredClaimNames.Name, sharedSubject ?? GetDisplayName(item.Identity)));
        }
        if (sharedSubject == null && IncludesScope(item.Scope, "email") && !string.IsNullOrEmpty(item.Identity.Email?.Value))
        {
            claims.Add(new Claim(JwtRegisteredClaimNames.Email, item.Identity.Email.Value));
            claims.Add(new Claim(JwtRegisteredClaimNames.EmailVerified,
                item.Identity.EmailVerified ? "true" : "false", ClaimValueTypes.Boolean));
        }
        if (sharedSubject == null && (includeProfile || IncludesScope(item.Scope, RolesClaim)))
        {
            // Always a list, even of one, as that is what clients expect
            claims.Add(new Claim(RolesClaim, JsonSerializer.Serialize(GetRoles(item.Identity.AccessTier)), JsonClaimValueTypes.JsonArray));
        }
        if (sharedSubject == null && includeProfile)
        {
            claims.Add(new Claim(Constants.AccessTierClaim, item.Identity.AccessTier.ToString()));
            if (item.Identity.Thumbnail?.Value is { Length: > 0 } picture && picture != "https://about:blank")
            {
                claims.Add(new Claim(JwtRegisteredClaimNames.Picture, picture));
            }
        }

        var idTokenDescriptor = new SecurityTokenDescriptor
        {
            Subject = new ClaimsIdentity(claims),
            Expires = now.AddSeconds(_config.AccessTokenLifetimeSeconds),
            SigningCredentials = new SigningCredentials(_signingKey, SecurityAlgorithms.RsaSha256)
        };

        var idToken = tokenHandler.CreateToken(idTokenDescriptor);
        var idTokenString = tokenHandler.WriteToken(idToken);

        // The same contents, but ID tokens end up in sign-out URLs so mustn't work as credentials
        idTokenDescriptor.TokenType = AccessTokenType;
        var accessToken = tokenHandler.WriteToken(tokenHandler.CreateToken(idTokenDescriptor));

        if (GetBackchannelLogoutUri(clientId) is { } backchannelLogoutUri)
        {
            _sessionStore?.Add(new OidcSession
            {
                SessionId = sessionId,
                ClientId = clientId,
                Issuer = issuer,
                // Naming a shared subject could sign out everyone who uses it, so those rely on the session ID alone
                Subject = sharedSubject == null ? subject : null,
                UserIdentifier = userIdentifier,
                Username = item.Identity.Username.Value,
                AccessTier = item.Identity.AccessTier.ToString(),
                AccessToken = item.Identity.AccessToken.Value,
                ServerIdentifier = item.Identity.ServerIdentifier.Value,
                BackchannelLogoutUri = backchannelLogoutUri.AbsoluteUri,
                CreatedAt = now
            });
        }

        // Signing out revokes codes and then ends sessions. If that happened since the check above, the session may have
        // been added too late to be ended, so check again now that it is there.
        if (IsRevoked(item))
        {
            _sessionStore?.Remove(sessionId);
            return null;
        }

        return new OidcTokenResponse
        {
            AccessToken = accessToken,
            IdToken = idTokenString,
            ExpiresIn = _config.AccessTokenLifetimeSeconds,
            TokenType = "Bearer"
        };
    }
}