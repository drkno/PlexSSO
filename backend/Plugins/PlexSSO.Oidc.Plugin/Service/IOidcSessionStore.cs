using System;
using System.Collections.Generic;
using PlexSSO.Oidc.Plugin.Model;

namespace PlexSSO.Oidc.Plugin.Service;

public interface IOidcSessionStore
{
    IReadOnlyList<OidcSession> GetAll();
    void Add(OidcSession session);
    /// <summary>Marks matching active sessions as ended. Returns false if there were none.</summary>
    bool End(Func<OidcSession, bool> predicate);
    void SetAccessTier(string sessionId, string accessTier);
    void Remove(string sessionId);
}
