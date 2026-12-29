using PlexSSO.Model.Internal;

namespace PlexSSO.Service.Auth;

/// <summary>Implemented by plugins that need to know when a user signs out of PlexSSO.</summary>
public interface ISignOutHandler
{
    /// <summary>Called while the sign-out request is in progress, so slow work must be queued rather than awaited.</summary>
    void OnSignedOut(Identity identity);
}
