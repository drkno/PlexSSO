import React, { useCallback, useEffect, useState } from 'react';
import PlexOAuth from '../../common/PlexOAuth';
import { getPluginUiManifest, getUser } from '../../common/api';
import { PosterBackdrop } from '../../common/components/ticket/Ticket';
import { getRedirectParams, hasReturnUrl } from './redirect';
import { BlockedTicket, ConnectionFailedTicket, ErrorTicket, LoadingTicket, NoAccessTicket, SignedInTicket, SignInTicket } from './views';

const phaseFor = result => {
    if (result.accessBlocked) {
        return result.status === 400 ? 'error' : 'blocked';
    }
    return result.loggedIn ? 'signedIn' : 'signedOut';
};

/**
 * Sign-in and its outcomes. `onSignedIn` lets another page (the admin panel) take over once a user is signed in.
 */
const LoginPage = ({ onSignedIn }) => {
    const [targetState, setTargetState] = useState(() => (
        hasReturnUrl() ? { status: 'loading', target: null } : { status: 'ready', target: getRedirectParams() }
    ));
    const [phase, setPhase] = useState('loading');
    const [message, setMessage] = useState(null);
    const [failed, setFailed] = useState(false);
    const [user, setUser] = useState(null);
    const [authUrl, setAuthUrl] = useState(null);
    const [remember, setRemember] = useState(false);

    useEffect(() => {
        if (targetState.status !== 'loading') {
            return undefined;
        }
        let cancelled = false;
        getPluginUiManifest()
            .then(manifest => {
                if (!cancelled) {
                    setTargetState({ status: 'ready', target: getRedirectParams(manifest.loginReturnPaths || []) });
                }
            })
            .catch(() => {
                if (!cancelled) {
                    setTargetState({ status: 'failed', target: null });
                }
            });
        return () => { cancelled = true; };
    }, [targetState.status]);

    const targetReady = targetState.status === 'ready';
    const target = targetState.target;
    const service = target?.service || '';
    const path = target?.path || '/';

    const apply = useCallback(async result => {
        setPhase(phaseFor(result));
        setMessage(result.message || null);
        setFailed(result.success === false && !result.cancelled);
        setUser(result.loggedIn || result.accessBlocked ? await getUser() : null);
    }, []);

    useEffect(() => {
        if (targetReady) {
            PlexOAuth.isLoggedIn(service, path).then(apply);
        }
    }, [targetReady, service, path, apply]);

    useEffect(() => PlexOAuth.on('authUrl', setAuthUrl), []);

    useEffect(() => {
        if (phase === 'signedIn' && user && onSignedIn) {
            onSignedIn(user);
        }
    }, [phase, user, onSignedIn]);

    // Sending people on to where they were going, as before: once the page is idle, or after a second
    useEffect(() => {
        // Only ever follow a same-origin path ("/x", never "//host" or "scheme:")
        if (phase !== 'signedIn' || !target || onSignedIn || !/^\/(?![\/\\])/.test(target.redirectPath)) {
            return undefined;
        }
        const go = () => { window.location = target.redirectPath; };
        if ('requestIdleCallback' in window) {
            const handle = requestIdleCallback(go, { timeout: 1000 });
            return () => cancelIdleCallback(handle);
        }
        const handle = setTimeout(go, 1000);
        return () => clearTimeout(handle);
    }, [phase, target, onSignedIn]);

    const signIn = async () => {
        setAuthUrl(null);
        setPhase('waiting');
        apply(await PlexOAuth.login(remember, service, path));
    };

    const signOut = async () => {
        try {
            apply(await PlexOAuth.logout());
        } catch (e) {
            console.error(e);
            setPhase('error');
        }
    };

    const checkAgain = async () => {
        // Signing in again re-reads the user's access from Plex
        await signIn();
    };

    const muted = targetState.status === 'failed'
        || ['blocked', 'error'].includes(phase)
        || (phase === 'signedIn' && user?.tier === 'NoAccess');

    let content;
    if (targetState.status === 'failed') {
        content = <ConnectionFailedTicket onRetry={() => setTargetState({ status: 'loading', target: null })} />;
    } else switch (phase) {
        case 'signedOut':
        case 'waiting':
            content = (
                <SignInTicket
                    target={target}
                    waiting={phase === 'waiting'}
                    authUrl={authUrl}
                    failed={failed}
                    remember={remember}
                    onRememberChange={setRemember}
                    onSignIn={signIn}
                    onCancel={() => PlexOAuth.cancelLogin()} />
            );
            break;
        case 'signedIn':
            content = user?.tier === 'NoAccess'
                ? <NoAccessTicket user={user} onSignOut={signOut} onCheckAgain={checkAgain} />
                : <SignedInTicket user={user} target={target} onSignOut={signOut} />;
            break;
        case 'blocked':
            content = user?.tier === 'NoAccess'
                ? <NoAccessTicket user={user} onSignOut={signOut} onCheckAgain={checkAgain} />
                : <BlockedTicket message={message} target={target} user={user} onSignOut={user ? signOut : null} />;
            break;
        case 'error':
            content = <ErrorTicket onRetry={signOut} />;
            break;
        default:
            content = <LoadingTicket />;
    }

    return <PosterBackdrop muted={muted}>{content}</PosterBackdrop>;
};

export default LoginPage;
