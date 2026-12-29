import React, { lazy, Suspense, useEffect, useState } from 'react';
import LoginPage from './pages/login-page';
import LogoutPage from './pages/logout-page';
import { getPluginUiManifest } from './common/api';
import { findPluginRoute } from './common/pluginUi';
import { PosterBackdrop } from './common/components/ticket/Ticket';
import { BlockedTicket, ConnectionFailedTicket, LoadingTicket, SignOutFailedTicket } from './pages/login-page/views';

const AdminPage = lazy(() => import('./pages/sso-admin-page'));

const AccessDeniedPage = () => (
    <PosterBackdrop muted>
        <BlockedTicket />
    </PosterBackdrop>
);

const LoadingBackdrop = () => (
    <PosterBackdrop><LoadingTicket /></PosterBackdrop>
);

const PluginRouteHost = ({ pluginRoute, isLogout, fallback }) => {
    // Capture before scrubbing so secrets in the fragment (e.g. OIDC id_token_hint) never linger in the URL/history
    const [initialHash] = useState(() => window.location.hash);
    const [state, setState] = useState('loading');

    useEffect(() => {
        if (pluginRoute.clearHash && window.location.hash) {
            window.history.replaceState(null, '', window.location.pathname + window.location.search);
        }
    }, [pluginRoute.clearHash]);

    useEffect(() => {
        if (state !== 'loading') {
            return undefined;
        }
        let cancelled = false;
        getPluginUiManifest()
            .then(manifest => {
                if (!cancelled) {
                    setState((manifest.enabled || []).includes(pluginRoute.pluginName) ? 'enabled' : 'disabled');
                }
            })
            .catch(() => {
                if (!cancelled) {
                    setState('failed');
                }
            });
        return () => { cancelled = true; };
    }, [state, pluginRoute.pluginName]);

    if (state === 'loading') {
        return <LoadingBackdrop />;
    }
    if (state === 'failed') {
        const retry = () => setState('loading');
        return (
            <PosterBackdrop muted>
                {isLogout ? <SignOutFailedTicket onRetry={retry} /> : <ConnectionFailedTicket onRetry={retry} />}
            </PosterBackdrop>
        );
    }
    if (state === 'disabled') {
        return fallback;
    }
    const PluginComponent = pluginRoute.Component;
    return (
        <Suspense fallback={<LoadingBackdrop />}>
            <PluginComponent initialHash={initialHash} />
        </Suspense>
    );
};

const App = () => {
    const path = window.location.pathname;
    if (path.startsWith('/sso/403')) {
        return <AccessDeniedPage />;
    }
    if (path.startsWith('/sso/admin')) {
        return (
            <Suspense fallback={<LoadingBackdrop />}>
                <AdminPage />
            </Suspense>
        );
    }
    const pluginRoute = findPluginRoute(path);
    if (pluginRoute) {
        const isLogout = path.startsWith('/sso/logout');
        const fallback = isLogout ? <LogoutPage /> : <LoginPage />;
        return <PluginRouteHost pluginRoute={pluginRoute} isLogout={isLogout} fallback={fallback} />;
    }
    if (path.startsWith('/sso/logout')) {
        return <LogoutPage />;
    }
    return <LoginPage />;
};

export default App;
