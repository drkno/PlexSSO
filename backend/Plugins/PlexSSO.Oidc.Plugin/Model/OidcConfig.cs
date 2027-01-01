using System;
using System.Collections.Generic;
using PlexSSO.Plugin;

namespace PlexSSO.Oidc.Plugin.Model;

/// <summary>
/// A relying party ("client") that is permitted to use this OIDC provider.
///
/// Both <see cref="ClientId"/> and every entry in <see cref="RedirectUris"/> are matched using an
/// exact, case-sensitive string comparison - never as a prefix or substring - to prevent bypasses
/// such as "https://trusted.example.com.attacker.com".
/// </summary>
public class OidcClient
{
    /// <summary>The client_id this relying party will send to /oidc/authorize and /oidc/token.</summary>
    public string ClientId { get; set; }

    /// <summary>
    /// The exact, complete redirect_uri value(s) this client is allowed to receive an authorization
    /// code at. A request is only honoured if its redirect_uri is byte-for-byte identical to one of
    /// these entries.
    /// </summary>
    public string[] RedirectUris { get; set; } = [];

    /// <summary>
    /// Optional. When set, /oidc/token requires the client to authenticate with this secret, sent either as
    /// the client_secret form field or via HTTP Basic authentication. Strongly recommended for any
    /// server-side relying party.
    /// </summary>
    [Secret]
    public string ClientSecret { get; set; }

    /// <summary>
    /// Optional. The service name (as used for the accessControls section of config.json) that this
    /// client's logins are checked against. Defaults to <see cref="ClientId"/>.
    /// </summary>
    public string ServiceName { get; set; }

    /// <summary>
    /// Optional, OPT-IN. Signs every permitted user in to this client as one identity: tokens carry this value as the
    /// subject and name, and nothing about the real user. For services that accept a single OIDC user, such as Radarr
    /// and Sonarr. Each client has its own value, so services can share different identities or none.
    ///
    /// WARNING: everyone allowed by this client's access rules gets whatever that identity can do in the service.
    /// </summary>
    public string SharedSubject { get; set; }

    /// <summary>
    /// Optional. Where to POST an OIDC back-channel logout token when a user signs out or loses access. While set,
    /// PlexSSO remembers this client's sessions (encrypted, including the Plex token needed to re-check access).
    /// </summary>
    public string BackchannelLogoutUri { get; set; }

    /// <summary>
    /// The exact, complete post_logout_redirect_uri value(s) a user may be sent to after signing out via this client.
    /// Matched like <see cref="RedirectUris"/>.
    /// </summary>
    public string[] PostLogoutRedirectUris { get; set; } = [];
}

public class OidcConfig
{
    public bool Enabled { get; set; } = true;
    public int AccessTokenLifetimeSeconds { get; set; } = 3600;
    public int AuthorizationCodeLifetimeSeconds { get; set; } = 60;
    [Secret]
    public string SigningKey { get; set; }
    [Secret]
    public string SessionIdKey { get; set; }
    public int SigningKeySizeBits { get; set; } = 4096;

    /// <summary>
    /// Which generation of PlexSSO created <see cref="SigningKey"/>. Keys older than
    /// <see cref="CurrentSigningKeyGeneration"/> are replaced on startup.
    /// </summary>
    [Managed]
    public int SigningKeyGeneration { get; set; }

    /// <summary>Generation 0 keys can't be trusted: /oidc/jwks used to publish them in full, private part included.</summary>
    public const int CurrentSigningKeyGeneration = 1;

    /// <summary>
    /// The registry of relying parties permitted to use this OIDC provider. A request to
    /// /oidc/authorize is only honoured if its client_id/redirect_uri pair matches an entry here
    /// exactly (see <see cref="OidcClient"/>) - or, when <see cref="TrustCookieDomainClients"/> is
    /// enabled, if the redirect_uri's host falls under the server's cookie domain. There is no
    /// default entry: an empty registry (the default) rejects every /oidc/authorize request.
    /// </summary>
    public List<OidcClient> Clients { get; set; } = [];

    /// <summary>
    /// OPT-IN. When true, any redirect_uri whose host exactly matches - or is a subdomain of, if
    /// the server's cookieDomain starts with "." - the server's configured cookieDomain is allowed,
    /// even if it is not listed in <see cref="Clients"/>.
    ///
    /// WARNING: enabling this trusts every application/subdomain reachable under cookieDomain to
    /// receive PlexSSO-issued OIDC authorization codes and to be minted a token for any client_id it
    /// asks for. Only enable this if you fully control cookieDomain and every service hosted on it -
    /// e.g. there is no way for an untrusted user to run a page (a wiki, a URL shortener, a status
    /// page, an S3/object-storage bucket, etc.) anywhere under that domain. If in doubt, leave this
    /// disabled and register clients explicitly in <see cref="Clients"/> instead. See
    /// docs/oidc-plugin.md for a full explanation.
    /// </summary>
    public bool TrustCookieDomainClients { get; set; } = false;

    /// <summary>
    /// Optional. The public issuer URL of this provider (e.g. "https://login.example.com"). When set, it is used
    /// for the "iss" claim and discovery document instead of the request's Host header, and bearer tokens
    /// presented to /oidc/userinfo must carry this issuer.
    /// </summary>
    public string Issuer { get; set; }

    /// <summary>
    /// When true, every /oidc/authorize request must include an S256 PKCE code_challenge. Clients that send a
    /// code_challenge always have it enforced at /oidc/token, regardless of this setting.
    /// </summary>
    public bool RequirePkce { get; set; } = false;

    /// <summary>
    /// How long a session at a client with a <see cref="OidcClient.BackchannelLogoutUri"/> may last before PlexSSO ends
    /// it and the user has to sign in again. Also bounds how long their Plex token is kept.
    /// </summary>
    public int ClientSessionLifetimeDays { get; set; } = 30;
}