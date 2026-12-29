import { CsrfHeaderName, getFreshCsrfToken } from '@plexsso/common/api';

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
