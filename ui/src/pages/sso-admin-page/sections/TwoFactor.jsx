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
        <Card title="Exceptions" description="These people can sign in without two-factor authentication. Add their Plex username or, as usernames can change hands, uuid: and their account ID.">
            <TagInput
                label="Usernames exempt from two-factor"
                values={draft.twoFactorExempt || []}
                placeholder="Username or uuid:…"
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
