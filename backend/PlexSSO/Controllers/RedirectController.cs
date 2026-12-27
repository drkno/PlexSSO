using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging;
using PlexSSO.Extensions;
using PlexSSO.Model.API;
using PlexSSO.Model.Internal;
using PlexSSO.Model.Types;
using PlexSSO.Service;
using PlexSSO.Service.Auth;
using PlexSSO.Service.Config;

namespace PlexSSO.Controllers
{
    [ApiController]
    [Route("[controller]")]
    public class RedirectController : CommonAuthController
    {
        private static readonly Regex SubdomainRegex =
            new("^[A-Za-z0-9](?:[A-Za-z0-9-]{0,61}[A-Za-z0-9])?$", RegexOptions.Compiled);

        private readonly IConfigurationService _configurationService;
        private readonly IEnumerable<ITokenService> _tokenServices;
        private readonly IAuthValidator _authValidator;
        private readonly ILogger<RedirectController> _logger;

        public RedirectController(IConfigurationService configurationService,
                                  IEnumerable<ITokenService> tokenServices,
                                  IAuthValidator authValidator,
                                  ILogger<RedirectController> logger)
        {
            _configurationService = configurationService;
            _tokenServices = tokenServices;
            _authValidator = authValidator;
            _logger = logger;
        }

        [HttpGet("{*location}")]
        public async Task<BasicResponse> Get(string location)
        {
            // The first path segment becomes the subdomain of the redirect target. Anything other than a
            // plain DNS label (e.g. "evil.com#" or "evil.com?") would let the host portion escape our domain.
            var subdomain = location?.Split('/')[0];
            if (!IsValidSubdomain(subdomain))
            {
                // Deliberately not logging the value: it is attacker controlled
                _logger.LogWarning("Rejected redirect with an invalid subdomain");
                Response.StatusCode = 400;
                return new BasicResponse(false);
            }

            var redirectComponents = GetRedirectComponents(location);
            int redirectStatus;

            // Only mint a service session for users who are allowed into that service; everyone else just gets the
            // plain redirect, and the reverse proxy will then send them to login or show the block message.
            var service = IsAllowedToAccess(location)
                ? _tokenServices.FirstOrDefault(tokenService => tokenService.Matches(redirectComponents))
                : null;

            // The subdomain isn't necessarily the name the service's access rules use, so check that name as well
            if (service?.ServiceName != null
                && !string.Equals(service.ServiceName.Value, subdomain, StringComparison.Ordinal)
                && !IsAllowedToAccess(location, service.ServiceName))
            {
                service = null;
            }

            AuthenticationToken authToken;
            if (service != null && (authToken = await service.GetServiceToken(Identity)) != null)
            {
                redirectStatus = GenerateRedirect(authToken, redirectComponents);
            }
            else
            {
                redirectStatus = GenerateNormalRedirectUrl(redirectComponents);
            }

            Response.StatusCode = redirectStatus;
            return new BasicResponse(true);
        }

        private bool IsAllowedToAccess(string location, ServiceName serviceName = null)
        {
            if (!Identity.IsAuthenticated)
            {
                return false;
            }
            var spl = location.Split('/');
            var response = _authValidator.ValidateAuthenticationStatus(
                Identity,
                serviceName ?? new ServiceName(spl[0]),
                new ServiceUri("/" + string.Join('/', spl[1..])));
            return response.LoggedIn && !response.AccessBlocked;
        }

        private int GenerateRedirect(AuthenticationToken authenticationToken,
                                     (Protocol, string, string) redirectComponents)
        {
            var (protocol, host, path) = redirectComponents;
            var protoString = protocol == Protocol.Https ? "https://" : "http://";
            var location = string.IsNullOrWhiteSpace(authenticationToken.Location)
                ? path
                : authenticationToken.Location;
            var redirectSuccess = Response.Headers.TryAdd("Location", protoString + host + location);
            Response.Cookies.AppendWithoutEncoding(authenticationToken.CookieName, authenticationToken.CookieValue, new CookieOptions
            {
                HttpOnly = authenticationToken.HttpOnly,
                SameSite = SameSiteMode.Lax,
                Expires = authenticationToken.Expires,
                Domain = _configurationService.Config.CookieDomain,
                Path = "/",
                Secure = protocol == Protocol.Https
            });
            _logger.LogInformation("Performing service specific redirect to '{location}' with status {status}. Added Location header = {added}",
                StripLineBreaks(location), authenticationToken.StatusCode, redirectSuccess);
            return authenticationToken.StatusCode;
        }

        private int GenerateNormalRedirectUrl((Protocol, string, string) redirectComponents)
        {
            var (protocol, host, path) = redirectComponents;
            var protoString = protocol == Protocol.Https ? "https://" : "http://";
            var location = protoString + host + path;
            var redirectSuccess = Response.Headers.TryAdd("Location", location);
            _logger.LogInformation("Attempting redirect to '{location}' with status 302. Added Location header = {added}",
                StripLineBreaks(location), redirectSuccess);
            return 302;
        }

        // The path and query string are user controlled; prevent them forging additional log entries
        private static string StripLineBreaks(string value)
        {
            return value?.Replace("\r", string.Empty).Replace("\n", string.Empty);
        }

        public static bool IsValidSubdomain(string subdomain)
        {
            return !string.IsNullOrEmpty(subdomain) && SubdomainRegex.IsMatch(subdomain);
        }

        private (Protocol, string, string) GetRedirectComponents(string location)
        {
            var spl = location.Split('/');
            var host = GetHostWithPort(spl[0]);
            var path = "/" + string.Join('/', spl[1..]) + Request.QueryString.Value;
            return (Protocol, host, path);
        }

        private string GetHostWithPort(string subdomain)
        {
            var port = Request.Host.Port.HasValue ? $":{Request.Host.Port.Value}" : "";
            var spl = Request.Host.Host.Split('.');
            string host;
            if (spl.Length < 3)
            {
                host = "." + Request.Host.Host;
            }
            else
            {
                host = Request.Host.Host.Substring(Request.Host.Host.IndexOf('.'));
            }
            return subdomain + host + port;
        }
    }
}
