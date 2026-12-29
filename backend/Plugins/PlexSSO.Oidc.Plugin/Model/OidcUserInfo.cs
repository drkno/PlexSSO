using System.Text.Json.Serialization;
using PlexSSO.Model.Types;

namespace PlexSSO.Oidc.Plugin.Model;

public class OidcUserInfo
{
    [JsonPropertyName("sub")]
    public UserIdentifier Subject { get; set; }
    [JsonPropertyName("name")]
    public string Name { get; set; }
    [JsonPropertyName("preferred_username")]
    public Username PreferredUsername { get; set; }
    [JsonPropertyName("email")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Email Email { get; set; }
    [JsonPropertyName("email_verified")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? EmailVerified { get; set; }
    [JsonPropertyName("picture")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Thumbnail Picture { get; set; }
    [JsonPropertyName("roles")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string[] Roles { get; set; }
}