import React from 'react';
import { Card, Field, TagInput, Toggle } from '../components';

const TwoFactor = ({ draft, update }) => (
    <div className="admin-stack">
        <Card>
            <Toggle
                label="Require two-factor authentication"
                hint="People without two-step verification on their Plex account can't sign in. Checked again hourly, so turning it off later signs them out."
                checked={draft.requireTwoFactorAuthentication}
                onChange={requireTwoFactorAuthentication => update({ requireTwoFactorAuthentication })} />
        </Card>
        <Card title="Exceptions" description="These Plex usernames can sign in without two-factor authentication.">
            <TagInput
                label="Usernames exempt from two-factor"
                values={draft.twoFactorExempt || []}
                placeholder="Add a Plex username"
                onChange={twoFactorExempt => update({ twoFactorExempt })} />
        </Card>
        <Card title="Message">
            <Field label="Shown to people who need to turn it on">
                <textarea
                    className="admin-input"
                    rows="3"
                    value={draft.twoFactorRequiredMessage || ''}
                    onChange={e => update({ twoFactorRequiredMessage: e.target.value })} />
            </Field>
        </Card>
    </div>
);

export default TwoFactor;
