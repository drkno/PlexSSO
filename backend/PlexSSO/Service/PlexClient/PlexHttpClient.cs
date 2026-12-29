using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Xml.Linq;
using Microsoft.Extensions.Logging;
using PlexSSO.Model.Types;

namespace PlexSSO.Service.PlexClient
{
    public class PlexHttpClient : IPlexClient
    {
        private static readonly TimeSpan EmailLookupTimeout = TimeSpan.FromSeconds(5);

        private readonly HttpClient _httpClient;
        private readonly ILogger<PlexHttpClient> _logger;
        private readonly Config.IConfigurationService _configurationService;

        public PlexHttpClient(ILogger<PlexHttpClient> logger, IHttpClientFactory clientFactory,
            Config.IConfigurationService configurationService)
        {
            _logger = logger;
            _configurationService = configurationService;
            _httpClient = clientFactory.CreateClient();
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
                var accessLevel = serverDetails.Where(x => x.Item1 == serverId)
                    .Select(x => x.Item2)
                    .FirstOrDefault();
                return accessLevel == default ? AccessTier.NoAccess : accessLevel;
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
            try
            {
                using var timeout = new CancellationTokenSource(EmailLookupTimeout);
                var json = await PerformGetRequest(token, "/api/v2/user", timeout.Token);
                using var doc = JsonDocument.Parse(json);
                // The address is compared too: ours came from sign-in, and "confirmed" is about the current one
                return doc.RootElement.TryGetProperty("confirmed", out var confirmed)
                       && confirmed.ValueKind == JsonValueKind.True
                       && doc.RootElement.TryGetProperty("email", out var current)
                       && current.ValueKind == JsonValueKind.String
                       && string.Equals(current.GetString(), email.Value, StringComparison.OrdinalIgnoreCase);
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
                .Select(x => (
                    x.Attribute("clientIdentifier")?.Value,
                    x.Attribute("owned")?.Value ?? "0",
                    x.Attribute("home")?.Value ?? "0"
                ));
        }

        private async Task<string> PerformGetRequest(AccessToken token, string path,
            CancellationToken cancellationToken = default)
        {
            var request = new HttpRequestMessage(HttpMethod.Get, "https://plex.tv" + path);
            request.Headers.Add("includeHttps", "1");
            request.Headers.Add("includeRelay", "1");
            request.Headers.Add("X-Plex-Product", "PlexSSO");
            request.Headers.Add("X-Plex-Version", "Plex OAuth");
            request.Headers.Add("X-Plex-Client-Identifier", "PlexSSOv2");
            request.Headers.Add("X-Plex-Token", token.Value);
            request.Headers.Add("Accept", "application/json");

            var response = await _httpClient.SendAsync(request, cancellationToken);
            response.EnsureSuccessStatusCode();

            var value = await response.Content.ReadAsStringAsync(cancellationToken);
            // Never log the request itself: its headers contain the user's Plex token
            _logger.LogTrace("Request: {method} {uri}\n\nResponse: {value}", request.Method, request.RequestUri, value);
            return value;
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