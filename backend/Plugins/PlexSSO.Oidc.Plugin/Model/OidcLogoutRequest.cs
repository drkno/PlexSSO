using System.Text.Json.Serialization;

namespace PlexSSO.Oidc.Plugin.Model;

/// <summary>What the sign-out page should do with a client's logout request.</summary>
public class OidcLogoutRequest
{
    /// <summary>True if the client proved it is acting for the user signed in here, so there's no need to ask them.</summary>
    [JsonPropertyName("confirmed")]
    public bool Confirmed { get; set; }

    /// <summary>
    /// True if the ID token is genuine but nobody is signed in here, so whose browser this is can't be checked. The page
    /// should still ask if the browser remembers a Plex sign-in, as signing out would forget it.
    /// </summary>
    [JsonPropertyName("nobodySignedIn")]
    public bool NobodySignedIn { get; set; }

    /// <summary>Where to send the user afterwards, or null if the client didn't ask or the address isn't registered.</summary>
    [JsonPropertyName("redirectUri")]
    public string RedirectUri { get; set; }
}
