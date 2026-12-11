import React from 'react';
import { tierLabels } from '../../../common/api';
import { Card, newId, TagInput } from '../components';

const tiers = ['Owner', 'HomeUser', 'NormalUser', 'NoAccess'];

// Block: anyone with less access than the tier is blocked. Allow: anyone with more access than the tier is blocked.
const effects = [
    { value: 'Block', label: 'Block anyone below' },
    { value: 'Allow', label: 'Block anyone above' }
];

const newRule = () => ({
    id: newId(),
    path: '/',
    minimumAccessTier: 'HomeUser',
    controlType: 'Block',
    exempt: [],
    blockMessage: ''
});

const RuleEditor = ({ service, rule, onChange, onRemove }) => (
    <div className="admin-rule">
        <p className="admin-rule__sentence">
            <select
                aria-label="Effect"
                className="admin-inline admin-inline--amber"
                value={rule.controlType}
                onChange={e => onChange({ controlType: e.target.value })}>
                {effects.map(effect => <option key={effect.value} value={effect.value}>{effect.label}</option>)}
            </select>
            <select
                aria-label="Access tier"
                className="admin-inline admin-inline--amber"
                value={rule.minimumAccessTier}
                onChange={e => onChange({ minimumAccessTier: e.target.value })}>
                {tiers.map(tier => <option key={tier} value={tier}>{tierLabels[tier]}</option>)}
            </select>
            <span>from {service.name || 'this service'} at</span>
            <input
                aria-label="Path"
                className="admin-inline admin-inline--green admin-input--mono"
                value={rule.path}
                size={Math.max(4, rule.path.length + 1)}
                onChange={e => onChange({ path: e.target.value })} />
        </p>
        <div className="admin-rule__extra">
            <div className="admin-rule__exempt">
                <span className="admin-field__label">Except (reverses the decision for)</span>
                <TagInput
                    label="Exempt usernames"
                    values={rule.exempt}
                    placeholder="Add a Plex username"
                    onChange={exempt => onChange({ exempt })} />
            </div>
            <label className="admin-field">
                <span className="admin-field__label">Message when blocked (optional, basic HTML and links allowed)</span>
                <input
                    className="admin-input"
                    placeholder="Uses the default blocked message"
                    value={rule.blockMessage}
                    onChange={e => onChange({ blockMessage: e.target.value })} />
            </label>
        </div>
        <button type="button" className="admin-button admin-button--ghost admin-rule__remove" onClick={onRemove}>Remove rule</button>
    </div>
);

const AccessRules = ({ draft, update }) => {
    const setServices = services => update({ services });
    const changeService = (id, changes) => setServices(draft.services.map(s => s.id === id ? { ...s, ...changes } : s));
    const changeRule = (service, ruleId, changes) => changeService(service.id, {
        rules: service.rules.map(rule => rule.id === ruleId ? { ...rule, ...changes } : rule)
    });

    return (
        <div className="admin-stack">
            <p className="admin-text">
                Rules apply to the service named in the <code className="admin-code">X-PlexSSO-For</code> header your
                reverse proxy sends, and match the start of the path. The first rule that blocks someone wins.
            </p>
            {draft.services.length === 0 && (
                <Card>
                    <p className="admin-text">No rules yet, so everyone shared on your server can reach every service.</p>
                </Card>
            )}
            {draft.services.map(service => (
                <Card
                    key={service.id}
                    actions={(
                        <>
                            <button
                                type="button"
                                className="admin-button"
                                onClick={() => changeService(service.id, { rules: [...service.rules, newRule()] })}>
                                Add rule
                            </button>
                            <button
                                type="button"
                                className="admin-button admin-button--ghost"
                                onClick={() => setServices(draft.services.filter(s => s.id !== service.id))}>
                                Remove service
                            </button>
                        </>
                    )}
                    title={(
                        <input
                            aria-label="Service name"
                            className="admin-service-name"
                            placeholder="service name"
                            value={service.name}
                            onChange={e => changeService(service.id, { name: e.target.value })} />
                    )}>
                    {service.rules.length === 0 && <p className="admin-hint">No rules: everyone with server access gets in.</p>}
                    {service.rules.map(rule => (
                        <RuleEditor
                            key={rule.id}
                            service={service}
                            rule={rule}
                            onChange={changes => changeRule(service, rule.id, changes)}
                            onRemove={() => changeService(service.id, { rules: service.rules.filter(r => r.id !== rule.id) })} />
                    ))}
                </Card>
            ))}
            <button
                type="button"
                className="admin-button admin-button--primary admin-button--start"
                onClick={() => setServices([...draft.services, { id: newId(), name: '', rules: [newRule()] }])}>
                Add service
            </button>
        </div>
    );
};

export default AccessRules;
