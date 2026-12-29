import React from 'react';
import { SecretPlaceholder } from '../../../common/api';
import { Card, Field, Notice } from '../components';
import usePluginConfig from '../usePluginConfig';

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

const IntegrationCard = ({ descriptor }) => {
    const plugin = usePluginConfig(descriptor.name);
    if (!plugin.config) {
        return null;
    }
    const fields = descriptor.configFields || [];
    const connected = fields.some(field => !field.secret && !!plugin.config[field.name]);
    return (
        <Card
            title={descriptor.displayName || descriptor.name}
            actions={<span className={`admin-pill${connected ? ' admin-pill--ok' : ''}`}>{connected ? 'Connected' : 'Off'}</span>}>
            {fields.map(field => (
                <Field key={field.name} label={field.label} hint={field.hint}>
                    <input
                        className="admin-input"
                        type={field.secret ? 'password' : (field.type || 'text')}
                        autoComplete={field.secret ? 'off' : undefined}
                        placeholder={field.placeholder || undefined}
                        value={plugin.config[field.name] || ''}
                        onFocus={e => field.secret && e.target.value === SecretPlaceholder && e.target.select()}
                        onChange={e => plugin.update({ [field.name]: e.target.value || null })} />
                </Field>
            ))}
            <PluginSaveControls plugin={plugin} />
        </Card>
    );
};

const Integrations = ({ plugins }) => {
    const available = plugins.filter(p => p.enabled && p.hasConfig && p.configFields?.length > 0);
    return (
        <div className="admin-stack admin-stack--narrow">
            {available.length === 0 && (
                <Notice>No integration plugins are loaded. Check the Plugins tab.</Notice>
            )}
            {available.map(p => <IntegrationCard key={p.name} descriptor={p} />)}
        </div>
    );
};

export default Integrations;
