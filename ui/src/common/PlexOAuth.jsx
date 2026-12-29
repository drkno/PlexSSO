import { getFreshCsrfToken } from './api';
import { sleep } from './utils';

// Where earlier versions kept a Plex token for "remember me". The server remembers now
localStorage.removeItem('plex_token');

const CsrfHeaderName = 'X-PlexSSO-CSRF-Token';

class EventEmitter {
    constructor() {
        this._listeners = {};
    }

    /** Returns a function that stops listening. */
    on(event, callback) {
        if (!this._listeners[event]) {
            this._listeners[event] = new Set();
        }
        this._listeners[event].add(callback);
        return () => { this._listeners[event].delete(callback); };
    }

    emit(event, ...data) {
        if (this._listeners[event]) {
            for (let listener of this._listeners[event]) {
                listener(...data);
            }
        }
    }
}

class PlexLoginWindow {
    constructor() {
        this._window = null;
    }

    show() {
        const width = window.innerWidth || document.documentElement.clientWidth || window.screen.width;
        const height = window.innerHeight || document.documentElement.clientHeight || window.screen.height;
        const left = ((width / 2) - 300) + (window.screenLeft || window.screenX);
        const top = ((height / 2) - 350) + (window.screenTop || window.screenY);
        this._window = window.open('', 'PlexSSO', `scrollbars=yes, width=${600}, height=${700}, top=${top}, left=${left}`);
        if (window.focus) {
            // Null if the browser blocked it
            this._window?.focus();
        }
    }

    hide() {
        if (this._window) {
            this._window.close();
        }
    }

    goTo(url) {
        if (this._window) {
            this._window.location = url;
        }
    }

    isHidden() {
        return !!this._window && this._window.closed;
    }
}

class PlexOAuth extends EventEmitter {
    constructor() {
        super();
        this._window = new PlexLoginWindow();
        this._loggedInStatus = null;
        this._cancelled = false;
    }

    /** Stops waiting for the Plex pop-up. */
    cancelLogin() {
        this._cancelled = true;
        this._window.hide();
    }

    _setLoggedInStatus(status) {
        if (this._loggedInStatus !== status) {
            this._loggedInStatus = status;
            this.emit('loggedInStatus', status);
        }
    }

    async _post(path, headers = {}, body = undefined) {
        return await fetch(path, {
            method: 'POST',
            headers: { 'Content-Type': 'application/json', [CsrfHeaderName]: this._csrfToken, ...headers },
            body: body && JSON.stringify(body)
        });
    }

    /**
     * Signs in with Plex in a pop-up. The server starts the sign-in and collects the result itself, so all this page does
     * is ask whether it's done yet.
     */
    async login(rememberMe, service, location) {
        const cancelled = { success: false, loggedIn: false, accessBlocked: false, cancelled: true };
        const failed = { ...cancelled, cancelled: false };
        this._cancelled = false;
        // Has to be opened before anything else, or the browser blocks it
        this._window.show();
        try {
            this._csrfToken = await getFreshCsrfToken();
            const start = await this._post('/api/v2/login/start');
            if (!start.ok) {
                return failed;
            }
            const { authUrl } = await start.json();
            // Lets the page offer a plain link when the browser blocked the pop-up
            this.emit('authUrl', authUrl);
            this._window.goTo(authUrl);

            while (!this._cancelled) {
                // Checked before asking, as the pop-up may be closed right after signing in
                const closed = this._window.isHidden();
                const response = await this._post('/api/v2/login/complete', {
                    'X-PlexSSO-For': service || '',
                    'X-PlexSSO-Original-URI': location || ''
                }, { remember: !!rememberMe });
                // 202: not yet. 429: asked too often
                if (response.status !== 202 && response.status !== 429) {
                    const json = await response.json();
                    this._setLoggedInStatus(json);
                    return json;
                }
                if (closed) {
                    break;
                }
                await sleep(1000);
            }
            return cancelled;
        } catch (e) {
            console.error(e);
            return failed;
        } finally {
            this._window.hide();
        }
    }

    async logout() {
        const csrfToken = await getFreshCsrfToken();
        const response = await fetch('/api/v2/logout', {
            method: 'POST',
            headers: {
                [CsrfHeaderName]: csrfToken
            }
        });
        if (!response.ok) {
            throw new Error(`Signing out failed with status ${response.status}`);
        }
        this._setLoggedInStatus({
            success: true,
            loggedIn: false,
            tier: 'NoAccess',
            accessBlocked: false,
            message: ''
        });
        return this._loggedInStatus;
    }

    async isLoggedIn(service, location) {
        if (this._loggedInStatus !== null) {
            return this._loggedInStatus;
        }

        const response = await fetch('/api/v2/sso', {
            headers: {
                'X-PlexSSO-For': service || '',
                'X-PlexSSO-Original-URI': location || ''
            }
        });

        try {
            const json = await response.json();
            if (json.loggedIn) {
                this._setLoggedInStatus(json);
                return this._loggedInStatus;
            }
        } catch (e) {
            console.error(e);
            // fall-through, assume not logged in
        }

        this._setLoggedInStatus({
            success: true,
            loggedIn: false,
            tier: 'NoAccess',
            accessBlocked: false,
            message: ''
        });
        return this._loggedInStatus;
    }
}

const singletonInstance = new PlexOAuth();
export default singletonInstance;
