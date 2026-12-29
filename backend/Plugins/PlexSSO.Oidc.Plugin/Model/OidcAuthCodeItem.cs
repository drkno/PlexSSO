using System;
using PlexSSO.Model.Internal;

namespace PlexSSO.Oidc.Plugin.Model;

public class OidcAuthCodeItem
{
    public string ClientId { get; set; }
    public string RedirectUri { get; set; }
    public string Nonce { get; set; }
    public string CodeChallenge { get; set; }
    /// <summary>The scopes the client asked for, separated by spaces.</summary>
    public string Scope { get; set; }
    public DateTime IssuedAt { get; set; }
    public DateTime ExpiresAt { get; set; }
    public Identity Identity { get; set; }
}