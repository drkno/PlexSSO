import React, { lazy, Suspense } from 'react';
import LoginPage from './pages/login-page';
import LogoutPage from './pages/logout-page';
import { PosterBackdrop } from './common/components/ticket/Ticket';
import { BlockedTicket, LoadingTicket } from './pages/login-page/views';

const AdminPage = lazy(() => import('./pages/sso-admin-page'));

const AccessDeniedPage = () => (
    <PosterBackdrop muted>
        <BlockedTicket />
    </PosterBackdrop>
);

const App = () => {
    const path = window.location.pathname;
    if (path.startsWith('/sso/403')) {
        return <AccessDeniedPage />;
    }
    if (path.startsWith('/sso/logout')) {
        return <LogoutPage />;
    }
    if (path.startsWith('/sso/admin')) {
        return (
            <Suspense fallback={<PosterBackdrop><LoadingTicket /></PosterBackdrop>}>
                <AdminPage />
            </Suspense>
        );
    }
    return <LoginPage />;
};

export default App;
