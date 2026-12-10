using System;
using System.Linq;
using System.Net.Http.Headers;
using System.Text;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.IdentityModel.JsonWebTokens;
using PlexSSO.Service.Config;
using Microsoft.IdentityModel.Tokens;
using PlexSSO.Controllers;
using PlexSSO.Model.Types;
using PlexSSO.Oidc.Plugin.Model;
using PlexSSO.Oidc.Plugin.Service;
using PlexSSO.Service.Auth;

namespace PlexSSO.Oidc.Plugin.Controllers;

[ApiController]
public class OidcController(
    IOidcService oidcService,
    IConfigurationService configurationService,
    IAuthValidator authValidator)
    : CommonAuthController
{
    private OidcConfig Config => configurationService.GetPluginConfig<OidcConfig>(OidcConstants.PluginName);

    [HttpGet("/.well-known/openid-configuration")]
    public OidcWellKnown GetConfiguration()
    {
        var issuer = GetIssuer();
        return new OidcWellKnown
        {
            Issuer = issuer,
            AuthorizationEndpoint = $"{issuer}/oidc/authorize",
            TokenEndpoint = $"{issuer}/oidc/token",
            JwksUri = $"{issuer}/oidc/jwks",
            UserinfoEndpoint = $"{issuer}/oidc/userinfo",
            ScopesSupported = ["openid", "profile", "email"],
            ResponseTypesSupported = ["code"],
            GrantTypesSupported = ["authorization_code"],
            SubjectTypesSupported = ["public"],
            IdTokenSigningAlgValuesSupported = ["RS256"],
            CodeChallengeMethodsSupported = ["S256"],
            TokenEndpointAuthMethodsSupported = ["client_secret_basic", "client_secret_post", "none"]
        };
    }

    [HttpGet("/oidc/jwks")]
    public JsonWebKeySet GetJwks()
    {
        return oidcService.GetJsonWebPublicKeySet();
    }

    [HttpGet("/oidc/authorize")]
    public IActionResult Authorize(
        [FromQuery(Name = "response_type")] string responseType,
        [FromQuery(Name = "client_id")] string clientId,
        [FromQuery(Name = "redirect_uri")] string redirectUri,
        [FromQuery(Name = "state")] string state,
        [FromQuery(Name = "nonce")] string nonce,
        [FromQuery(Name = "code_challenge")] string codeChallenge = null,
        [FromQuery(Name = "code_challenge_method")] string codeChallengeMethod = null)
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

        var code = oidcService.CreateAuthorizationCode(Identity, clientId, redirectUri, nonce, codeChallenge);
        if (code == null)
        {
            return UnauthorizedClient();
        }

        return Redirect(AppendQuery(redirectUri, state, ("code", code)));
    }

    [HttpPost("/oidc/token")]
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

    [HttpGet("/oidc/userinfo")]
    [Authorize(AuthenticationSchemes = JwtBearerDefaults.AuthenticationScheme + "," + CookieAuthenticationDefaults.AuthenticationScheme)]
    public OidcUserInfo UserInfo()
    {
        // Bearer tokens carry the standard OIDC claim names; cookie sessions carry PlexSSO's own claims.
        string Jwt(string type) => User.FindFirst(type)?.Value;
        var username = Jwt(JwtRegisteredClaimNames.PreferredUsername) ?? Identity.Username?.Value;
        return new OidcUserInfo
        {
            Subject = Wrap(Jwt(JwtRegisteredClaimNames.Sub) ?? Identity.UserIdentifier?.Value, v => new UserIdentifier(v)),
            Name = Jwt(JwtRegisteredClaimNames.Name) ?? Identity.DisplayName?.Value ?? username,
            PreferredUsername = Wrap(username, v => new Username(v)),
            Email = Wrap(Jwt(JwtRegisteredClaimNames.Email) ?? Identity.Email?.Value, v => new Email(v)),
            Picture = Wrap(Jwt(JwtRegisteredClaimNames.Picture) ?? Identity.Thumbnail?.Value, v => new Thumbnail(v))
        };
    }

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
