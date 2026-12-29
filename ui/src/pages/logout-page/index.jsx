import React, { useCallback, useState } from 'react';
import PlexOAuth from '../../common/PlexOAuth';
import { PosterBackdrop } from '../../common/components/ticket/Ticket';
import { ConfirmSignOutTicket, LoadingTicket, SignedOutTicket, SignOutFailedTicket } from '../login-page/views';

/** Generic PlexSSO sign-out page (used when no plugin handles /sso/logout). */
const LogoutPage = () => {
    const [phase, setPhase] = useState('confirm');

    const signOut = useCallback(async () => {
        setPhase('loading');
        try {
            await PlexOAuth.logout();
            setPhase('signedOut');
        } catch (e) {
            console.error(e);
            setPhase('failed');
        }
    }, []);

    let content = <LoadingTicket />;
    if (phase === 'confirm') {
        content = <ConfirmSignOutTicket onSignOut={signOut} />;
    } else if (phase === 'failed') {
        content = <SignOutFailedTicket onRetry={signOut} />;
    } else if (phase === 'signedOut') {
        content = <SignedOutTicket />;
    }
    return <PosterBackdrop>{content}</PosterBackdrop>;
};

export default LogoutPage;
