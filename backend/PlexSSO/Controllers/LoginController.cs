using System;
using System.Net;
using System.Net.Http;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.Logging;
using PlexSSO.Model;
using PlexSSO.Model.API;
using PlexSSO.Model.Types;
using PlexSSO.Service;
using PlexSSO.Service.Auth;
using PlexSSO.Service.Config;
using PlexSSO.Service.PlexClient;

namespace PlexSSO.Controllers
{
    [ApiController]
    [Route(Constants.ControllerPath)]
    public class LoginController : CommonAuthController
    {
        private readonly ILogger<LoginController> _logger;
        private readonly IPlexClient _plexClient;
        private readonly IAuthValidator _authValidator;
        private readonly TwoFactorPolicy _twoFactorPolicy;
        private readonly SessionService _sessions;
        private readonly ITimeLimitedDataProtector _pinProtector;
        private readonly string _ownerIdentifier;
        private readonly ServerIdentifier _serverIdentifier;

        public LoginController(ILogger<LoginController> logger,
                               IPlexClient plexClient,
                               IAuthValidator authValidator,
                               TwoFactorPolicy twoFactorPolicy,
                               SessionService sessions,
                               IConfigurationService configurationService,
                               IDataProtectionProvider dataProtection)
        {
            _logger = logger;
            _plexClient = plexClient;
            _authValidator = authValidator;
            _twoFactorPolicy = twoFactorPolicy;
            _sessions = sessions;
            _ownerIdentifier = configurationService.Config.OwnerIdentifier;
            _pinProtector = dataProtection.CreateProtector("PlexSSO.Login").ToTimeLimitedDataProtector();
            _serverIdentifier = plexClient.GetPlexServerIdentifier();
        }

        /// <summary>
        /// Starts a sign-in at plex.tv. PlexSSO collects the user's token itself, instead of accepting one from the
        /// browser, as it can't tell whether a token it is given was meant for another application.
        /// </summary>
        [HttpPost("start")]
        [ValidateAntiForgeryToken]
        [EnableRateLimiting(RateLimits.LoginStart)]
        public async Task<ActionResult<LoginStartResponse>> Start()
        {
            PlexPin pin;
            try
            {
                pin = await _plexClient.CreateLoginPin();
            }
            catch (Exception e)
            {
                _logger.LogError(e, "Could not start a sign-in with Plex");
                return StatusCode(502, new BasicResponse(false));
            }
            // Only the browser that started a sign-in can complete it
            Response.Cookies.Append(Constants.LoginCookieName,
                _pinProtector.Protect(JsonSerializer.Serialize(pin), TimeSpan.FromMinutes(Constants.LoginExpireMinutes)),
                GetLoginCookieOptions(DateTimeOffset.UtcNow.AddMinutes(Constants.LoginExpireMinutes)));
            return new LoginStartResponse { AuthUrl = _plexClient.GetLoginUrl(pin) };
        }

        /// <summary>Signs the user in once they are done at plex.tv. Returns 202 until then, so call this repeatedly.</summary>
        [HttpPost("complete")]
        [ValidateAntiForgeryToken]
        [EnableRateLimiting(RateLimits.LoginComplete)]
        public async Task<ActionResult<SsoResponse>> Complete([FromBody] LoginPost data)
        {
            AccessToken token;
            try
            {
                if (GetPin() is not { } pin)
                {
                    return WithStatus(GetErrorResponse());
                }
                token = await _plexClient.GetLoginToken(pin);
            }
            catch (HttpRequestException e) when (e.StatusCode == HttpStatusCode.NotFound)
            {
                Response.Cookies.Delete(Constants.LoginCookieName, GetLoginCookieOptions(null));
                return WithStatus(GetErrorResponse());
            }
            catch (Exception e)
            {
                // Most likely temporary, and the browser asks again
                _logger.LogWarning(e, "Could not check on a sign-in with Plex");
                token = null;
            }
            if (token == null)
            {
                return Accepted();
            }

            Response.Cookies.Delete(Constants.LoginCookieName, GetLoginCookieOptions(null));
            return WithStatus(await Login(token, data?.Remember == true));
        }

