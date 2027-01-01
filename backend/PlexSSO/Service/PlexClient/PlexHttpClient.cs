using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Xml.Linq;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging;
using PlexSSO.Model.Types;

namespace PlexSSO.Service.PlexClient
{
    public class PlexHttpClient : IPlexClient
    {
        // Nothing here should keep a request, or the check on OIDC sessions, waiting for long
        private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);
        private static readonly TimeSpan EmailLookupTimeout = TimeSpan.FromSeconds(5);
        private static readonly TimeSpan ConfirmedEmailCacheDuration = TimeSpan.FromMinutes(10);

        private readonly HttpClient _httpClient;
        private readonly ILogger<PlexHttpClient> _logger;
        private readonly Config.IConfigurationService _configurationService;
        private readonly IMemoryCache _cache;

        public PlexHttpClient(ILogger<PlexHttpClient> logger, IHttpClientFactory clientFactory,
            Config.IConfigurationService configurationService, IMemoryCache cache)
        {
            _logger = logger;
            _configurationService = configurationService;
            _cache = cache;
            _httpClient = clientFactory.CreateClient();
            _httpClient.Timeout = Timeout;
        }

        public ServerIdentifier GetPlexServerIdentifier()
        {
            var config = _configurationService.Config;
            if (config.ServerIdentifier == null)
            {
                var xml = File.ReadAllText(config.PlexPreferencesFile ?? "Preferences.xml");
                var xmlDoc = XDocument.Parse(xml).Root;
                var id = xmlDoc?.Attribute("ProcessedMachineIdentifier")?.Value;
                config.ServerIdentifier = id == null ? null : new ServerIdentifier(id);
            }

            return config.ServerIdentifier;
        }

