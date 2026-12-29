namespace PlexSSO.Oidc.Plugin.Service;

public interface IOidcSessionMonitor
{
    /// <summary>
    /// Ends this one client session. Not the user's others: ID tokens, which name the session, get into logs and are
    /// held by every client, so having one mustn't be enough to sign someone out everywhere.
    /// </summary>
    void EndSession(string sessionId);
}
