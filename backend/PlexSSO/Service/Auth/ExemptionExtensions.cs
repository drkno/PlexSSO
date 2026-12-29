using System;
using System.Collections.Generic;
using System.Linq;
using PlexSSO.Model.Internal;
using PlexSSO.Model.Types;

namespace PlexSSO.Service.Auth;

public static class ExemptionExtensions
{
    /// <summary>Marks an exemption as an account's permanent ID. Plex usernames can change, and then be taken by others.</summary>
    public const string UserIdentifierPrefix = "uuid:";

    public static bool Covers(this IEnumerable<Username> exemptions, Identity identity)
    {
        return (exemptions ?? []).Any(exemption =>
            exemption?.Value.StartsWith(UserIdentifierPrefix, StringComparison.OrdinalIgnoreCase) == true
                ? string.Equals(exemption.Value[UserIdentifierPrefix.Length..].Trim(), identity.UserIdentifier?.Value,
                    StringComparison.OrdinalIgnoreCase)
                : exemption != null && exemption == identity.Username);
    }
}
