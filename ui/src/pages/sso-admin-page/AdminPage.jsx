import React, { Suspense, useCallback, useEffect, useMemo, useState } from 'react';
import { adminApi } from '../../common/api';
import { pluginAdminSections } from '../../common/pluginUi';
import PlexOAuth from '../../common/PlexOAuth';
import Background from '../../img/background.jpg';
import { newId, Notice, SaveBar } from './components';
import General from './sections/General';
import Providers from './sections/Providers';
import AccessRules from './sections/AccessRules';
import TwoFactor from './sections/TwoFactor';
import Integrations from './sections/Integrations';
import Plugins from './sections/Plugins';
import './AdminPage.css';

const sections = [
    { id: 'general', label: 'General', description: 'Domain, messages and where config lives.', Component: General },
    { id: 'providers', label: 'Identity providers', description: 'Where people sign in, and how their roles map to access.', Component: Providers },
    { id: 'rules', label: 'Access rules', description: 'Everyone shared on your server gets every service, unless a rule says otherwise.', Component: AccessRules },
    { id: 'two-factor', label: 'Two-factor', description: 'Require two-step verification on people\'s Plex accounts.', Component: TwoFactor },
    { id: 'integrations', label: 'Integrations', description: 'Sign people into these apps with their own account when they arrive from SSO.', Component: Integrations },
    ...pluginAdminSections,
    { id: 'plugins', label: 'Plugins', description: 'Plugins found in the plugin directory.', Component: Plugins }
];

// The API's shape <-> an editable draft where services and rules are ordered lists with stable keys
const toDraft = config => ({
    ...config,
    services: Object.entries(config.accessControls || {}).map(([name, rules]) => ({
        id: newId(),
        name,
        rules: rules.map(rule => ({
            id: newId(),
            path: rule.path || '/',
            minimumAccessTier: rule.minimumAccessTier || 'NormalUser',
            controlType: rule.controlType || 'Block',
            exempt: rule.exempt || [],
            blockMessage: rule.blockMessage || ''
        }))
    }))
});

const fromDraft = draft => {
    const { services, setOnCommandLine, editableOnlyInConfigFile, configFile, ...rest } = draft;
    return {
        ...rest,
        accessControls: Object.fromEntries(services.map(service => [
            service.name.trim(),
            service.rules.map(({ id, ...rule }) => ({ ...rule, blockMessage: rule.blockMessage || null }))
        ]))
    };
};

const validate = draft => {
    const names = draft.services.map(service => service.name.trim());
    if (names.some(name => !name)) {
        return 'Every service in Access rules needs a name.';
    }
    // The server ignores case when matching service names
    if (new Set(names.map(name => name.toLowerCase())).size !== names.length) {
        return 'Each service in Access rules can only be listed once.';
    }
    if (draft.services.some(service => service.rules.some(rule => !rule.path.trim().startsWith('/')))) {
        return 'Every rule path in Access rules must start with /.';
    }
    if (!draft.cookieDomain?.trim() && !draft.setOnCommandLine.includes('cookieDomain')) {
        return 'Cookie domain is required.';
    }
    return null;
};

export const adminErrorMessage = ({ status, data }) => {
    if (status === 404) {
        return 'The admin panel is turned off. Set "adminPanelEnabled": true in config.json and restart to use it.';
    }
    if (status === 403 && data?.error === 'twoFactorRequired') {
        return 'Turn on two-factor authentication for your Plex account to use the admin panel, then reload this page.';
    }
    if (status === 403 && data?.error === 'twoFactorUnavailable') {
        return 'Plex couldn\'t confirm two-factor authentication on your account right now. Try again shortly.';
    }
    if (status === 403 && data?.error === 'signInAgain') {
        return 'Sign out and in again at this address to use the admin panel.';
    }
    if (status === 403) {
        return 'Only the server owner can use the admin panel.';
    }
    return 'The configuration couldn\'t be loaded.';
};

const restartLabels = {
    cookieDomain: 'the cookie domain',
    disabledPlugins: 'plugin changes'
};

