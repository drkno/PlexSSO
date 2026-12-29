# Jellyfin

Jellyfin can sign in with PlexSSO using the [SSO plugin](https://github.com/9p4/jellyfin-plugin-sso) and PlexSSO's
[OIDC plugin](oidc-plugin.md). The plugin can use the user's Plex access to decide who gets in and who is an administrator:

| Access to your Plex server | `roles` PlexSSO sends | In Jellyfin, with the settings below |
|---|---|---|
| Owner | `Owner`, `HomeUser`, `NormalUser` | Administrator |
| Plex Home member | `HomeUser`, `NormalUser` | Normal user |
| Shared with | `NormalUser` | Normal user |
| None | (sign-in is refused) | Can't sign in |

## Setting it up

1. Add a client to `oidc.config.json`, or under OIDC clients in the admin panel:

   ```js
   {
     "issuer": "https://login.example.com",
     "clients": [
       {
         "clientId": "jellyfin",
         "clientSecret": "a-long-random-secret",
         "redirectUris": ["https://jellyfin.example.com/sso/OID/redirect/plexsso"]
       }
     ]
   }
   ```

   `plexsso` is the provider name you choose in Jellyfin. Don't set `sharedSubject`: it hides the roles.

2. In `config.json`, set [`ownerIdentifier`](../Readme.md#configuration-file), so that only your account can ever be the
   owner, and so a Jellyfin administrator.

3. In Jellyfin, add a provider called `plexsso` to the SSO plugin, with these settings:

   | Setting | Value |
   |---|---|
   | `oidEndpoint` | `https://login.example.com` |
   | `oidClientId` / `oidSecret` | As above |
   | `enabled` | `true` |
   | `enableAuthorization` | `true`. Without it, Jellyfin ignores `adminRoles` |
   | `enableAllFolders` | `true`, or choose folders with `enabledFolders` or `folderRoleMapping` |
   | `roleClaim` | `roles` |
   | `roles` | `NormalUser` (everyone with access), or `HomeUser` for only you and your Plex Home |
   | `adminRoles` | `Owner` |
   | `oidScopes` | Empty (`[]`). The plugin always asks for `profile`, which includes the roles |
   | `schemeOverride` | `https`, if Jellyfin sends `redirect_uri=http://` |

4. Sign in at `https://jellyfin.example.com/sso/OID/start/plexsso`.

To let in fewer people, you can also use [`accessControls`](../Readme.md#access-control-service-rules) for `jellyfin`.

## Things to know

- **Matching names share an account.** The first time someone signs in, the plugin gives them the existing Jellyfin account
  with the same name as their Plex username, if there is one. Before you start, make sure no Jellyfin account, especially an
  administrator, has a name that someone else could have on Plex. Setting `defaultUsernameClaim` to `sub` avoids this, but new
  accounts are then named after a long ID.
- **Access is only checked at sign-in.** The plugin doesn't support being told when someone signs out or loses access, so
  their Jellyfin session, and its permissions, last until it ends. To remove someone straight away, disable their Jellyfin
  user or sign out their devices there.
- **Permissions are replaced at every sign-in**, so an administrator you appoint in Jellyfin stops being one the next time
  they sign in through PlexSSO.
