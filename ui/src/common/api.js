import Cookie from './Cookie';

export const CsrfHeaderName = 'X-PlexSSO-CSRF-Token';

export const getCsrfToken = () => Cookie.getCookiesForString(document.cookie)
    .filter(cookie => cookie.getName() === CsrfHeaderName)
    .map(cookie => cookie.getValue())[0] || '';

/**
 * The CSRF token is tied to whoever is signed in, so one from before signing in or out is rejected. Any response
 * sets a fresh one, so fetch a cheap endpoint first and use the token it hands back.
 */
export const getFreshCsrfToken = async () => {
    try {
        await fetch('/api/v2/healthcheck', { cache: 'no-store' });
    } catch {
        // fall back to the token we already have
    }
    return getCsrfToken();
};

const request = async (method, url, body) => {
    const headers = { 'Accept': 'application/json' };
    if (body !== undefined) {
        headers['Content-Type'] = 'application/json';
    }
    if (method !== 'GET') {
        headers[CsrfHeaderName] = await getFreshCsrfToken();
    }
    const response = await fetch(url, {
        method,
        headers,
        body: body === undefined ? undefined : JSON.stringify(body)
    });
    let data = null;
    try {
        data = await response.json();
    } catch {
        // empty or non-JSON body
    }
    return { ok: response.ok, status: response.status, data };
};

/** The signed-in user, or null when nobody is signed in. */
export const getUser = async () => {
    const { ok, data } = await request('GET', '/api/v2/user');
    return ok ? data : null;
};

let pluginUiManifestPromise = null;

/** Enabled UI plugins and allowed login return paths from the server (caches successful responses only). */
export const getPluginUiManifest = () => {
    if (!pluginUiManifestPromise) {
        pluginUiManifestPromise = request('GET', '/api/v2/plugins/ui').then(({ ok, data }) => {
            if (!ok || !data) {
                pluginUiManifestPromise = null;
                throw new Error('Could not load plugin UI manifest');
            }
            return data;
        }, err => {
            pluginUiManifestPromise = null;
            throw err;
        });
    }
    return pluginUiManifestPromise;
};

export const adminApi = {
    getConfig: () => request('GET', '/api/v2/admin/config'),
    saveConfig: config => request('PUT', '/api/v2/admin/config', config),
    getPlugins: () => request('GET', '/api/v2/admin/plugins'),
    getPluginConfig: name => request('GET', `/api/v2/admin/plugins/${encodeURIComponent(name)}/config`),
    savePluginConfig: (name, config) => request('PUT', `/api/v2/admin/plugins/${encodeURIComponent(name)}/config`, config)
};

/** Shown by the API in place of a stored secret; sending it back unchanged keeps the secret. */
export const SecretPlaceholder = '********';

export const tierLabels = {
    Owner: 'Owner',
    HomeUser: 'Home user',
    NormalUser: 'Friend',
    NoAccess: 'No access'
};
