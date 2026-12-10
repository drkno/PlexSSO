# OIDC Plugin

`PlexSSO.Oidc.Plugin` turns PlexSSO into an OpenID Connect (OIDC) identity provider, exposing
`/.well-known/openid-configuration`, `/oidc/authorize`, `/oidc/token`, `/oidc/userinfo` and
`/oidc/jwks`. It is enabled by default and loaded automatically alongside PlexSSO's other plugins.

Its configuration lives in `oidc.config.json` inside your PlexSSO config directory (created
automatically on first run, alongside the main `config.json`).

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
| `clientId` | The exact `client_id` value the relying party will send. |
| `clientSecret` | Optional, but strongly recommended. When set, `/oidc/token` only redeems codes for this client if it authenticates with this secret (`client_secret_basic` or `client_secret_post`). Without a secret (or PKCE), anyone who intercepts an authorization code can redeem it. PlexSSO logs a warning on startup for clients with neither. |
| `serviceName` | Optional. The `accessControls` service name (from `config.json`) this client's logins are checked against. Defaults to `clientId`. |
| `redirectUris` | The complete, exact `redirect_uri` value(s) this client may use. Matching is byte-for-byte - no prefixes, wildcards, or partial-path matches. If your relying party can redirect to more than one callback URL, list every one explicitly. |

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
`picture`, `nonce`) plus PlexSSO's `AccessTier`, `Username`, `DisplayName`, `Email` and
`Thumbnail` claims. The user's Plex access token is **never** included. Bearer tokens presented to
`/oidc/userinfo` must have been issued to a known client (`aud`), and to the configured `issuer`
when one is set.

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
is not listed in `clients`**. `clients` entries are still honoured and are still checked first.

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
| `authorizationCodeLifetimeSeconds` | Lifetime of an authorization code before it expires (and before it is evicted from memory). Default `600`. |
| `issuer` | Optional. The public URL of PlexSSO (e.g. `https://login.example.com`). When set it is used for the `iss` claim and discovery document instead of the request's `Host` header, and is enforced on bearer tokens. Recommended. |
| `requirePkce` | When `true`, every `/oidc/authorize` request must include an S256 `code_challenge`. Default `false`; a `code_challenge` that is sent is always enforced. |
| `signingKeySizeBits` | RSA key size used to sign tokens. Default `2048`. |
| `signingKey` | Auto-generated and persisted on first run - do not set manually. |
