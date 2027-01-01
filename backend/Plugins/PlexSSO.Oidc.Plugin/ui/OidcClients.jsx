import React, { useState } from 'react';
import { SecretPlaceholder } from '@plexsso/common/api';
import { Card, Field, newId, Notice, TagInput, Toggle } from '@plexsso/pages/sso-admin-page/components';
import usePluginConfig from '@plexsso/pages/sso-admin-page/usePluginConfig';
import { PluginSaveControls } from '@plexsso/pages/sso-admin-page/sections/Integrations';
import './OidcClients.css';

const randomSecret = () => {
    const bytes = new Uint8Array(32);
    crypto.getRandomValues(bytes);
    return Array.from(bytes, b => b.toString(16).padStart(2, '0')).join('');
};

const protection = (client, requirePkce) => {
    const hasSecret = !!client.clientSecret;
    if (hasSecret && requirePkce) return { label: 'Secret + PKCE', ok: true };
    if (hasSecret) return { label: 'Secret', ok: true };
    if (requirePkce) return { label: 'PKCE', ok: true };
    return { label: 'No secret or PKCE', ok: false };
};

const ClientEditor = ({ client, duplicate, requirePkce, onChange, onRemove }) => {
    const [revealed, setRevealed] = useState(false);
    const state = protection(client, requirePkce);
    const secretIsStored = client.clientSecret === SecretPlaceholder;
    // The saved secret is looked up by client ID, so renaming a client needs a new secret
    const [savedClientId] = useState(client.clientId);
    const renamedWithStoredSecret = secretIsStored && !!savedClientId && client.clientId !== savedClientId;
    return (
        <div className="admin-client">
            <div className="admin-client__head">
                <input
                    aria-label="Client ID"
                    className="admin-service-name"
                    placeholder="client id"
                    value={client.clientId || ''}
                    onChange={e => onChange({ clientId: e.target.value })} />
                <span className={`admin-pill${state.ok ? ' admin-pill--ok' : ' admin-pill--warn'}`}>{state.label}</span>
                <button type="button" className="admin-button admin-button--ghost" onClick={onRemove}>Remove</button>
            </div>
            {duplicate && <Notice kind="error">Another client has this ID. Combine them: only the first one's settings are used.</Notice>}
            <div className="admin-grid-2">
                <Field
                    label="Client secret"
                    hint={secretIsStored ? 'A secret is saved. Generate a new one to replace it.' : 'Strongly recommended for server-side apps.'}
                    readOnlyReason={renamedWithStoredSecret ? 'You changed the client ID, so the saved secret can\'t be kept. Generate or enter a new one before saving.' : null}>
                    <span className="admin-input-row">
                        <input
                            className="admin-input admin-input--mono"
                            type={revealed && !secretIsStored ? 'text' : 'password'}
                            autoComplete="off"
                            value={client.clientSecret || ''}
                            onFocus={e => secretIsStored && e.target.select()}
                            onChange={e => onChange({ clientSecret: e.target.value || null })} />
                        <button
                            type="button"
                            className="admin-button"
                            onClick={() => { onChange({ clientSecret: randomSecret() }); setRevealed(true); }}>
                            Generate
                        </button>
                    </span>
                </Field>
                <Field label="Access rules service" hint="Which service's access rules apply. Defaults to the client ID.">
                    <input
                        className="admin-input"
                        placeholder={client.clientId || ''}
                        value={client.serviceName || ''}
                        onChange={e => onChange({ serviceName: e.target.value || null })} />
                </Field>
            </div>
            <div className="admin-field">
                <span className="admin-field__label">Redirect URIs (must match exactly)</span>
                <TagInput
                    mono
                    label="Redirect URIs"
                    values={client.redirectUris || []}
                    placeholder="https://app.example.com/callback"
                    onChange={redirectUris => onChange({ redirectUris })} />
            </div>
            <div className="admin-grid-2">
                <Field
                    label="Shared identity"
                    hint="Signs everyone in to this app as this one user. For apps that only accept a single OIDC user, like Radarr and Sonarr: enter the same value as their OIDC User."
                    readOnlyReason={client.sharedSubject ? 'Everyone this app\'s access rules allow will have this user\'s full access to it. With no rules, that\'s everyone on your Plex server.' : null}>
                    <input
                        className="admin-input"
                        placeholder="Off: people sign in as themselves"
                        value={client.sharedSubject || ''}
                        onChange={e => onChange({ sharedSubject: e.target.value || null })} />
                </Field>
                <Field
                    label="Back-channel logout URL"
                    hint="Lets this site end sessions in the app when people sign out or lose access. Their Plex tokens are stored, encrypted, to check this. Clearing it ends the app's current sessions."
                    readOnlyReason={client.backchannelLogoutUri && !/^https?:\/\/[^/]/i.test(client.backchannelLogoutUri) ? 'This must start with http:// or https://, or it won\'t be used.' : null}>
                    <input
                        className="admin-input"
                        type="url"
                        placeholder="https://radarr.example.com/logout/backchannel"
                        value={client.backchannelLogoutUri || ''}
                        onChange={e => onChange({ backchannelLogoutUri: e.target.value || null })} />
                </Field>
            </div>
            <div className="admin-field">
                <span className="admin-field__label">Addresses to return to after signing out (must match exactly)</span>
                <TagInput
                    mono
                    label="Addresses to return to after signing out"
                    values={client.postLogoutRedirectUris || []}
                    placeholder="https://radarr.example.com/signout-callback-oidc"
                    onChange={postLogoutRedirectUris => onChange({ postLogoutRedirectUris })} />
            </div>
        </div>
    );
};

const OidcClients = ({ plugins }) => {
    const loaded = plugins.some(p => p.name === 'oidc' && p.enabled);
    const plugin = usePluginConfig('oidc');
    const [keys] = useState(() => new WeakMap());

    if (!loaded) {
        return <Notice>The OIDC plugin isn't loaded. Enable it on the Plugins tab.</Notice>;
    }
    if (!plugin.config) {
        return <p className="admin-hint">Loading…</p>;
    }

    const config = plugin.config;
    const clients = config.clients || [];
    const keyFor = client => {
        if (!keys.has(client)) keys.set(client, newId());
        return keys.get(client);
    };
    const setClients = next => plugin.update({ clients: next });

    return (
        <div className="admin-stack">
            <Card
                title="Clients"
                description="Each app that may use this site as its login. Requests from anything not listed are refused."
                actions={(
                    <button
                        type="button"
                        className="admin-button admin-button--primary"
                        onClick={() => setClients([...clients, { clientId: '', clientSecret: randomSecret(), redirectUris: [] }])}>
                        Add client
                    </button>
                )}>
                {clients.length === 0 && <p className="admin-hint">No clients yet.</p>}
                {clients.map((client, index) => (
                    <ClientEditor
                        key={keyFor(client)}
                        client={client}
                        duplicate={!!client.clientId && clients.some(c => c !== client && c.clientId === client.clientId)}
                        requirePkce={config.requirePkce}
                        onChange={changes => {
                            const updated = { ...client, ...changes };
                            keys.set(updated, keyFor(client));
                            setClients(clients.map((c, i) => i === index ? updated : c));
                        }}
                        onRemove={() => setClients(clients.filter((_, i) => i !== index))} />
                ))}
            </Card>

            <Card title="Provider">
                <Field label="Issuer" hint="This site's public address. Pins the issuer in tokens; otherwise it comes from each request.">
                    <input
                        className="admin-input"
                        type="url"
                        placeholder="https://login.example.com"
                        value={config.issuer || ''}
                        onChange={e => plugin.update({ issuer: e.target.value || null })} />
                </Field>
                <Toggle
                    label="Require PKCE for all clients"
                    hint="Clients that send a PKCE challenge always have it checked."
                    checked={config.requirePkce}
                    onChange={requirePkce => plugin.update({ requirePkce })} />
                <Toggle
                    label="Enabled"
                    hint="Turn the OIDC provider off without unloading the plugin."
                    checked={config.enabled}
                    onChange={enabled => plugin.update({ enabled })} />
            </Card>

            <section className="admin-card admin-card--danger">
                <Toggle
                    label="Trust every app under your cookie domain"
                    hint="Lets apps that aren't listed above sign people in, if they are on your cookie domain. Listed clients still need their redirect addresses. Only turn this on if nobody else can host a page anywhere on that domain."
                    checked={config.trustCookieDomainClients}
                    onChange={trustCookieDomainClients => plugin.update({ trustCookieDomainClients })} />
            </section>

            <PluginSaveControls plugin={plugin} />
        </div>
    );
};

export default OidcClients;
