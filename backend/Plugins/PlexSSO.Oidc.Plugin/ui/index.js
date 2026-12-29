import { lazy } from 'react';

export default {
    name: 'oidc',
    routes: [
        {
            path: '/sso/logout',
            clearHash: true,
            Component: lazy(() => import('./LogoutPage.jsx'))
        }
    ],
    adminSection: {
        id: 'oidc',
        label: 'OIDC clients',
        description: 'Apps allowed to use this site as their login.',
        Component: lazy(() => import('./OidcClients.jsx'))
    },
    getReturnLabel: url => url.searchParams.get('client_id') || 'the app'
};