const AdminPage = ({ user }) => {
    const [active, setActive] = useState(() => {
        const hash = window.location.hash.slice(1);
        return sections.some(section => section.id === hash) ? hash : 'general';
    });
    const [saved, setSaved] = useState(null);
    const [draft, setDraft] = useState(null);
    const [plugins, setPlugins] = useState([]);
    const [loadError, setLoadError] = useState(null);
    const [saving, setSaving] = useState(false);
    const [saveError, setSaveError] = useState(null);
    const [restartFor, setRestartFor] = useState([]);
    const [justSaved, setJustSaved] = useState(false);

    const load = useCallback(async () => {
        const [config, pluginList] = await Promise.all([adminApi.getConfig(), adminApi.getPlugins()]);
        if (!config.ok) {
            setLoadError(adminErrorMessage(config));
            return;
        }
        const fresh = toDraft(config.data);
        setSaved(fresh);
        setDraft(fresh);
        setPlugins(pluginList.ok ? pluginList.data : []);
    }, []);

    useEffect(() => { load(); }, [load]);

    useEffect(() => {
        const onHash = () => {
            const hash = window.location.hash.slice(1);
            if (sections.some(section => section.id === hash)) {
                setActive(hash);
            }
        };
        window.addEventListener('hashchange', onHash);
        return () => window.removeEventListener('hashchange', onHash);
    }, []);

    const dirty = useMemo(
        () => !!draft && JSON.stringify(fromDraft(draft)) !== JSON.stringify(fromDraft(saved)),
        [draft, saved]);

    useEffect(() => {
        if (!dirty) {
            return undefined;
        }
        const warn = e => { e.preventDefault(); };
        window.addEventListener('beforeunload', warn);
        return () => window.removeEventListener('beforeunload', warn);
    }, [dirty]);

    const update = changes => setDraft(current => ({ ...current, ...changes }));

    const save = async () => {
        const error = validate(draft);
        if (error) {
            setSaveError(error);
            return;
        }
        setSaving(true);
        setSaveError(null);
        const result = await adminApi.saveConfig(fromDraft(draft));
        setSaving(false);
        if (!result.ok) {
            setSaveError(result.data?.error || 'Saving failed. Check the values and try again.');
            return;
        }
        setRestartFor(current => [...new Set([...current, ...(result.data?.restartRequiredFor || [])])]);
        setSaved(draft);
        setJustSaved(true);
    };

    const signOut = async () => {
        try {
            await PlexOAuth.logout();
            window.location = '/';
        } catch {
            // It can explain and retry
            window.location = '/sso/logout';
        }
    };

    const section = sections.find(s => s.id === active);
    const SectionComponent = section.Component;

    return (
        <div className="admin">
            <header className="admin-header">
                <img className="admin-header__wall" src={Background} alt="" />
                <div className="admin-header__inner">
                    <div className="admin-header__bar">
                        <img src="/favicon.ico" width="32" height="32" alt="" />
                        <span className="admin-header__title">{window.location.hostname} admin</span>
                        <span className="admin-header__user">{user.displayName || user.username} · Owner</span>
                        <a className="admin-header__link" href="/">Exit</a>
                        <button type="button" className="admin-header__link" onClick={signOut}>Sign out</button>
                    </div>
                    <div>
                        <h1>{section.label}</h1>
                        <p>{section.description}</p>
                    </div>
                    <nav aria-label="Admin sections" className="admin-tabs">
                        {sections.map(s => (
                            <a
                                key={s.id}
                                href={`#${s.id}`}
                                className={`admin-tab${s.id === active ? ' admin-tab--active' : ''}`}
                                aria-current={s.id === active ? 'page' : undefined}>
                                {s.label}
                            </a>
                        ))}
                    </nav>
                </div>
            </header>

            <main className="admin-main">
                {loadError && <Notice kind="error">{loadError}</Notice>}
                {restartFor.length > 0 && (
                    <Notice kind="warn">
                        Saved. Restart PlexSSO for {restartFor.map(key => restartLabels[key] || key).join(' and ')} to take effect.
                    </Notice>
                )}
                {justSaved && !dirty && restartFor.length === 0 && <Notice>Saved. Changes are live now.</Notice>}
                {saveError && <Notice kind="error">{saveError}</Notice>}
                {!draft && !loadError && <p className="admin-hint">Loading…</p>}
                {draft && (
                    <Suspense fallback={<p className="admin-hint">Loading…</p>}>
                        <SectionComponent draft={draft} update={update} plugins={plugins} />
                    </Suspense>
                )}
            </main>

            <SaveBar dirty={dirty} saving={saving} onSave={save} onDiscard={() => { setDraft(saved); setSaveError(null); }} />

        </div>
    );
};

export default AdminPage;
