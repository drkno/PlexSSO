namespace PlexSSO.Tautulli.Plugin.Model;

public class TautulliConfig
{
    public string PublicHostname { get; set; }
    [PlexSSO.Plugin.Secret]
    public string ApiKey { get; set; }
}