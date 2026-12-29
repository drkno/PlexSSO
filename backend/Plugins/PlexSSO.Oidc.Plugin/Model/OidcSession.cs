using System;

namespace PlexSSO.Oidc.Plugin.Model;

/// <summary>A sign-in at a client that can be ended with a back-channel logout.</summary>
public record OidcSession
{
    public string SessionId { get; init; }
    public string ClientId { get; init; }
    public string Issuer { get; init; }

    /// <summary>The subject to name in the logout token, or null when it is shared with other users.</summary>
    public string Subject { get; init; }

    // Who actually signed in, to re-check their access
    public string UserIdentifier { get; init; }
    public string Username { get; init; }
    public string AccessTier { get; init; }

    /// <summary>Only while the session is active: it isn't needed to end it.</summary>
    public string AccessToken { get; init; }
    public string ServerIdentifier { get; init; }

    /// <summary>The client's logout address at sign-in, in case the client is removed or its address broken later.</summary>
    public string BackchannelLogoutUri { get; init; }

    public DateTime CreatedAt { get; init; }

    /// <summary>When the session was ended here. It is kept until the client has been told.</summary>
    public DateTime? EndedAt { get; init; }
}
