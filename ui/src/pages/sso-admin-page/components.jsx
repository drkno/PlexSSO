import React, { useState } from 'react';

let nextId = 1;
/** A key for list items that only exists in the browser, so rows keep their identity while being edited. */
export const newId = () => `row-${nextId++}`;

export const Card = ({ title, description, actions, children }) => (
    <section className="admin-card">
        {(title || actions) && (
            <div className="admin-card__head">
                <div>
                    {title && <h2>{title}</h2>}
                    {description && <p className="admin-hint">{description}</p>}
                </div>
                {actions && <div className="admin-card__actions">{actions}</div>}
            </div>
        )}
        {children}
    </section>
);

export const Field = ({ label, hint, readOnlyReason, children }) => (
    <label className="admin-field">
        <span className="admin-field__label">{label}</span>
        {children}
        {readOnlyReason && <span className="admin-hint admin-hint--warn">{readOnlyReason}</span>}
        {hint && <span className="admin-hint">{hint}</span>}
    </label>
);

export const Toggle = ({ label, hint, checked, onChange, disabled }) => (
    <label className="admin-toggle">
        <span className="admin-toggle__text">
            <span className="admin-toggle__label">{label}</span>
            {hint && <span className="admin-hint">{hint}</span>}
        </span>
        <input type="checkbox" checked={!!checked} disabled={disabled} onChange={e => onChange(e.target.checked)} />
    </label>
);

/** A list of short values (usernames, URLs) edited as removable chips. */
export const TagInput = ({ label, values, onChange, placeholder, mono = false }) => {
    const [text, setText] = useState('');
    const add = () => {
        const value = text.trim();
        if (value && !values.includes(value)) {
            onChange([...values, value]);
        }
        setText('');
    };
    return (
        <div className="admin-tags" role="group" aria-label={label}>
            {values.map(value => (
                <span key={value} className={`admin-tag${mono ? ' admin-tag--mono' : ''}`}>
                    {value}
                    <button type="button" aria-label={`Remove ${value}`} onClick={() => onChange(values.filter(v => v !== value))}>×</button>
                </span>
            ))}
            <input
                aria-label={label}
                value={text}
                placeholder={placeholder}
                onChange={e => setText(e.target.value)}
                onBlur={add}
                onKeyDown={e => {
                    if (e.key === 'Enter' || e.key === ',') {
                        e.preventDefault();
                        add();
                    }
                }} />
        </div>
    );
};

export const Notice = ({ kind = 'info', children }) => (
    <div className={`admin-notice admin-notice--${kind}`} role={kind === 'error' ? 'alert' : 'status'}>{children}</div>
);

export const SaveBar = ({ dirty, saving, onSave, onDiscard, label = 'Unsaved changes' }) => {
    if (!dirty && !saving) {
        return null;
    }
    return (
        <div className="admin-savebar" role="status">
            <span>{saving ? 'Saving…' : label}</span>
            <button type="button" className="admin-button admin-button--ghost" onClick={onDiscard} disabled={saving}>Discard</button>
            <button type="button" className="admin-button admin-button--primary" onClick={onSave} disabled={saving}>Save changes</button>
        </div>
    );
};
