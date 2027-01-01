# PlexSSO

![Docker Publish Status](https://github.com/drkno/PlexSSOv2/workflows/Publish%20Docker%20image/badge.svg)

An nginx `auth_request` Single Sign On service, using [Plex](https://plex.tv) as the upstream authorisation provider. This also works with [ingress-nginx](https://github.com/kubernetes/ingress-nginx) on kubernetes.

This is designed to sit in front of various services and replace their authentication and authorization with a single unified login. It is compatible with services such as:

- Bazarr
- Deluge
- Jackett
- Jellyfin (via [jellyfin-plugin-sso](https://github.com/9p4/jellyfin-plugin-sso) and the built-in OIDC plugin: see the [setup guide](docs/jellyfin.md))
- Jellyseerr
- Lidarr
- NzbHydra (v1 and v2)
- NzbGet
- Ombi
- Prowlarr
- Radarr (also via [OIDC](docs/radarr-sonarr.md))
- Readarr / Bookshelf
- Sabnzbd
- Seerr
- Sonarr (also via [OIDC](docs/radarr-sonarr.md))
- Tautulli / PlexPy
- Threadfin
- Transcoderr
- Transmission

and more. Unlike other SSO providers such as [Organizr](https://github.com/causefx/Organizr) it is stand-alone so isn't tied to any usage pattern or front-end.

## Installation

1. Install `docker` and `nginx`. It is recommended that `nginx` is installed via a docker container.
2. Start this service in docker. This can be done with a command like `docker run -p 127.0.0.1:4200:4200/tcp -v ./config:/config --name plexsso -ti drkno/plexsso:latest -s 0123456789abcdef0123456789abcdef01234567`. PlexSSO itself only speaks plain HTTP, so don't expose the port beyond your reverse proxy: if that runs in another container, leave out `-p` and put both on the same Docker network. See below for possible arguments and how to find their values.
3. Configure nginx to serve both `PlexSSO` and the upstream service(s). Every upstream service should have `auth_request` specified in it's configuration pointing to port `4200` of the SSO container. See the `/examples/nginx` directory in this repository for examples.

This service can also be started via [`docker-compose`](./examples/docker-compose.yaml).

See the examples/kubernetes folder for details on setting this up under kubernetes.

The container runs PlexSSO as user and group `1654`, not as root. Set the `PUID` and `PGID` environment variables to change that. When it starts, it changes the owner of PlexSSO's own files in `/config` to that user. If you use `plexPreferencesFile`, the user must be able to read that file.

Mount the whole `/config` directory rather than single files in it: PlexSSO replaces its configuration files when it saves them, and can only overwrite a file that is mounted by itself, which could damage it if interrupted.

## Configuration File

By default PlexSSO is configurable using a configuration stored in the `config.json` file. If a config is not found, a default one will be generated on startup. The location of this file can be overridden (see CLI Arguments).

`config.json` will look something like the following:

```js
{
  "serverIdentifier": "0123456789abcdef0123456789abcdef01234567",
  "plexPreferencesFile": null,
  "cookieDomain": ".example.com",
  "defaultAccessDeniedMessage": "Access Denied",
  "accessControls": {
    "example-service": [
      {
        "path": "/",
        "blockMessage": "Access Denied.<br />Please use <a href='https://ombi.example.com'>Ombi</a> instead.",
        "minimumAccessTier": "NormalUser",
        "controlType": "Block",
        "exempt": [
          "some-exempt-user"
        ]
      }
    ]
  },
  "ombiPublicHostname": "https://ombi.example.com",
  "tautulliPublicHostname": "https://plexpy.example.com",
  "tautulliApiKey": "your-tautulli-api-key"
}
```

| Property              | Description |
|-----------------------|-------------|
| `serverIdentifier`    | Your plex server identifier. See the "Retrieving Plex Server Identifier" section below. |
| `plexPreferencesFile` | The path to your Plex `Preferences.xml` file, used to extract your Plex server identifier. This argument is relative to docker, so a volume must be configured in order to use this option. Additionally, it is mutually exclusive to `serverIdentifier` as it serves the same purpose. |
| `ownerIdentifier` | Recommended, especially with the admin panel. The ID of the server owner's Plex account: nobody else ever gets `Owner` access, whatever plex.tv reports. After that account next signs in, access also needs the server to have been shared by it, not by someone else using the same server identifier. Until then, `HomeUser`s are treated as `NormalUser`s. Without this setting, neither is checked. To find it, sign in to PlexSSO as the owner, then open `/api/v2/user` and copy `userIdentifier`. |
| `ownerAccountId` | Filled in when the `ownerIdentifier` account signs in, for the check above. Remove it if you change `ownerIdentifier`. |
| `plexClientIdentifier` | Generated on first run: how this installation identifies itself to plex.tv. Don't share one between installations. |
| `cookieDomain` | The domain to use for the authentication cookie. If all of your services are on subdomains `*.example.com` and your SSO is at `login.example.com` then this should be set to `.example.com`. See [MDN](https://developer.mozilla.org/en-US/docs/Web/HTTP/Cookies) for more information. |
| `disabledPlugins` | An array of plugin names (e.g. `["oidc"]`) that should not be loaded, even if their `*.Plugin.dll` is present in the plugin directory. See [Disabling Plugins](#disabling-plugins) below. |
| `accessControls` | **`X-PlexSSO-For` must be set by your reverse proxy, never taken from the client**, or clients can choose which rules apply to them. A section for defining rules about which users are allowed to access which services. The default rule is that all users with access to your Plex server have access to all services. This section takes the form of a map/dictionary, with the service names being the key (as passed from `nginx`/other reverse proxy via the `X-PlexSSO-For` header) to list/array of rules. Names are matched case-insensitively. For Ombi, Overseerr, Tautulli and Deluge, use either the service's subdomain or `ombi`, `overseerr`, `tautulli` or `deluge` as the name: PlexSSO only checks rules under those names before signing a user in to the service. |
| `requireTwoFactorAuthentication` | Optional, defaults to `false`. When `true`, users must have two-factor authentication enabled on their Plex account to log in. This is re-checked hourly along with the user's server access, so a user who later disables 2FA is signed out. If plex.tv cannot report a user's 2FA status, logins are refused but existing sessions are kept. |
| `twoFactorExempt` | Optional array of Plex users allowed to log in without two-factor authentication when `requireTwoFactorAuthentication` is enabled. Same format as [`exempt`](#access-control-service-rules). |
| `twoFactorRequiredMessage` | Optional message shown to users blocked because they do not have two-factor authentication enabled. |
| `defaultAccessDeniedMessage` | The default message to show when an request is blocked but not by a rule. |
| `adminPanelEnabled` | Optional, defaults to `false`. Enables the [admin panel](#admin-panel) for the Plex server owner. |
| `adminPanelRequireTwoFactor` | Optional, defaults to `true`. Requires the owner to have two-factor authentication on their Plex account to use the admin panel. |

### Access Control Service Rules

| Property              | Description |
|-----------------------|-------------|
| `path` | URL path within the affected service that this affects. Requires `X-PlexSSO-Original-URI` to be set by `nginx`/your reverse proxy on the `auth_request` sub-request (see `examples/nginx/sso_common.conf`); if your proxy does not set it, only rules for `/` work, and clients can supply their own value. Rules cover the path and everything below it. Services differ in how they read unusual paths (encoded characters, `..`, `;`, `\\`), so a rule applies if any likely reading of the path matches it. |
| `minimumAccessTier` | Access tier that is required at minimum for this rule. If `controlType` is `Block`, then users with access levels less than this will be blocked, and >= will be allowed. If `controlType` is `Allow` the reverse applies. Possible values are `Owner`, `HomeUser`, `NormalUser` and `NoAccess`. If this is `null`, the rule blocks everyone who isn't exempt. |
| `controlType` | `Allow` or `Block`, changes the behaviour of `minimumAccessTier`. |
| `exempt` | Users which should have the decision made by `minimumAccessTier` reversed: either a Plex username, or `uuid:` followed by the ID of their Plex account. Prefer IDs: usernames can be changed, after which someone else can take the old one. They can see their ID at `/api/v2/user` (`userIdentifier`) once signed in. |
| `blockMessage` | A custom message to deliver when access is denied due to this rule. Supports HTML. |
| `ombiPublicHostname` | The public facing hostname of Ombi (if present), must be reachable from PlexSSO. Will authenticate the user with Ombi using Ombi's native authentication allowing them to use their own account with the SSO. |
| `tautulliPublicHostname` | The public facing hostname of Tautulli/PlexPy (if present), must be reachable from PlexSSO. Will authenticate the user with Tautulli using Tautulli's native authentication allowing them to use their own account with the SSO. |
| `tautulliApiKey` | The API Key for Tautulli (if present). Required for Tautulli v2.17.1+ to bypass/validate CSRF token checks during login. Alternatively, configure `apiKey` inside `tautulli.config.json` plugin config file. |

### Service Addresses

Use the final address of Ombi, Overseerr, Tautulli and Deluge, including `https://` if that is what they use. PlexSSO doesn't follow redirects when it signs users in to them, as that could send their Plex token somewhere else, so an `http://` address that redirects to `https://` doesn't work.

## Admin Panel

The admin panel is **off by default**. To use it, set `"adminPanelEnabled": true` in `config.json` and restart. It lets whoever holds the server owner's Plex account change PlexSSO's configuration, so only turn it on if that account is well protected.

When enabled, the server owner can change most of `config.json` and the plugin config files at runtime from `/sso/admin`: messages, access rules, two-factor settings, the Plex server identifier, integrations (Ombi, Overseerr, Tautulli, Deluge), OIDC clients and which plugins load. Only users whose Plex access tier is `Owner` can open it or use its API (`/api/v2/admin/...`), and by default they must also have two-factor authentication enabled on their Plex account (set `"adminPanelRequireTwoFactor": false` to allow it without). Set [`ownerIdentifier`](#configuration-file) as well, so access doesn't depend only on what plex.tv reports. The panel only works in the browser you signed in with, on the address you signed in at. None of these three settings, nor `plexPreferencesFile` (a path on the host), can be changed from the panel.

Changes apply immediately, except the cookie domain and enabling or disabling plugins, which take effect after a restart. Changing the Plex server identifier signs out everyone whose session was for the previous server. Settings passed on the command line are shown read-only, since they override the file on every start. Changing Tautulli's address means entering its API key again, or clearing it. Secrets (API keys, OIDC client secrets and the signing key) are never sent to the browser.

Block messages may contain basic HTML (bold, italics, lists, `http`/`https`/`mailto` links). Anything else, including scripts, styles and images, is removed before it is shown.

## Sessions and Cookies

A sign-in lasts a day without use and at most 7 days, or 30 and 90 days with "remember me". Signing out ends it straight away, including for any copies of the cookie. What is sent where:

- **The sign-in cookie** goes to everything under `cookieDomain`, which is how nginx's `auth_request` works. Stop it at nginx, so services don't get it: [`sso_http.conf`](examples/nginx/sso_http.conf) and the other examples show how. The admin panel needs a second cookie that only PlexSSO's own address gets.
- **Cookies for Ombi, Overseerr, Tautulli and Deluge**, which PlexSSO sets when it signs people in to them, also go to everything under `cookieDomain`: a browser doesn't let one address set a cookie for just another one. Ombi's and Deluge's can be read by scripts too, because their web pages need that. Only host services you trust under `cookieDomain`.

Cookies are only sent over HTTPS if your reverse proxy tells PlexSSO that it uses HTTPS, with `X-Forwarded-Proto` or `X-Upstream-Protocol`.

Sign-in attempts are limited per visitor, using the last address in `X-Forwarded-For`. That header is only used if your reverse proxy connects to PlexSSO from a private address: otherwise all visitors share the proxy's limit. Without the header there is no limit.

## Retrieving Plex Server Identifier

There are multiple ways to retrieve your plex media server identifier.

1. Plex configuration file. See [Where is the Plex Media Server data directory located?](https://support.plex.tv/articles/202915258-where-is-the-plex-media-server-data-directory-located/) to locate the directory holding Preferences.xml on your system. Preferences.xml should be in the root of that directory. You want to use the **ProcessedMachineIdentifier** attribute value in Preferences.xml. "MachineIdentifier" will not work.

2. Tautulli. If you have Tautulli installed, you can retrieve the serverIdentifier value on the settings page. In Tautilli, go to Settings -> Plex Media Server and look at the **Plex Server Identifier**.

## CLI Arguments

_All CLI arguments have corresponding entries in the configuration file._

| Argument             | Description |
|----------------------|-------------|
| `--config`           | The directory to load the configuration from. Defaults to the current working directory or `/config/` if in Docker. |
| `-s`/`--server`      | See `serverIdentifier` in Configuration File section. |
| `-p`/`--preferences` | See `plexPreferencesFile` in Configuration File section. |
| `-c`/`--cookie-domain` | See `cookieDomain` in Configuration File section.  |

## Plugins

PlexSSO ships with several bundled plugins (including OIDC - see [`docs/oidc-plugin.md`](docs/oidc-plugin.md)
for its client registry and configuration). Any `*.Plugin.dll` found in the plugin directory is
loaded and its routes/endpoints registered automatically on startup - no additional configuration
is required to enable a plugin that is present.

### Disabling Plugins

To prevent a discovered plugin from being loaded at all (its services, routes, and endpoints will
not be registered), add its name to `disabledPlugins` in `config.json`:

```js
{
  "disabledPlugins": ["oidc"]
}
```

This is stronger than a plugin's own `enabled` flag (where one exists) since the plugin's
controllers are never wired into ASP.NET routing in the first place, rather than being reachable
but returning an error response.

## Extending

Extending PlexSSO to new use-cases and login systems can be done without modifying the core PlexSSO codebase.  
Create a new .dll library named "<your usecase>.Plugin.dll" in the working directory of the application. Within your library reference the core codebase and implement the `IPlugin` interface. This interface serves as the entrypoint to most functionality and will enable you to extend PlexSSO with anything new required for a particular login system or application.

## Contributing

Contributions welcome via pull requests and issues. For security issues please directly contact @drkno directly (see commits for email).
