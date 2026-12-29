import React from 'react';
import { SecretPlaceholder } from '../../../common/api';
import { Card, Field, Notice } from '../components';
import usePluginConfig from '../usePluginConfig';

export const integrations = {
    ombi: { label: 'Ombi', fields: ['publicHostname'] },
    overseerr: { label: 'Overseerr', fields: ['publicHostname'] },
    tautulli: { label: 'Tautulli', fields: ['publicHostname', 'apiKey'] },
    deluge: { label: 'Deluge', fields: ['publicHostname'] }
};

const fieldInfo = {
    publicHostname: {
        label: 'Public address',
        hint: 'Where people reach it, and where PlexSSO signs them in. Must be reachable from PlexSSO.',
        placeholder: 'https://app.example.com'
    },
    apiKey: {
        label: 'API key',
        hint: 'Needed for Tautulli 2.17.1 and later. Leave as is to keep the saved key, unless you change the address.',
        secret: true
    }
};

export const PluginSaveControls = ({ plugin }) => (
    <div className="admin-card__footer">
        {plugin.status.error && <span className="admin-hint admin-hint--error" role="alert">{plugin.status.error}</span>}
        {!plugin.dirty && plugin.status.savedAt && <span className="admin-hint" role="status">Saved</span>}
        <button type="button" className="admin-button admin-button--ghost" disabled={!plugin.dirty} onClick={plugin.discard}>Discard</button>
        <button
            type="button"
            className="admin-button admin-button--primary"
            disabled={!plugin.dirty || plugin.status.state === 'saving'}
            onClick={plugin.save}>
            {plugin.status.state === 'saving' ? 'Saving…' : 'Save'}
        </button>
    </div>
);

const IntegrationCard = ({ name, definition }) => {
    const plugin = usePluginConfig(name);
    if (!plugin.config) {
        return null;
    }
    const connected = !!plugin.config.publicHostname;
    return (
        <Card
            title={definition.label}
            actions={<span className={`admin-pill${connected ? ' admin-pill--ok' : ''}`}>{connected ? 'Connected' : 'Off'}</span>}>
            {definition.fields.map(field => {
                const info = fieldInfo[field];
                return (
                    <Field key={field} label={info.label} hint={info.hint}>
                        <input
                            className="admin-input"
                            type={info.secret ? 'password' : 'url'}
                            autoComplete="off"
                            placeholder={info.placeholder}
                            value={plugin.config[field] || ''}
                            onFocus={e => info.secret && e.target.value === SecretPlaceholder && e.target.select()}
                            onChange={e => plugin.update({ [field]: e.target.value || null })} />
                    </Field>
                );
            })}
            <PluginSaveControls plugin={plugin} />
        </Card>
    );
};

const Integrations = ({ plugins }) => {
    const available = plugins.filter(p => p.enabled && p.hasConfig && integrations[p.name]);
    return (
        <div className="admin-stack admin-stack--narrow">
            {available.length === 0 && (
                <Notice>No integration plugins are loaded. Check the Plugins tab.</Notice>
            )}
            {available.map(p => <IntegrationCard key={p.name} name={p.name} definition={integrations[p.name]} />)}
        </div>
    );
};

export default Integrations;
