# Radarr and Sonarr

Radarr (7.0.3 and later) and Sonarr (v5) can sign in with OpenID Connect (OIDC). You can use that with
PlexSSO's [OIDC plugin](oidc-plugin.md), or keep putting them behind nginx's `auth_request`. The examples
use Radarr; Sonarr's settings are the same.

## Which to use

| | `auth_request` | OIDC |
|---|---|---|
| Users | Anyone your access rules allow | One OIDC user, or several sharing it (see below) |
| Access rules | Checked on every request, by path | Checked at sign-in and every few minutes, against `/` only |
| Losing Plex access | Blocked within about an hour | Signed out within about an hour, with back-channel logout |
| Radarr's own port | **Unprotected**: don't expose it | Protected by Radarr |

- **Several people use Radarr:** `auth_request` is the simplest, with Radarr's Authentication set to `External`.
- **Only you use Radarr:** OIDC works well. You can keep `auth_request` in front of it as well, for per-request checks.

## Setting up OIDC

1. Add a client to `oidc.config.json`, or under OIDC clients in the admin panel:

   ```js
   {
     "issuer": "https://login.example.com",
     "clients": [
       {
         "clientId": "radarr",
         "clientSecret": "a-long-random-secret",
         "redirectUris": ["https://radarr.example.com/signin-oidc"],
         "postLogoutRedirectUris": ["https://radarr.example.com/signout-callback-oidc"],
         "backchannelLogoutUri": "https://radarr.example.com/logout/backchannel"
       }
     ]
   }
   ```

   If Radarr has a URL Base, include it: `https://example.com/radarr/signin-oidc`, and so on.

2. Find your OIDC user. Sign in to PlexSSO, then open `https://login.example.com/oidc/userinfo` and copy `sub`.

3. In Radarr, under Settings → General → Security:

   | Setting | Value |
   |---|---|
   | Authentication | `OIDC` |
   | OIDC Authority | `https://login.example.com` (must be HTTPS and reachable from Radarr) |
   | OIDC Client ID / Client Secret | As above |
   | OIDC User | The `sub` from step 2 |
   | OIDC Scopes | `openid profile email` |

   Your Plex email address also works as the OIDC User, if Plex has it confirmed. The `sub` is safer, because it never
   changes.

4. If your reverse proxy isn't on the same host as Radarr (as is usual with Docker), add its address or network to
   Radarr's Trusted Networks. Trust only the proxy's network.

### Back-channel logout

`backchannelLogoutUri` is how PlexSSO ends someone's Radarr session when they sign out or lose access. Without it,
Radarr keeps them signed in for as long as they keep visiting. It needs Radarr 7.2 or Sonarr 5.0.0.3041, or later.

PlexSSO must be able to reach the address without signing in. An internal address such as
`http://radarr:7878/logout/backchannel` works too. If you use the public address and keep `auth_request`, exempt it:

```nginx
location = /logout/backchannel {
        proxy_pass http://127.0.0.1:7878;
        proxy_set_header Host $host;
}
```

## Letting several people in

Radarr accepts exactly one OIDC user. If you want several Plex users to sign in with OIDC, set `sharedSubject` on the
client, and use the same value as Radarr's OIDC User. Everyone your access rules allow is then signed in as that user.

It is set for each client separately, so each service can have its own:

```js
"clients": [
  { "clientId": "radarr", "sharedSubject": "movie-admins", /* ... */ },
  { "clientId": "sonarr", "sharedSubject": "tv-admins", /* ... */ },
  { "clientId": "jellyfin", /* no sharedSubject: people sign in as themselves */ }
]
```

> **⚠️ Add access rules first.** Everyone who signs in gets full control of Radarr. Without a rule for the service, that
> is **everyone you share your Plex server with**. For example, in `config.json`, to allow only you and `alice`:
>
> ```js
> "accessControls": {
>   "radarr": [{ "path": "/", "minimumAccessTier": "Owner", "exempt": ["alice"] }]
> }
> ```

Radarr can't tell these users apart, but PlexSSO logs who signed in, and when. The Radarr and Sonarr teams chose to support a
single user because [some private trackers object to shared accounts](https://github.com/Sonarr/Sonarr/issues/1682#issuecomment-2341796770),
so check your trackers' rules.

## Troubleshooting

| Problem | Likely cause |
|---|---|
| `unauthorized_client` from PlexSSO | The redirect URI doesn't match exactly. If the address bar shows `redirect_uri=http://`, set Trusted Networks in Radarr. |
| "Unable to sign in with your identity provider" | Radarr's log has the reason. `not authorized` means OIDC User doesn't match; `access_denied` means a PlexSSO access rule blocked it. |
| `502` after signing in | The response headers are too big for nginx. Add `proxy_buffer_size 16k; proxy_buffers 4 16k;` to Radarr's `location`. |
| Still signed in to Radarr after losing access | Look for `Could not end the session` in PlexSSO's log, and check it can reach `backchannelLogoutUri`. |
