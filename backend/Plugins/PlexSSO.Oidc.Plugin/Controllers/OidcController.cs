using System;
using System.Linq;
using System.Net.Http.Headers;
using System.Text;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.Logging;
using Microsoft.IdentityModel.JsonWebTokens;
using PlexSSO.Service.Config;
using Microsoft.IdentityModel.Tokens;
using PlexSSO.Controllers;
using PlexSSO.Model.Types;
using PlexSSO.Oidc.Plugin.Model;
using PlexSSO.Oidc.Plugin.Service;
using PlexSSO.Service;
using PlexSSO.Service.Auth;
using PlexSSO.Service.PlexClient;

namespace PlexSSO.Oidc.Plugin.Controllers;

[ApiController]
public class OidcController(
    IOidcService oidcService,
    IConfigurationService configurationService,
    IAuthValidator authValidator,
    IPlexClient plexClient,
    IOidcSessionMonitor sessionMonitor,
    ILogger<OidcController> logger)
    : CommonAuthController
{
    private OidcConfig Config => configurationService.GetPluginConfig<OidcConfig>(OidcConstants.PluginName);

    [HttpGet("/.well-known/openid-configuration")]
    public ActionResult<OidcWellKnown> GetConfiguration()
    {
        if (!Config.Enabled)
        {
            return NotFound();
        }

        var issuer = GetIssuer();
        return new OidcWellKnown
        {
            Issuer = issuer,
            AuthorizationEndpoint = $"{issuer}/oidc/authorize",
            TokenEndpoint = $"{issuer}/oidc/token",
            JwksUri = $"{issuer}/oidc/jwks",
            UserinfoEndpoint = $"{issuer}/oidc/userinfo",
            EndSessionEndpoint = $"{issuer}/oidc/logout",
            BackchannelLogoutSupported = true,
            BackchannelLogoutSessionSupported = true,
            ScopesSupported = ["openid", "profile", "email", OidcService.RolesClaim],
            ResponseTypesSupported = ["code"],
            GrantTypesSupported = ["authorization_code"],
            SubjectTypesSupported = ["public"],
            IdTokenSigningAlgValuesSupported = ["RS256"],
            CodeChallengeMethodsSupported = ["S256"],
            TokenEndpointAuthMethodsSupported = ["client_secret_basic", "client_secret_post", "none"]
        };
    }

    [HttpGet("/oidc/jwks")]
    public ActionResult<JsonWebKeySet> GetJwks()
    {
        return Config.Enabled ? oidcService.GetJsonWebPublicKeySet() : NotFound();
    }

    [HttpGet("/oidc/authorize")]
    public async Task<IActionResult> Authorize(
        [FromQuery(Name = "response_type")] string responseType,
        [FromQuery(Name = "client_id")] string clientId,
        [FromQuery(Name = "redirect_uri")] string redirectUri,
        [FromQuery(Name = "state")] string state,
        [FromQuery(Name = "nonce")] string nonce,
        [FromQuery(Name = "code_challenge")] string codeChallenge = null,
        [FromQuery(Name = "code_challenge_method")] string codeChallengeMethod = null,
        [FromQuery(Name = "scope")] string scope = null)
    {
        if (!Config.Enabled)
        {
            return NotFound();
        }

        if (responseType != "code")
        {
            return BadRequest("Unsupported response_type");
        }

        if (!Identity.IsAuthenticated)
        {
            var returnUrl = Uri.EscapeDataString(Request.Path + Request.QueryString);
            return Redirect($"/sso/login?returnUrl={returnUrl}");
        }

        if (!oidcService.IsRedirectUriAllowed(clientId, redirectUri))
        {
            // client_id/redirect_uri is not a registered client (see IOidcService.IsRedirectUriAllowed).
            // Never redirect to an unvalidated redirect_uri - that would hand the caller an
            // authorization code for the current user's identity. Report the error directly instead.
            return UnauthorizedClient();
        }

        // From here on redirect_uri is trusted, so errors are reported back to the client as OAuth requires.
        if (!string.IsNullOrEmpty(codeChallenge) && codeChallengeMethod != "S256")
        {
            return RedirectWithError(redirectUri, state, "invalid_request", "Only the S256 code_challenge_method is supported");
        }
        if (Config.RequirePkce && string.IsNullOrEmpty(codeChallenge))
        {
            return RedirectWithError(redirectUri, state, "invalid_request", "code_challenge is required");
        }

        // Apply the same access tier and accessControls rules as the nginx auth_request endpoint.
        var serviceName = oidcService.GetServiceName(clientId);
        var access = authValidator.ValidateAuthenticationStatus(
            Identity,
            string.IsNullOrWhiteSpace(serviceName) ? null : new ServiceName(serviceName),
            new ServiceUri("/"));
        if (access.AccessBlocked || !access.LoggedIn)
        {
            return RedirectWithError(redirectUri, state, "access_denied", null);
        }

        if (!oidcService.UsesSharedIdentity(clientId) && oidcService.IncludesScope(scope, "email"))
        {
            Identity.EmailVerified = await plexClient.IsEmailConfirmed(Identity.AccessToken, Identity.Email);
        }

        var code = oidcService.CreateAuthorizationCode(Identity, clientId, redirectUri, nonce, codeChallenge, scope);
        if (code == null)
        {
            return UnauthorizedClient();
        }

        // For a shared identity this is the only record of who it was
        logger.LogInformation("{user} ({userId}) signed in to OIDC client {client}{shared}", Identity.Username,
            Identity.UserIdentifier, StripLineBreaks(clientId), oidcService.UsesSharedIdentity(clientId) ? " using its shared identity" : "");
        return Redirect(AppendQuery(redirectUri, state, ("code", code)));
    }

    [HttpPost("/oidc/token")]
    [EnableRateLimiting(OidcConstants.TokenRateLimitPolicy)]
    public IActionResult Token(
        [FromForm(Name = "grant_type")] string grantType,
        [FromForm(Name = "code")] string code,
        [FromForm(Name = "redirect_uri")] string redirectUri,
        [FromForm(Name = "client_id")] string clientId,
        [FromForm(Name = "client_secret")] string clientSecret = null,
        [FromForm(Name = "code_verifier")] string codeVerifier = null)
    {
        if (!Config.Enabled)
        {
            return NotFound();
        }

        if (grantType != "authorization_code")
        {
            return BadRequest(new
            {
                error = "unsupported_grant_type"
            });
        }

        // RFC 6749 §5.1: token responses must never be cached
        Response.Headers.CacheControl = "no-store";
        Response.Headers.Pragma = "no-cache";

        if (TryGetBasicCredentials(out var basicClientId, out var basicSecret))
        {
            if (!string.IsNullOrEmpty(clientId) && clientId != basicClientId)
            {
                return BadRequest(new { error = "invalid_client" });
            }
            clientId = basicClientId;
            clientSecret = basicSecret;
        }

        var response = oidcService.ExchangeCodeForToken(GetIssuer(), code, clientId, redirectUri, clientSecret, codeVerifier);
        if (response == null)
        {
            return BadRequest(new
            {
                error = "invalid_grant"
            });
        }

        return Ok(response);
    }

    /// <summary>
    /// The end_session_endpoint. Signing out has to happen on the sign-out page, as it asks the user first when the
    /// request can't be trusted.
    /// </summary>
    [HttpGet("/oidc/logout")]
    public IActionResult Logout()
    {
        return ShowSignOutPage(Request.QueryString.Value);
    }

    [HttpPost("/oidc/logout")]
    public IActionResult Logout(
        [FromForm(Name = "client_id")] string clientId = null,
        [FromForm(Name = "id_token_hint")] string idTokenHint = null,
        [FromForm(Name = "post_logout_redirect_uri")] string postLogoutRedirectUri = null,
        [FromForm(Name = "state")] string state = null)
    {
        var parameters = new[]
        {
            ("client_id", clientId), ("id_token_hint", idTokenHint),
            ("post_logout_redirect_uri", postLogoutRedirectUri), ("state", state)
        };
        return ShowSignOutPage(string.Join("&", parameters
            .Where(p => !string.IsNullOrEmpty(p.Item2))
            .Select(p => $"{p.Item1}={Uri.EscapeDataString(p.Item2)}")));
    }

    private IActionResult ShowSignOutPage(string parameters)
    {
        if (!Config.Enabled)
        {
            return NotFound();
        }
        // In the fragment, as browsers don't send that to servers: the ID token shouldn't end up in more logs
        Response.Headers.Location = "/sso/logout#" + parameters?.TrimStart('?');
        // 303 so the browser follows a POST with a GET
        return StatusCode(303);
    }

    /// <summary>Tells the sign-out page whether to ask the user first, and where to send them afterwards.</summary>
    [HttpPost("/oidc/logout/request")]
    public ActionResult<OidcLogoutRequest> LogoutRequest(
        [FromForm(Name = "client_id")] string clientId = null,
        [FromForm(Name = "id_token_hint")] string idTokenHint = null,
        [FromForm(Name = "post_logout_redirect_uri")] string postLogoutRedirectUri = null,
        [FromForm(Name = "state")] string state = null)
    {
        return Config.Enabled
            ? oidcService.ValidateLogoutRequest(Identity, clientId, idTokenHint, postLogoutRedirectUri, state)
            : NotFound();
    }

    /// <summary>
    /// Ends the client session an ID token was issued for. The sign-out page calls this as well as signing out, because
    /// by then the PlexSSO session has often expired and signing out alone wouldn't say whose session to end.
    /// </summary>
    [HttpPost("/oidc/logout/session")]
    [ValidateAntiForgeryToken]
    public IActionResult EndSession([FromForm(Name = "id_token_hint")] string idTokenHint = null)
    {
        if (!Config.Enabled)
        {
            return NotFound();
        }
        if (oidcService.GetSessionId(idTokenHint) is { } sessionId)
        {
            sessionMonitor.EndSession(sessionId);
        }
        return NoContent();
    }

    [HttpGet("/oidc/userinfo")]
    [Authorize(AuthenticationSchemes = JwtBearerDefaults.AuthenticationScheme + "," + CookieAuthenticationDefaults.AuthenticationScheme)]
    public ActionResult<OidcUserInfo> UserInfo()
    {
        if (!Config.Enabled)
        {
            return NotFound();
        }

        // A request can carry both, so read only the token's own claims, and match exactly: FindFirst ignores case, which
        // would confuse the token's "email" with the cookie's "Email".
        var token = User.Identities.FirstOrDefault(i => i.Claims.Any(c => c.Type == JwtRegisteredClaimNames.Sub));
        string Jwt(string type) => token?.Claims.FirstOrDefault(c => c.Type == type)?.Value;
        if (Jwt(JwtRegisteredClaimNames.Sub) is not { } subject)
        {
            if (!string.IsNullOrEmpty(Request.Headers.Authorization))
            {
                // The token was refused and only the cookie let this through. They may not be the same user, and for a
                // shared identity the client isn't meant to know who they really are.
                return Unauthorized();
            }
            // Signed in with a cookie: show the user their own details, e.g. to find their subject
            return new OidcUserInfo
            {
                Subject = Identity.UserIdentifier,
                Name = Identity.DisplayName?.Value ?? Identity.Username?.Value,
                PreferredUsername = Identity.Username,
                Email = Identity.Email,
                Picture = Identity.Thumbnail
            };
        }

        var roles = token.Claims.Where(c => c.Type == OidcService.RolesClaim).Select(c => c.Value).ToArray();
        // Only ever repeat what is in the token: for a client with a shared identity it isn't the real user
        return new OidcUserInfo
        {
            Subject = new UserIdentifier(subject),
            Name = Jwt(JwtRegisteredClaimNames.Name),
            PreferredUsername = Wrap(Jwt(JwtRegisteredClaimNames.PreferredUsername), v => new Username(v)),
            Email = Wrap(Jwt(JwtRegisteredClaimNames.Email), v => new Email(v)),
            EmailVerified = bool.TryParse(Jwt(JwtRegisteredClaimNames.EmailVerified), out var verified) ? verified : null,
            Picture = Wrap(Jwt(JwtRegisteredClaimNames.Picture), v => new Thumbnail(v)),
            Roles = roles.Length > 0 ? roles : null
        };
    }

    // Not necessarily a registered client when trustCookieDomainClients is on; prevent it forging log entries
    private static string StripLineBreaks(string value) => value.ReplaceLineEndings(string.Empty);

    private static T Wrap<T>(string value, Func<string, T> create) where T : class
        => value == null ? null : create(value);

    private BadRequestObjectResult UnauthorizedClient() => BadRequest(new
    {
        error = "unauthorized_client",
        error_description = "client_id/redirect_uri is not registered with this OIDC provider"
    });

    private RedirectResult RedirectWithError(string redirectUri, string state, string error, string description)
    {
        return description == null
            ? Redirect(AppendQuery(redirectUri, state, ("error", error)))
            : Redirect(AppendQuery(redirectUri, state, ("error", error), ("error_description", description)));
    }

    private static string AppendQuery(string redirectUri, string state, params (string Key, string Value)[] parameters)
    {
        var all = state == null ? parameters : parameters.Append((Key: "state", Value: state));
        var query = string.Join("&", all.Select(p => $"{p.Key}={Uri.EscapeDataString(p.Value)}"));
        var separator = redirectUri.Contains('?') ? "&" : "?";
        return $"{redirectUri}{separator}{query}";
    }

    private bool TryGetBasicCredentials(out string clientId, out string clientSecret)
    {
        clientId = clientSecret = null;
        if (!AuthenticationHeaderValue.TryParse(Request.Headers.Authorization.ToString(), out var header)
            || !string.Equals(header.Scheme, "Basic", StringComparison.OrdinalIgnoreCase)
            || string.IsNullOrEmpty(header.Parameter))
        {
            return false;
        }

        try
        {
            var decoded = Encoding.UTF8.GetString(Convert.FromBase64String(header.Parameter));
            var separator = decoded.IndexOf(':');
            if (separator < 0)
            {
                return false;
            }
            // RFC 6749 2.3.1: both parts are form-urlencoded before being base64 encoded
            clientId = Uri.UnescapeDataString(decoded[..separator].Replace('+', ' '));
            clientSecret = Uri.UnescapeDataString(decoded[(separator + 1)..].Replace('+', ' '));
            return true;
        }
        catch (FormatException)
        {
            return false;
        }
    }

    private string GetIssuer()
    {
        var configured = Config.Issuer;
        return string.IsNullOrWhiteSpace(configured)
            ? $"{(Protocol == Protocol.Https ? "https" : "http")}://{Request.Host}"
            : configured.TrimEnd('/');
    }
}
