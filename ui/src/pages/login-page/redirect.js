/**
 * The only same-origin path a returnUrl may point at: the OIDC plugin sends people here from /oidc/authorize.
 * Anything else (other paths, other origins, javascript: URLs) is ignored, so the login page can't be used to
 * redirect people elsewhere or run script.
 */
const AllowedReturnPath = '/oidc/authorize';

export const toSafeReturnPath = returnUrl => {
    if (!returnUrl) {
        return null;
    }
    let url;
    try {
        url = new URL(returnUrl, window.location.origin);
    } catch {
        return null;
    }
    if (url.origin !== window.location.origin || url.pathname !== AllowedReturnPath) {
        return null;
    }
    return url.pathname + url.search;
};

/**
 * Where to send the user after signing in, worked out from the URL this page was loaded at:
 * - /<service>/<path> when nginx bounced them here from a protected service
 * - ?returnUrl=... when the OIDC plugin sent them here
 */
export const getRedirectParams = () => {
    const urlParams = new URLSearchParams(window.location.search);
    const redirectPath = toSafeReturnPath(urlParams.get('returnUrl'));
    if (redirectPath) {
        const clientId = new URL(redirectPath, window.location.origin).searchParams.get('client_id');
        return { service: 'oidc', path: '/', redirectPath, label: clientId || 'the app' };
    }

    const location = window.location.pathname;
    if (location !== '/' && !!location && !location.startsWith('/redirect/') && !location.startsWith('/sso/')) {
        const service = location.split('/')[1];
        const path = location.substring(service.length + 1) + window.location.search + window.location.hash;
        return { service, path, redirectPath: `/redirect/${service}${path}`, label: service };
    }
    return null;
};
