using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using Microsoft.Extensions.Logging;
using PlexSSO.Extensions;
using PlexSSO.Model;
using PlexSSO.Model.API;
using PlexSSO.Model.Internal;
using PlexSSO.Model.Types;
using static PlexSSO.Model.Internal.PlexSsoConfig;

namespace PlexSSO.Service.Auth;

public class AuthenticationValidator(
    Config.IConfigurationService configurationService,
    ILogger<AuthenticationValidator> logger)
    : IAuthValidator
{
    private readonly ConcurrentDictionary<string, bool> _servicesWithoutUri = new(StringComparer.OrdinalIgnoreCase);

    public SsoResponse ValidateAuthenticationStatus(
        Identity identity,
        ServiceName serviceName,
        ServiceUri serviceUri
    )
    {
        if (!identity.IsAuthenticated || identity.AccessTier == AccessTier.Failure)
        {
            return new SsoResponse(
                success: true,
                loggedIn: false,
                blocked: true,
                AccessTier.NoAccess,
                status: 401,
                Constants.DefaultLoginRequiredMessage
            );
        }

        if (TryGetFirstMatchingAccessControl(serviceName, serviceUri, identity,
                out var matchingAccessControl))
        {
            logger.LogWarning("Blocked access to {serviceName} for user {user} by rule with path {path}",
                serviceName, identity.Username, matchingAccessControl.Path);

            var blockMessage = GetAccessBlockedMessage(matchingAccessControl);
            return new SsoResponse(
                true,
                identity.IsAuthenticated,
                true,
                AccessTier.NoAccess,
                status: 403,
                blockMessage
            );
        }

        if (identity.AccessTier == AccessTier.NoAccess)
        {
            logger.LogWarning("Blocked access for user {user}, they have no server access", identity.Username);
                
            var blockMessage = GetAccessBlockedMessage();
            return new SsoResponse(
                success: true,
                loggedIn: identity.IsAuthenticated,
                blocked: true,
                AccessTier.NoAccess,
                status: 403,
                blockMessage
            );
        }

        return new SsoResponse(
            success: true,
            loggedIn: identity.IsAuthenticated,
            blocked: false,
            identity.AccessTier,
            status: 200,
            Constants.DefaultAuthorizedMessage
        );
    }

    private bool TryGetFirstMatchingAccessControl(ServiceName serviceName,
                                                  ServiceUri serviceUri,
                                                  Identity identity,
                                                  out AccessControl accessControl)
    {
        var controls = GetAccessControls(serviceName);
        if (controls.Length == 0)
        {
            accessControl = null;
            return false;
        }
        if (string.IsNullOrWhiteSpace(serviceUri?.Value)
                                && _servicesWithoutUri.TryAdd(serviceName.Value, true))
        {
            logger.LogWarning("The reverse proxy isn't sending {header} for {serviceName}, so only rules for the path / can " +
                              "be applied. See examples/nginx/sso_common.conf", Constants.SsoOrigionalUriHeader, serviceName);
        }
        var path = new PathMatcher(serviceUri?.Value);
        var matching = controls
            .Where(control => control != null && path.Matches(control.Path))
            .FirstOrDefault(control =>
            {
                // A tier that is missing or makes no sense blocks, as nobody would write a rule for it to do nothing
                var block = control.MinimumAccessTier is null or AccessTier.Failure
                            || (control.ControlType == ControlType.Allow
                                ? identity.AccessTier.HasMoreAccessThan(control.MinimumAccessTier)
                                : identity.AccessTier.HasLessAccessThan(control.MinimumAccessTier));
                return control.Exempt.Covers(identity) ? !block : block;
            });
        accessControl = matching;
        return matching != null;
    }

    private AccessControl[] GetAccessControls(ServiceName serviceName)
    {
        var allAccessControls = configurationService.Config.AccessControls;
        if (serviceName == null || allAccessControls == null)
        {
            return [];
        }

        if (allAccessControls is Dictionary<string, AccessControl[]> dict
            && Equals(dict.Comparer, StringComparer.OrdinalIgnoreCase))
        {
            return dict.TryGetValue(serviceName.Value, out var accessControls)
                ? accessControls ?? []
                : [];
        }

        return allAccessControls
            .Where(pair => string.Equals(pair.Key, serviceName.Value, StringComparison.OrdinalIgnoreCase))
            .SelectMany(pair => pair.Value ?? [])
            .ToArray();
    }

    private string GetAccessBlockedMessage(AccessControl accessControl = null)
    {
        if (!string.IsNullOrWhiteSpace(accessControl?.BlockMessage))
        {
            return accessControl.BlockMessage;
        }

        if (!string.IsNullOrWhiteSpace(configurationService.Config.DefaultAccessDeniedMessage))
        {
            return configurationService.Config.DefaultAccessDeniedMessage;
        }

        return Constants.DefaultAccessDeniedMessage;
    }
}