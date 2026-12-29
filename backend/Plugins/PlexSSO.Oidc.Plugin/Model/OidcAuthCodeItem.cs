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
    /// <summary>Which codes were issued before and after the user signed out, more precisely than the time can tell.</summary>
    public long IssueNumber { get; set; }
    public DateTime ExpiresAt { get; set; }
    public Identity Identity { get; set; }
}