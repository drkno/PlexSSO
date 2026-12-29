using System.Threading.Tasks;
using PlexSSO.Model.Internal;
using PlexSSO.Service.PlexClient;

namespace PlexSSO.Service.Auth;

/// <summary>
/// Applies the opt-in RequireTwoFactorAuthentication setting.
/// </summary>
public class TwoFactorPolicy(Config.IConfigurationService configurationService, IPlexClient plexClient)
{
    public string RequiredMessage => configurationService.Config.TwoFactorRequiredMessage;

    public bool AppliesTo(Identity identity)
    {
        var config = configurationService.Config;
        return config.RequireTwoFactorAuthentication
               && !config.TwoFactorExempt.Covers(identity);
    }

    /// <returns>
    /// True if the user may proceed, false if 2FA is required but disabled on their account,
    /// or null if it is required and plex.tv could not tell us.
    /// </returns>
    public async Task<bool?> IsSatisfied(Identity identity)
    {
        if (!AppliesTo(identity))
        {
            return true;
        }
        return await plexClient.IsTwoFactorEnabled(identity.AccessToken);
    }
}
