import { getPluginUi } from '../../common/pluginUi';

export const hasReturnUrl = () => new URLSearchParams(window.location.search).has('returnUrl');

/**
 * Only same-origin paths explicitly registered by an enabled plugin (via IPlugin.AllowedLoginReturnPaths) are
 * accepted for ?returnUrl=... Anything else (other paths, other origins, javascript: URLs) is ignored, so the
 * login page can't be used to redirect people elsewhere or run script.
 */
export const matchSafeReturnPath = (returnUrl, loginReturnPaths = []) => {
    if (!returnUrl || !loginReturnPaths.length) {
        return null;
    }
    let url;
    try {
        url = new URL(returnUrl, window.location.origin);
    } catch {
        return null;
    }
    if (url.origin !== window.location.origin) {
        return null;
    }
    const match = loginReturnPaths.find(entry => entry.path === url.pathname);
    if (!match) {
        return null;
    }
    return { plugin: match.plugin, redirectPath: url.pathname + url.search, url };
};

/**
 * Where to send the user after signing in, worked out from the URL this page was loaded at:
 * - /<service>/<path> when nginx bounced them here from a protected service
 * - ?returnUrl=... when an enabled plugin sent them here
 */
export const getRedirectParams = (loginReturnPaths = []) => {
    const urlParams = new URLSearchParams(window.location.search);
    const matched = matchSafeReturnPath(urlParams.get('returnUrl'), loginReturnPaths);
    if (matched) {
        const label = getPluginUi(matched.plugin)?.getReturnLabel?.(matched.url) || 'the app';
        return { service: matched.plugin, path: '/', redirectPath: matched.redirectPath, label };
    }

    const location = window.location.pathname;
    if (location !== '/' && !!location && !location.startsWith('/redirect/') && !location.startsWith('/sso/')) {
        const service = location.split('/')[1];
        const path = location.substring(service.length + 1) + window.location.search + window.location.hash;
        return { service, path, redirectPath: `/redirect/${service}${path}`, label: service };
    }
    return null;
};
