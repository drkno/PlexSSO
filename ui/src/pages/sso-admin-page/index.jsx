import React, { useEffect, useState } from 'react';
import { getUser } from '../../common/api';
import { PosterBackdrop } from '../../common/components/ticket/Ticket';
import LoginPage from '../login-page';
import { BlockedTicket, LoadingTicket } from '../login-page/views';
import PlexOAuth from '../../common/PlexOAuth';
import AdminPage from './AdminPage';

/** Only the server owner gets past this; everyone else signs in or sees a refusal. */
const AdminGate = () => {
    const [user, setUser] = useState(undefined);

    useEffect(() => {
        getUser().then(setUser).catch(() => setUser(null));
    }, []);

    if (user === undefined) {
        return <PosterBackdrop><LoadingTicket /></PosterBackdrop>;
    }
    if (!user) {
        return <LoginPage onSignedIn={setUser} />;
    }
    if (user.isOwner && !user.adminPanelEnabled) {
        return (
            <PosterBackdrop muted>
                <BlockedTicket message='The admin panel is turned off. Set "adminPanelEnabled": true in config.json and restart PlexSSO to use it.' user={user} />
            </PosterBackdrop>
        );
    }
    if (!user.isOwner) {
        const signOut = async () => {
            try {
                await PlexOAuth.logout();
                setUser(null);
            } catch {
                // It can explain and retry
                window.location = '/sso/logout';
            }
        };
        return (
            <PosterBackdrop muted>
                <BlockedTicket message="The admin panel is only open to the server owner." user={user} onSignOut={signOut} />
            </PosterBackdrop>
        );
    }
    return <AdminPage user={user} />;
};

export default AdminGate;
