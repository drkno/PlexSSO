using Microsoft.IdentityModel.Tokens;
using PlexSSO.Model.Internal;
using PlexSSO.Oidc.Plugin.Model;

namespace PlexSSO.Oidc.Plugin.Service;

public interface IOidcService
{
    JsonWebKeySet GetJsonWebPublicKeySet();
    SecurityKey GetSigningKey();

    /// <summary>
    /// Returns true only if clientId/redirectUri is an exact match for a registered
    /// <see cref="Model.OidcClient"/>, or (when opted in) redirectUri's host falls under the
    /// server's cookie domain. Used to decide whether /oidc/authorize may issue a code and redirect
    /// - callers must never redirect to redirectUri when this returns false.
    /// </summary>
    bool IsRedirectUriAllowed(string clientId, string redirectUri);

    /// <summary>
    /// Creates and returns a new authorization code for identity, or null if clientId/redirectUri is
    /// not permitted (see <see cref="IsRedirectUriAllowed"/>). Callers must not redirect the user
    /// anywhere on a null result.
    /// </summary>
    string CreateAuthorizationCode(Identity identity, string clientId, string redirectUri, string nonce,
                                   string codeChallenge = null, string scope = null);

    /// <summary>
    /// Whether a client that asked for these scopes should be given the claims of wanted. One that didn't say gets them all.
    /// </summary>
    bool IncludesScope(string scope, string wanted);

    /// <summary>
    /// Redeems a code. Returns null unless the code is valid, unexpired, issued to clientId/redirectUri, the
    /// client authenticated with its secret (if it has one), and codeVerifier satisfies the PKCE challenge
    /// (if one was sent to /oidc/authorize).
    /// </summary>
    OidcTokenResponse ExchangeCodeForToken(string issuer, string code, string clientId, string redirectUri,
                                           string clientSecret = null, string codeVerifier = null);

    /// <summary>The accessControls service name that logins for clientId are checked against.</summary>
    string GetServiceName(string clientId);

    /// <summary>True if a bearer token audience names a client this provider may have issued tokens to.</summary>
    bool IsKnownAudience(string audience);

    /// <summary>True if every user of this client is presented to it as the same identity.</summary>
    bool UsesSharedIdentity(string clientId);

    /// <summary>Where to send logout tokens for clientId, or null if it has no valid address configured.</summary>
    System.Uri GetBackchannelLogoutUri(string clientId);

    /// <summary>A signed OIDC back-channel logout token that ends session at its client.</summary>
    string CreateLogoutToken(OidcSession session);

    /// <summary>Invalidates codes issued to this user so far that haven't been redeemed, for one client or all.</summary>
    void RevokeAuthorizationCodes(string userIdentifier, string clientId = null);

    /// <summary>The session ID in an ID token issued here (which may have expired), or null if it isn't genuine.</summary>
    string GetSessionId(string idTokenHint);

    /// <summary>
    /// Works out how to handle a client's logout request made in the browser of identity (which may be signed out).
    /// Never throws for invalid input: a request that doesn't check out is simply unconfirmed and has no redirect.
    /// </summary>
    OidcLogoutRequest ValidateLogoutRequest(Identity identity, string clientId, string idTokenHint,
                                            string postLogoutRedirectUri, string state);
}