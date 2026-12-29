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

/** How to handle an OIDC client's request to sign out, or null if it can't be checked. */
export const getLogoutRequest = async parameters => {
    try {
        const response = await fetch('/oidc/logout/request', { method: 'POST', body: parameters });
        return response.ok ? await response.json() : null;
    } catch {
        return null;
    }
};

/** Ends the session at an OIDC client that this ID token was issued for. */
export const endClientSession = async idToken => {
    const response = await fetch('/oidc/logout/session', {
        method: 'POST',
        headers: { [CsrfHeaderName]: await getFreshCsrfToken() },
        body: new URLSearchParams({ id_token_hint: idToken })
    });
    if (!response.ok) {
        throw new Error(`Ending the session failed with status ${response.status}`);
    }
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
