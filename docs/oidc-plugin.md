# OIDC Plugin

`PlexSSO.Oidc.Plugin` turns PlexSSO into an OpenID Connect (OIDC) identity provider, exposing
`/.well-known/openid-configuration`, `/oidc/authorize`, `/oidc/token`, `/oidc/userinfo`, `/oidc/logout` and
`/oidc/jwks`. It is enabled by default and loaded automatically alongside PlexSSO's other plugins.

Its configuration lives in `oidc.config.json` inside your PlexSSO config directory (created
automatically on first run, alongside the main `config.json`).

There are setup guides for [Jellyfin](jellyfin.md), and for [Radarr and Sonarr](radarr-sonarr.md).

## Client registry (`clients`)

**Every relying party (client) that is allowed to use this OIDC provider must be listed
explicitly.** By default `clients` is empty, which means every `/oidc/authorize` request is
rejected until you add at least one entry.

```js
{
  "enabled": true,
  "clients": [
    {
      "clientId": "jellyfin",
      "clientSecret": "a-long-random-secret",
      "serviceName": "jellyfin",
      "redirectUris": [
        "https://jellyfin.example.com/sso/OID/redirect/jellyfin"
      ]
    }
  ],
  "issuer": "https://login.example.com",
  "requirePkce": false,
  "trustCookieDomainClients": false
}
```

