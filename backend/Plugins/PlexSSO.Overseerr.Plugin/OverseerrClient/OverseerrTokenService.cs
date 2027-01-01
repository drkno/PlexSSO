using System;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using PlexSSO.Extensions;
using PlexSSO.Model;
using PlexSSO.Model.Internal;
using PlexSSO.Model.Types;
using PlexSSO.Overseerr.Plugin.Model;
using PlexSSO.Service;
using PlexSSO.Service.Config;

namespace PlexSSO.Overseerr.Plugin.OverseerrClient
{
    public class OverseerrTokenService : ITokenService
    {
        public const string HttpClientName = "PlexSSO.Overseerr";
        private const string OverseerrCookieName = "connect.sid";

        private readonly HttpClient _httpClient;
        private readonly IConfigurationService _configurationService;
        private readonly ILogger<OverseerrTokenService> _logger;

        public OverseerrTokenService(IHttpClientFactory clientFactory,
                                     IConfigurationService configurationService,
                                     ILogger<OverseerrTokenService> logger)
        {
            _httpClient = clientFactory.CreateClient(HttpClientName);
            _configurationService = configurationService;
            _logger = logger;
        }

        public ServiceName ServiceName { get; } = new(OverseerrConstants.PluginName);

        public bool Matches((Protocol, string, string) redirectComponents)
        {
            var (_, hostname, _) = redirectComponents;
            return HostnameMatcher.Matches(GetHostname(), hostname);
        }

        public async Task<AuthenticationToken> GetServiceToken(Identity identity)
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, GetHostname() + "/api/v1/auth/plex");
            request.Content = new StringContent(
                System.Text.Json.JsonSerializer.Serialize(new { authToken = identity.AccessToken.Value }), Encoding.UTF8, "application/json");
            request.Headers.Add("Accept", "application/json");
            request.Headers.Add("User-Agent", "PlexSSO/2");

            using var response = await _httpClient.SendAsync(request);
            response.EnsureSuccessStatusCode();

            var cookie = response.Headers.GetCookies()
                .FirstOrDefault(c => c.Name == OverseerrCookieName);

            if (cookie == null)
            {
                _logger.LogError("Authentication cookie was not returned from Overseerr (HTTP {StatusCode})", (int)response.StatusCode);
                return null;
            }

            return new AuthenticationToken(
                OverseerrCookieName,
                Uri.UnescapeDataString(cookie.Value.Value),
                cookie.Expires ?? DateTimeOffset.Now.AddDays(Constants.RedirectCookieExpireDays),
                "/"
            );
        }

        private string GetHostname()
        {
            return _configurationService
                .GetPluginConfig<OverseerrConfig>(OverseerrConstants.PluginName)
                .PublicHostname ?? "";
        }
    }
}
