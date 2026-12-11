import React from 'react';
import { Card, Field } from '../components';

const cliReason = 'Set on the command line, which overrides this on every start.';

const roleMapping = [
    ['Server owner', 'Owner'],
    ['Plex Home member', 'Home user'],
    ['Shared user (friend)', 'Friend'],
    ['Not shared', 'No access']
];

const Providers = ({ draft, update }) => {
    const idFromCli = draft.setOnCommandLine.includes('serverIdentifier');
    const prefsFromCli = draft.setOnCommandLine.includes('plexPreferencesFile');
    const prefsLocked = prefsFromCli || (draft.editableOnlyInConfigFile || []).includes('plexPreferencesFile');
    return (
        <div className="admin-stack">
            <Card
                title="Plex"
                description="Sign-in with plex.tv. People get in if your Plex server is shared with them."
                actions={<span className="admin-pill admin-pill--ok">Enabled</span>}>
                <div className="admin-grid-2">
                    <Field
                        label="Server identifier"
                        hint="ProcessedMachineIdentifier from Preferences.xml, or Settings › Plex Media Server in Tautulli."
                        readOnlyReason={idFromCli ? cliReason : null}>
                        <input
                            className="admin-input admin-input--mono"
                            value={draft.serverIdentifier || ''}
                            disabled={idFromCli}
                            onChange={e => update({ serverIdentifier: e.target.value })} />
                    </Field>
                    <Field
                        label="Or read it from Preferences.xml"
                        hint="Path inside the PlexSSO container. Used when the identifier is empty."
                        readOnlyReason={prefsFromCli ? cliReason : prefsLocked ? 'A path on the server, so it can only be changed in config.json.' : null}>
                        <input
                            className="admin-input"
                            placeholder="/config/Preferences.xml"
                            value={draft.plexPreferencesFile || ''}
                            disabled
                            readOnly />
                    </Field>
                </div>
                <div className="admin-mapping">
                    <h3>Role mapping</h3>
                    <table className="admin-table">
                        <thead>
                            <tr><th scope="col">Plex role</th><th scope="col">SSO access</th></tr>
                        </thead>
                        <tbody>
                            {roleMapping.map(([from, to]) => (
                                <tr key={from}><td>{from}</td><td><strong>{to}</strong></td></tr>
                            ))}
                        </tbody>
                    </table>
                </div>
            </Card>
            <section className="admin-card admin-card--future">
                <div className="admin-card__head">
                    <div>
                        <h2>Jellyfin</h2>
                        <p className="admin-hint">Sign in with a Jellyfin server account. Administrators would map to Owner, users to Friend.</p>
                    </div>
                    <span className="admin-pill">Coming later</span>
                </div>
            </section>
        </div>
    );
};

export default Providers;
