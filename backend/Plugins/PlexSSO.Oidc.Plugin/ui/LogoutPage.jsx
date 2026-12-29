import React, { useCallback, useEffect, useState } from 'react';
import PlexOAuth from '@plexsso/common/PlexOAuth';
import { PosterBackdrop } from '@plexsso/common/components/ticket/Ticket';
import { ConfirmSignOutTicket, LoadingTicket, SignedOutTicket, SignOutFailedTicket } from '@plexsso/pages/login-page/views';
import { endClientSession, getLogoutRequest } from './api';

/**
 * Where an OIDC client (e.g. Radarr) sends people to sign out. Any site can link here, so unless the client proved it
 * is acting for whoever is signed in, they are asked first.
 */
const LogoutPage = ({ initialHash }) => {
    // Read once: the hash is removed from the address bar before any network request
    const [parameters] = useState(() => new URLSearchParams((initialHash ?? window.location.hash).slice(1)));
    const [phase, setPhase] = useState('loading');
    const [request, setRequest] = useState(null);

    const signOut = useCallback(async request => {
        setPhase('loading');
        try {
            await PlexOAuth.logout();
            const idToken = parameters.get('id_token_hint');
            // Not when someone else was signed in: they can only speak for themselves
            if (idToken && (request?.confirmed || request?.nobodySignedIn)) {
                await endClientSession(idToken);
            }
        } catch (e) {
            console.error(e);
            setPhase('failed');
            return;
        }
        // The server only returns addresses registered for the client; never follow anything but a web address
        if (request?.redirectUri && /^https?:\/\//i.test(request.redirectUri)) {
            window.location.replace(request.redirectUri);
            return;
        }
        setPhase('signedOut');
    }, [parameters]);

    useEffect(() => {
        let cancelled = false;
        // They include an ID token with the user's details, so keep it out of the browser's history
        window.history.replaceState(null, '', window.location.pathname);
        getLogoutRequest(parameters).then(result => {
            if (cancelled) {
                return;
            }
            setRequest(result);
            if (result?.confirmed || result?.nobodySignedIn) {
                signOut(result);
            } else {
                setPhase('confirm');
            }
        });
        return () => { cancelled = true; };
    }, [signOut, parameters]);

    let content = <LoadingTicket />;
    if (phase === 'confirm') {
        content = <ConfirmSignOutTicket onSignOut={() => signOut(request)} />;
    } else if (phase === 'failed') {
        content = <SignOutFailedTicket onRetry={() => signOut(request)} />;
    } else if (phase === 'signedOut') {
        content = <SignedOutTicket />;
    }
    return <PosterBackdrop>{content}</PosterBackdrop>;
};

export default LogoutPage;
