using System;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging;
using PlexSSO.Model;
using PlexSSO.Model.Internal;
using PlexSSO.Model.Types;
using PlexSSO.Service.PlexClient;

namespace PlexSSO.Service.Auth;

/// <summary>
/// Re-checks the access tier stored in the auth cookie against plex.tv so that users who lose (or change)
/// access to the Plex server lose (or change) access here too, without waiting for the cookie to expire.
/// When two-factor authentication is required, users who disable it on their Plex account also lose access.
///
/// Results are cached per access token rather than written back to the cookie, as most validations happen
/// within nginx auth_request sub-requests whose Set-Cookie headers never reach the browser.
/// </summary>
public class AccessTierRevalidator(
    IPlexClient plexClient,
    TwoFactorPolicy twoFactorPolicy,
    SessionService sessions,
    IMemoryCache cache,
    ILogger<AccessTierRevalidator> logger)
    : CookieAuthenticationEvents
{
    private static readonly TimeSpan RevalidationInterval = TimeSpan.FromMinutes(Constants.AccessTierRevalidationMinutes);
    private static readonly TimeSpan FailureRetryInterval = TimeSpan.FromMinutes(Constants.AccessTierFailureRetryMinutes);

    public override async Task ValidatePrincipal(CookieValidatePrincipalContext context)
    {
        var identity = new Identity(context.Principal?.Claims ?? []);
        if (!identity.IsAuthenticated)
        {
            return;
        }

        if (!sessions.IsValid(identity))
        {
            logger.LogDebug("Session for {user} was signed out or is too old", identity.Username);
            context.RejectPrincipal();
            await context.HttpContext.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
            return;
        }

        // Sessions are only valid for the server PlexSSO is currently configured for. Without this, changing the
        // server identifier would leave the previous server's users (and its owner) signed in indefinitely.
        var configuredServer = GetConfiguredServerIdentifier();
        if (configuredServer != null && identity.ServerIdentifier != configuredServer)
        {
            logger.LogWarning("Session for {user} was issued for a different Plex server, signing out", identity.Username);
            context.RejectPrincipal();
            await context.HttpContext.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
            return;
        }

        var currentTier = await GetCurrentAccessTier(identity);
        if (currentTier == AccessTier.Failure)
        {
            // plex.tv is unavailable, keep the existing tier rather than locking everyone out
            return;
        }

        if (currentTier == AccessTier.NoAccess)
        {
            logger.LogWarning("User {user} no longer has access to the Plex server, signing out", identity.Username);
            context.RejectPrincipal();
            await context.HttpContext.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
            return;
        }

        if (currentTier != identity.AccessTier)
        {
            logger.LogDebug("Access tier for {user} changed from {old} to {new}",
                identity.Username, identity.AccessTier, currentTier);
            identity.AccessTier = currentTier;
            context.ReplacePrincipal(new ClaimsPrincipal(
                new ClaimsIdentity(identity.AsClaims(), CookieAuthenticationDefaults.AuthenticationScheme)));
            context.ShouldRenew = true;
        }
    }

    /// <summary>
    /// The access identity has right now, including the two-factor requirement. NoAccess if it was issued for a server
    /// PlexSSO is no longer configured for; Failure if this can't be determined, in which case keep what they had.
    /// </summary>
    public async Task<AccessTier> GetCurrentAccessTier(Identity identity)
    {
        var configuredServer = GetConfiguredServerIdentifier();
        if (configuredServer == null)
        {
            // The identifier can't be read right now (e.g. Preferences.xml unavailable): treat like plex.tv being down
            return AccessTier.Failure;
        }
        return identity.ServerIdentifier == configuredServer
            ? await GetCurrentAccessTier(identity, configuredServer)
            : AccessTier.NoAccess;
    }

    private ServerIdentifier GetConfiguredServerIdentifier()
    {
        try
        {
            return plexClient.GetPlexServerIdentifier();
        }
        catch (Exception e)
        {
            logger.LogError(e, "Could not read the configured Plex server identifier");
            return null;
        }
    }

    private async Task<AccessTier> GetCurrentAccessTier(Identity identity, ServerIdentifier serverIdentifier)
    {
        var cacheKey = GetCacheKey(identity.AccessToken, serverIdentifier);

        return await cache.GetOrCreateAsync(cacheKey, async entry =>
        {
            var tier = await plexClient.GetAccessTier(serverIdentifier, identity.AccessToken);
            if (tier is not (AccessTier.Failure or AccessTier.NoAccess))
            {
                var twoFactorSatisfied = await twoFactorPolicy.IsSatisfied(identity);
                tier = twoFactorSatisfied switch
                {
                    false => AccessTier.NoAccess,
                    // Status unavailable: treat like plex.tv being down and keep the existing tier
                    null => AccessTier.Failure,
                    true => tier
                };
            }
            entry.AbsoluteExpirationRelativeToNow = tier == AccessTier.Failure
                ? FailureRetryInterval
                : RevalidationInterval;
            return tier;
        });
    }

    private static string GetCacheKey(AccessToken token, ServerIdentifier serverIdentifier)
    {
        // Avoid holding raw Plex tokens as cache keys
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(token.Value));
        return $"{nameof(AccessTierRevalidator)}:{serverIdentifier?.Value}:{Convert.ToHexString(hash)}";
    }
}
