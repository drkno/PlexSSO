import React, { useEffect, useState } from 'react';
import { Card, Notice, Toggle } from '../components';
import usePluginConfig from '../usePluginConfig';
import { integrations } from './Integrations';

const descriptions = {
    oidc: 'Lets other apps use this site as their OpenID Connect login.',
    ombi: 'Signs people into Ombi with their own account.',
    overseerr: 'Signs people into Overseerr with their own account.',
    tautulli: 'Signs people into Tautulli with their own account.',
    deluge: 'Signs people into Deluge.'
};

/** Plugins with no form of their own get their config file edited as JSON. */
const RawConfigEditor = ({ name }) => {
    const plugin = usePluginConfig(name);
    const [text, setText] = useState('');
    const [parseError, setParseError] = useState(null);

    useEffect(() => {
        if (plugin.config && !plugin.dirty) {
            setText(JSON.stringify(plugin.config, null, 2));
        }
    }, [plugin.config, plugin.dirty]);

    if (!plugin.config) {
        return null;
    }
    return (
        <div className="admin-field">
            <span className="admin-field__label">{name}.config.json</span>
            <textarea
                className="admin-input admin-input--mono"
                rows="8"
                spellCheck="false"
                value={text}
                onChange={e => {
                    setText(e.target.value);
                    try {
                        plugin.replace(JSON.parse(e.target.value));
                        setParseError(null);
                    } catch {
                        setParseError('Not valid JSON yet.');
                    }
                }} />
            {parseError && <span className="admin-hint admin-hint--error">{parseError}</span>}
            <span className="admin-hint">Secrets show as ******** — leave them as they are to keep the saved values.</span>
            <div className="admin-card__footer">
                <button type="button" className="admin-button admin-button--ghost" disabled={!plugin.dirty} onClick={plugin.discard}>Discard</button>
                <button type="button" className="admin-button admin-button--primary" disabled={!plugin.dirty || !!parseError} onClick={plugin.save}>Save</button>
            </div>
        </div>
    );
};

const Plugins = ({ draft, update, plugins }) => {
    const disabled = new Set((draft.disabledPlugins || []).map(name => name.toLowerCase()));
    const setEnabled = (name, enabled) => update({
        disabledPlugins: enabled
            ? draft.disabledPlugins.filter(n => n.toLowerCase() !== name.toLowerCase())
            : [...draft.disabledPlugins, name]
    });

    return (
        <div className="admin-stack admin-stack--narrow">
            <Notice kind="info">Turning a plugin on or off takes effect after PlexSSO restarts.</Notice>
            {plugins.length === 0 && <p className="admin-hint">No plugins were found in the plugin directory.</p>}
            {plugins.map(plugin => {
                const wantEnabled = !disabled.has(plugin.name.toLowerCase());
                const pending = wantEnabled !== plugin.enabled;
                return (
                    <Card key={plugin.name}>
                        <Toggle
                            label={(
                                <>
                                    {plugin.name}
                                    {pending && <span className="admin-pill admin-pill--warn">{wantEnabled ? 'On after restart' : 'Off after restart'}</span>}
                                </>
                            )}
                            hint={descriptions[plugin.name] || 'A third-party plugin.'}
                            checked={wantEnabled}
                            onChange={enabled => setEnabled(plugin.name, enabled)} />
                        {plugin.enabled && plugin.hasConfig && !integrations[plugin.name] && plugin.name !== 'oidc' && (
                            <RawConfigEditor name={plugin.name} />
                        )}
                    </Card>
                );
            })}
        </div>
    );
};

export default Plugins;