        // The status has to be set here: MVC replaces Response.StatusCode when an ActionResult holds a plain value
        private static ObjectResult WithStatus(SsoResponse response) => new(response) { StatusCode = response.Status };

        private PlexPin GetPin()
        {
            if (!Request.Cookies.TryGetValue(Constants.LoginCookieName, out var cookie))
            {
                return null;
            }
            try
            {
                return JsonSerializer.Deserialize<PlexPin>(_pinProtector.Unprotect(cookie));
            }
            catch (CryptographicException)
            {
                return null;
            }
        }

        private CookieOptions GetLoginCookieOptions(DateTimeOffset? expires) => new()
        {
            HttpOnly = true,
            SameSite = SameSiteMode.Strict,
            Secure = Request.IsHttps,
            Path = $"/{Constants.ApiPrefix}login",
            Expires = expires
        };

        private async Task<SsoResponse> Login(AccessToken token, bool remember)
        {
            try
            {
                Identity.AccessToken = token;
                Identity.ServerIdentifier = _serverIdentifier;

                // Always set the AccessTier even if already logged in, as the user may have changed since last login
                Identity.AccessTier = await _plexClient.GetAccessTier(_serverIdentifier, Identity.AccessToken);

                if (Identity.AccessTier == AccessTier.Failure)
                {
                    Identity.AccessTier = AccessTier.NoAccess;
                    Identity.IsAuthenticated = false;
                    return GetErrorResponse();
                }

                var user = await _plexClient.GetUserInfo(Identity.AccessToken);
                Identity.UserIdentifier = user.UserIdentifier;
                Identity.Email = user.Email;
                Identity.Username = user.Username;
                Identity.DisplayName = user.DisplayName;
                Identity.Thumbnail = user.Thumbnail;

                var twoFactorSatisfied = await _twoFactorPolicy.IsSatisfied(Identity);
                if (twoFactorSatisfied != true)
                {
                    _logger.LogWarning("Blocked login for {user}: two-factor authentication is required but {state}",
                        Identity.Username, twoFactorSatisfied == null ? "its status could not be retrieved" : "is not enabled");
                    Identity.AccessTier = AccessTier.NoAccess;
                    Identity.IsAuthenticated = false;
                    return new SsoResponse(true, false, true, AccessTier.NoAccess, 403, _twoFactorPolicy.RequiredMessage);
                }

                Identity.IsAuthenticated = true;
                if (Identity.AccessTier == AccessTier.Owner && string.IsNullOrWhiteSpace(_ownerIdentifier))
                {
                    _logger.LogWarning("{user} signed in as the server owner. If that is right, set \"ownerIdentifier\" " +
                                       "in config.json so nobody else ever can. See Readme.md", Identity.Username);
                }
                _sessions.Start(HttpContext, Identity, remember);

                var identity = new ClaimsIdentity(
                    Identity.AsClaims(),
                    CookieAuthenticationDefaults.AuthenticationScheme
                );

                var authProperties = new AuthenticationProperties
                {
                    AllowRefresh = true,
                    ExpiresUtc = DateTimeOffset.UtcNow.AddDays(
                        remember ? Constants.RememberedCookieExpireDays : Constants.CookieExpireDays),
                    IsPersistent = true
                };

                await HttpContext.SignInAsync(
                    CookieAuthenticationDefaults.AuthenticationScheme,
                    new ClaimsPrincipal(identity),
                    authProperties
                );

                var response = _authValidator.ValidateAuthenticationStatus(Identity, ServiceName, ServiceUri);
                return response;
            }
            catch (Exception e)
            {
                _logger.LogError("Failed to log user in: {e}", e);
                Identity.AccessTier = AccessTier.NoAccess;
                Identity.IsAuthenticated = false;
                return GetErrorResponse();
            }
        }

        private SsoResponse GetErrorResponse()
        {
            return new SsoResponse(false,
                Identity.IsAuthenticated,
                true,
                AccessTier.NoAccess,
                400,
                "An error occurred");
        }
    }
}