        public async Task<AccessTier> GetAccessTier(ServerIdentifier serverId, AccessToken token)
        {
            try
            {
                var servers = await GetServers(token);
                var serverDetails = GetServerDetails(servers);
                var tiers = serverDetails.Where(x => x.Item1 == serverId)
                    .Select(x => x.Item2)
                    .ToArray();
                // Someone else's server can have the same identifier, so unless they own one (checked below), go by the
                // entry that gives the least access
                var accessLevel = tiers.Contains(AccessTier.Owner) ? AccessTier.Owner : tiers.DefaultIfEmpty().Max();
                if (accessLevel == default)
                {
                    return AccessTier.NoAccess;
                }

                var owner = _configurationService.Config.OwnerIdentifier?.Trim();
                if (string.IsNullOrEmpty(owner))
                {
                    return accessLevel;
                }
                if (accessLevel == AccessTier.Owner)
                {
                    var user = await GetUserInfo(token);
                    if (!string.Equals(user.UserIdentifier.Value, owner, StringComparison.OrdinalIgnoreCase))
                    {
                        _logger.LogError("{user} ({userId}) claims to own the Plex server, but isn't the configured " +
                                         "ownerIdentifier. Refusing access", user.Username, user.UserIdentifier);
                        return AccessTier.NoAccess;
                    }
                    await RememberOwnerAccountId(token, owner);
                }
                else
                {
                    var verifiedTier = await VerifySharedServerOwnerAndTier(serverId, token, accessLevel);
                    if (verifiedTier == AccessTier.NoAccess)
                    {
                        _logger.LogError("Refusing access to a user of a Plex server that has the configured serverIdentifier, but " +
                                         "belongs to someone other than the configured ownerIdentifier. If the owner has changed, " +
                                         "remove ownerAccountId from config.json");
                        return AccessTier.NoAccess;
                    }
                    accessLevel = verifiedTier;
                }
                return accessLevel;
            }
            catch (HttpRequestException e) when (e.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
            {
                // The token itself was rejected (signed out / revoked), which is distinct from plex.tv being unavailable
                _logger.LogWarning("Plex rejected access token while retrieving access tier: {status}", e.StatusCode);
                return AccessTier.NoAccess;
            }
            catch (Exception e)
            {
                _logger.LogError(e, "Retrieving access tier failed");
                return AccessTier.Failure;
            }
        }

        /// <summary>
        /// Verifies the server was shared by its configured owner and derives the shared access tier
        /// from the owner's own server entry so a spoofed server with the same clientIdentifier cannot
        /// escalate a NormalUser to HomeUser.
        /// </summary>
        private async Task<AccessTier> VerifySharedServerOwnerAndTier(ServerIdentifier serverId, AccessToken token, AccessTier xmlAccessLevel)
        {
            if (_configurationService.Config.OwnerAccountId is not { } ownerId)
            {
                // Not known until the owner signs in. Until then anyone could have shared this server from their own Plex Home
                if (xmlAccessLevel == AccessTier.HomeUser)
                {
                    _logger.LogWarning("Treating a Plex Home user as a normal user, because who shared the server can't be " +
                                       "checked until the account set as ownerIdentifier signs in");
                    return AccessTier.NormalUser;
                }
                return xmlAccessLevel;
            }
            using var doc = JsonDocument.Parse(await PerformGetRequest(token, "/api/v2/resources"));
            var matchingServers = doc.RootElement.EnumerateArray()
                .Where(x => x.TryGetProperty("clientIdentifier", out var id) && id.ValueKind == JsonValueKind.String
                            && new ServerIdentifier(id.GetString()) == serverId)
                // If "provides" is present, require it to include "server" (players/apps have arbitrary IDs)
                .Where(x => !x.TryGetProperty("provides", out var provides)
                            || (provides.ValueKind == JsonValueKind.String
                                && (provides.GetString() ?? string.Empty).Split(',')
                                    .Any(p => p.Trim().Equals("server", StringComparison.OrdinalIgnoreCase))))
                .Select(x => (
                    OwnerId: x.TryGetProperty("ownerId", out var id) && id.ValueKind == JsonValueKind.Number ? id.GetInt64() : (long?)null,
                    Home: x.TryGetProperty("home", out var h) && h.ValueKind is JsonValueKind.True or JsonValueKind.False ? h.GetBoolean() : (bool?)null
                ))
                .ToArray();

            if (matchingServers.Length == 0)
            {
                return AccessTier.NoAccess;
            }
            if (matchingServers.All(s => s.OwnerId == null))
            {
                // Only plex.tv decides whether to say, not whoever shared the server, so don't lock everyone out over it
                _logger.LogWarning("plex.tv didn't say who owns the Plex server, so that couldn't be checked");
                return xmlAccessLevel;
            }

            var ownerMatches = matchingServers.Where(s => s.OwnerId == ownerId).ToArray();
            if (ownerMatches.Length == 0)
            {
                return AccessTier.NoAccess;
            }
            // Derive HomeUser vs NormalUser strictly from the verified owner's server entry when present
            if (ownerMatches.Any(s => s.Home.HasValue))
            {
                return ownerMatches.Any(s => s.Home == true) ? AccessTier.HomeUser : AccessTier.NormalUser;
            }
            return xmlAccessLevel;
        }

        private async Task RememberOwnerAccountId(AccessToken token, string owner)
        {
            try
            {
                using var doc = JsonDocument.Parse(await PerformGetRequest(token, "/api/v2/user"));
                var id = doc.RootElement.GetProperty("id").GetInt64();
                if (string.Equals(doc.RootElement.GetProperty("uuid").GetString(), owner, StringComparison.OrdinalIgnoreCase)
                    && _configurationService.Config.OwnerAccountId != id)
                {
                    _configurationService.Config.OwnerAccountId = id;
                    _configurationService.SaveConfig();
                }
            }
            catch (Exception e)
            {
                // They are the owner either way. Tried again the next time they are checked
                _logger.LogWarning(e, "Could not look up or save the server owner's account ID");
            }
        }

        public async Task<PlexPin> CreateLoginPin()
        {
            using var doc = JsonDocument.Parse(await PerformRequest(HttpMethod.Post, "/api/v2/pins?strong=true"));
            return new PlexPin(doc.RootElement.GetProperty("id").ToString(), doc.RootElement.GetProperty("code").GetString());
        }

        public string GetLoginUrl(PlexPin pin)
        {
            return $"https://app.plex.tv/auth/#!?clientID={Uri.EscapeDataString(ClientIdentifier)}&code={Uri.EscapeDataString(pin.Code)}";
        }

        public async Task<AccessToken> GetLoginToken(PlexPin pin)
        {
            using var doc = JsonDocument.Parse(await PerformRequest(HttpMethod.Get,
                $"/api/v2/pins/{Uri.EscapeDataString(pin.Id)}?code={Uri.EscapeDataString(pin.Code)}"));
            return doc.RootElement.TryGetProperty("authToken", out var token)
                   && token.ValueKind == JsonValueKind.String && token.GetString() is { Length: > 0 } value
                ? new AccessToken(value)
                : null;
        }

        public async Task<User> GetUserInfo(AccessToken token)
        {
            var xml = await PerformGetRequest(token, "/users/account");
            var xmlDoc = XDocument.Parse(xml).Root;
            var username = xmlDoc?.Element("username")?.Value ?? string.Empty;

            return new User(
                username,
                xmlDoc?.Attribute("title")?.Value ?? username,
                xmlDoc?.Element("email")?.Value ?? string.Empty,
                xmlDoc?.Attribute("thumb")?.Value ?? string.Empty,
                xmlDoc?.Attribute("uuid")?.Value ?? string.Empty
            );
        }

        public async Task<bool?> IsTwoFactorEnabled(AccessToken token)
        {
            try
            {
                var json = await PerformGetRequest(token, "/api/v2/user");
                using var doc = JsonDocument.Parse(json);
                return doc.RootElement.TryGetProperty("twoFactorEnabled", out var value)
                       && value.ValueKind is JsonValueKind.True or JsonValueKind.False
                    ? value.GetBoolean()
                    : null;
            }
            catch (Exception e)
            {
                _logger.LogError(e, "Retrieving two-factor authentication status failed");
                return null;
            }
        }

        public async Task<bool> IsEmailConfirmed(AccessToken token, Email email)
        {
            if (string.IsNullOrWhiteSpace(email?.Value))
            {
                return false;
            }
            var cacheKey = "email-confirmed:" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token.Value + "\n" + email.Value)));
            if (_cache.TryGetValue(cacheKey, out _))
            {
                return true;
            }
            try
            {
                using var timeout = new CancellationTokenSource(EmailLookupTimeout);
                var json = await PerformGetRequest(token, "/api/v2/user", timeout.Token);
                using var doc = JsonDocument.Parse(json);
                // The address is compared too: ours came from sign-in, and "confirmed" is about the current one
                var isConfirmed = doc.RootElement.TryGetProperty("confirmed", out var confirmed)
                       && confirmed.ValueKind == JsonValueKind.True
                       && doc.RootElement.TryGetProperty("email", out var current)
                       && current.ValueKind == JsonValueKind.String
                       && string.Equals(current.GetString(), email.Value, StringComparison.OrdinalIgnoreCase);
                if (isConfirmed)
                {
                    _cache.Set(cacheKey, true, ConfirmedEmailCacheDuration);
                }
                return isConfirmed;
            }
            catch (Exception e)
            {
                _logger.LogError(e, "Retrieving email confirmation status failed");
                return false;
            }
        }

        private async Task<IEnumerable<(string, string, string)>> GetServers(AccessToken token)
        {
            var xml = await PerformGetRequest(token, "/api/resources");
            var xmlDoc = XDocument.Parse(xml).Root;
            return xmlDoc
                ?.Elements("Device")
                // Accounts also list players and apps, whose identifiers their users can choose
                .Where(x => (x.Attribute("provides")?.Value ?? string.Empty).Split(',')
                    .Any(provided => provided.Trim().Equals("server", StringComparison.OrdinalIgnoreCase)))
                .Select(x => (
                    x.Attribute("clientIdentifier")?.Value,
                    x.Attribute("owned")?.Value ?? "0",
                    x.Attribute("home")?.Value ?? "0"
                ));
        }

        private string ClientIdentifier => _configurationService.Config.PlexClientIdentifier ?? "PlexSSO";

        private Task<string> PerformGetRequest(AccessToken token, string path, CancellationToken cancellationToken = default)
        {
            return PerformRequest(HttpMethod.Get, path, token, cancellationToken);
        }

        private async Task<string> PerformRequest(HttpMethod method, string path, AccessToken token = null,
            CancellationToken cancellationToken = default)
        {
            using var request = new HttpRequestMessage(method, "https://plex.tv" + path);
            request.Headers.Add("includeHttps", "1");
            request.Headers.Add("includeRelay", "1");
            request.Headers.Add("X-Plex-Product", "PlexSSO");
            request.Headers.Add("X-Plex-Version", "Plex OAuth");
            request.Headers.Add("X-Plex-Client-Identifier", ClientIdentifier);
            if (token != null)
            {
                request.Headers.Add("X-Plex-Token", token.Value);
            }
            request.Headers.Add("Accept", "application/json");

            using var response = await _httpClient.SendAsync(request, cancellationToken);
            // Never log headers, query strings or bodies: they contain Plex tokens and sign-in codes
            _logger.LogTrace("{method} {path} returned {status}", method, path.Split('?')[0], (int)response.StatusCode);
            response.EnsureSuccessStatusCode();
            return await response.Content.ReadAsStringAsync(cancellationToken);
        }

        private IEnumerable<(ServerIdentifier, AccessTier)> GetServerDetails(
            IEnumerable<(string, string, string)> servers)
        {
            return servers.Select(x =>
            {
                var accessLevel = AccessTier.NormalUser;
                if (x.Item2 == "1")
                {
                    accessLevel = AccessTier.Owner;
                }
                else if (x.Item3 == "1")
                {
                    accessLevel = AccessTier.HomeUser;
                }

                return (
                    new ServerIdentifier(x.Item1),
                    accessLevel
                );
            });
        }
    }
}