| Property | Description |
|----------|-------------|
| `clientId` | The exact `client_id` value the relying party will send. List each only once. |
| `clientSecret` | Optional, but strongly recommended. When set, `/oidc/token` only redeems codes for this client if it authenticates with this secret (`client_secret_basic` or `client_secret_post`). Without a secret (or PKCE), anyone who intercepts an authorization code can redeem it. PlexSSO logs a warning on startup for clients with neither. |
| `serviceName` | Optional. The `accessControls` service name (from `config.json`) this client's logins are checked against. Defaults to `clientId`. |
| `redirectUris` | The complete, exact `redirect_uri` value(s) this client may use. Matching is byte-for-byte - no prefixes, wildcards, or partial-path matches. If your relying party can redirect to more than one callback URL, list every one explicitly. |
| `sharedSubject` | Optional. Signs everyone in to this client as one identity. See [Shared identity](#shared-identity-sharedsubject). |
| `backchannelLogoutUri` | Optional. Where PlexSSO sends logout tokens for this client. See [Signing out](#signing-out). |
| `postLogoutRedirectUris` | Optional. The exact address(es) this client may send users to after signing out. |

A request to `/oidc/authorize` is only honoured — i.e. an authorization code is minted and the
browser is redirected back to the caller — if its `client_id`/`redirect_uri` pair is an **exact**
match for an entry above. Any other request is rejected with
`400 {"error":"unauthorized_client"}` and the browser is **not** redirected anywhere, so a
malicious `redirect_uri` can never be used to exfiltrate a code for the logged-in user.

At `/oidc/token`, the `client_id`/`redirect_uri` must match what was submitted to
`/oidc/authorize`, the client must authenticate with its `clientSecret` (if it has one), and the
`code_verifier` must match the PKCE `code_challenge` (if one was sent).

## Access control

Before issuing a code, `/oidc/authorize` applies the same checks as the nginx `auth_request`
endpoint: users without access to your Plex server, and users blocked by an `accessControls` rule
for the client's `serviceName` (evaluated against path `/`), are sent back to the client with
`error=access_denied`.

## Issued tokens

ID/access tokens contain the standard OIDC claims (`sub`, `preferred_username`, `name`, `email`,
`email_verified`, `picture`, `sid`, `nonce`) plus PlexSSO's `AccessTier`. `email_verified` is only
`true` if Plex reports the address as confirmed. The user's Plex access token is **never** included.
Only what the client asks for is included: `email` and `email_verified` need the `email` scope, and `preferred_username`,
`name`, `picture`, `roles` and `AccessTier` need `profile` (`roles` can also be requested by itself). Clients that send no `scope` at all get everything.
Only the access token is accepted at `/oidc/userinfo`, not the ID token.

`roles` is for clients that decide permissions from a list. It has the user's access to your Plex server and every lower level:
`["Owner", "HomeUser", "NormalUser"]` for the owner, `["HomeUser", "NormalUser"]` for your Plex Home, and `["NormalUser"]` for
people you share with. So a client can give administrators `Owner`, and let in everyone with `NormalUser`.

Earlier versions also included `Username`, `DisplayName`, `Email`, `Thumbnail` and `nameid`. If a client
is set up to read one of those, change it to `preferred_username`, `name`, `email`, `picture` or `sub`.

Bearer tokens presented to
`/oidc/userinfo` must have been issued to a known client (`aud`), and to the configured `issuer`
when one is set.

## Shared identity (`sharedSubject`)

Some services accept only one OIDC user. Set `sharedSubject` on a client to sign everyone in to it as that user: tokens
carry the value as `sub`, `preferred_username` and `name`, and contain nothing about the real user. Each client has its
own setting, so services can use different identities, or none.

> **⚠️ Warning.** Everyone the client's access rules allow gets that user's full access to the service. If there is no
> `accessControls` rule for path `/` of its `serviceName`, that is everyone with access to your Plex server, and PlexSSO logs a warning
> on startup.

`trustCookieDomainClients` never applies to a client listed in `clients`, including those with a `sharedSubject`: its
`redirectUris` must be listed.

## Signing out

Clients can send users to `/oidc/logout` to sign out of PlexSSO. If the client includes the user's own ID token, they are
signed out straight away; otherwise they are asked first. They are only sent back to an address listed in the client's
`postLogoutRedirectUris`.

Most clients put the ID token in the address of `/oidc/logout`, so your reverse proxy shouldn't log requests to it: see
[sso_site.conf](../examples/nginx/sso_site.conf).

Clients keep their own sessions, so on its own PlexSSO can't end those. For clients that support OIDC back-channel
logout, set `backchannelLogoutUri` and PlexSSO ends a user's sessions there when:

- they sign out while signed in to PlexSSO. This covers their sessions on every device, but another device still signed in
  to PlexSSO can sign straight back in
- they lose access to your Plex server, or stop meeting the two-factor requirement (checked hourly)
- an `accessControls` rule for the client now blocks them (checked every five minutes)
- the session reaches `clientSessionLifetimeDays`
- the client is removed, or its `backchannelLogoutUri` cleared

If the client can't be reached, PlexSSO keeps trying for a week.

A PlexSSO sign-in lasts a day without use (30 with "remember me"), which can be shorter than a client's own. If someone signs out of a client
after it has expired, only that client's session ends. To end the rest, sign in to PlexSSO and sign out there.

To check on users who don't come back, PlexSSO stores their Plex token with the session, in `oidc.sessions` in the config
directory. The file is encrypted, but the keys (`key-*.xml`) are in the same directory, so protect the directory as a whole.
Nothing is stored for clients without a `backchannelLogoutUri`. If you disable the plugin, delete the file: nothing
checks the sessions in it any more.

## Trusting your whole cookie domain instead (`trustCookieDomainClients`)

If you don't want to maintain an explicit client list — for example because every service you run
sits on subdomains of one domain you fully control — you can opt in to trusting that domain as a
whole:

```js
{
  "trustCookieDomainClients": true
}
```

When enabled, any `redirect_uri` whose host exactly matches, or is a subdomain of, PlexSSO's main
`cookieDomain` setting (see the root `config.json`, e.g. `.example.com`) is allowed, **even if it
is not listed in `clients`**, as long as it starts with `https://` and has no fragment (`#...`) or credentials (`user@`).

This only applies to a `client_id` that isn't in `clients`. Clients that are listed can only use their own `redirectUris`, so
list every address they need. PlexSSO logs a warning on startup for listed clients without any.

> **⚠️ Warning — read before enabling.**
> This trusts **every application and every subdomain reachable under `cookieDomain`** to receive
> PlexSSO-issued OIDC authorization codes for whichever user opens the link, and to have a token
> minted for **any `client_id` it asks for** (the `aud` claim is not restricted). Only enable this
> if:
> - You control every service hosted on that domain and its subdomains, **and**
> - None of them let an untrusted party host arbitrary content there (a wiki, URL shortener,
>   status page, object-storage bucket, PR-preview environment, etc. would all be enough to defeat
>   this).
>
> If you are not certain both of those hold, leave this disabled and register clients explicitly
> in `clients` instead. PlexSSO logs a warning on startup whenever this setting is enabled.

## Other settings

| Property | Description |
|----------|-------------|
| `enabled` | Master on/off switch for the plugin's endpoints. Defaults to `true`. See also [Disabling plugins](../Readme.md#disabling-plugins) to prevent the plugin's routes from being registered at all. |
| `accessTokenLifetimeSeconds` | Lifetime of issued access/ID tokens, in seconds. Default `3600`. |
| `authorizationCodeLifetimeSeconds` | Lifetime of an authorization code before it expires (and before it is evicted from memory). Default `60`. Earlier versions saved `600` in `oidc.config.json`: change it there. |
| `clientSessionLifetimeDays` | How long a session can last at a client with a `backchannelLogoutUri` before the user must sign in again. Default `30`. |
| `issuer` | Optional. The public URL of PlexSSO (e.g. `https://login.example.com`). When set it is used for the `iss` claim and discovery document instead of the request's `Host` header, and is enforced on bearer tokens. Recommended. |
| `requirePkce` | When `true`, every `/oidc/authorize` request must include an S256 `code_challenge`. Default `false`; a `code_challenge` that is sent is always enforced. |
| `signingKeySizeBits` | RSA key size used to sign tokens, from `2048` to `8192`. Default `4096`. If you increase it, the key is replaced on the next start, and tokens signed with the old one stop working. |
| `signingKey` | Auto-generated and persisted on first run - do not set manually. To replace it, remove it and restart. |
| `signingKeyGeneration` | Managed by PlexSSO, and ignored in admin panel updates - do not change. Keys from before the [fix below](#replaced-signing-keys) are replaced when this is missing or `0`. |
| `sessionIdKey` | Auto-generated and persisted on first run - do not set manually. Used to recognise whose session an ID token belongs to when signing out. |

## Replaced signing keys

Earlier versions published the whole signing key at `/oidc/jwks`, including the private part. Anyone who could reach that
address could have copied it and forged sign-ins to your OIDC clients. PlexSSO therefore replaces the key the first time a
fixed version starts, and logs a warning. Afterwards:

- Restart any client that rejects sign-ins: it may have remembered the old key.
- Tokens signed with the old key stop working, so people who were already signed in to a client may be asked to confirm when
  they sign out.
- Clients keep their own sessions, so replacing the key doesn't end any that were forged. If `/oidc/jwks` was reachable by
  people you don't trust, check your clients for unknown sessions and accounts, and sign everyone out of them.
- Delete or protect old backups of `oidc.config.json`, and don't restore the old key from them.
