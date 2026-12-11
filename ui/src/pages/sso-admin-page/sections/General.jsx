import React from 'react';
import Background from '../../../img/background.jpg';
import { MarvinFigure } from '../../../common/components/ticket/Ticket';
import { Card, Field } from '../components';
import { sanitizeMessage } from '../../../common/sanitize';

const cliReason = 'Set on the command line, which overrides this on every start.';

const General = ({ draft, update }) => {
    const cookieFromCli = draft.setOnCommandLine.includes('cookieDomain');
    return (
        <div className="admin-columns">
            <div className="admin-stack admin-columns__main">
                <Card title="Cookies">
                    <Field
                        label="Cookie domain"
                        hint="Every service under this domain shares the sign-in. Start it with a dot to include subdomains. Takes effect after a restart."
                        readOnlyReason={cookieFromCli ? cliReason : null}>
                        <input
                            className="admin-input"
                            value={draft.cookieDomain || ''}
                            disabled={cookieFromCli}
                            onChange={e => update({ cookieDomain: e.target.value })} />
                    </Field>
                </Card>
                <Card title="Messages">
                    <Field
                        label="Default blocked message"
                        hint="Shown when someone is blocked and no rule supplies its own message. Basic HTML (bold, italics, lists, http/https links) is allowed; anything else is removed.">
                        <textarea
                            className="admin-input"
                            rows="3"
                            value={draft.defaultAccessDeniedMessage || ''}
                            onChange={e => update({ defaultAccessDeniedMessage: e.target.value })} />
                    </Field>
                </Card>
                <Card title="Storage">
                    <p className="admin-text">
                        Settings save to <code className="admin-code">{draft.configDirectory}/config.json</code>.
                        Plugin settings live next to it, one file per plugin.
                    </p>
                </Card>
            </div>
            <aside className="admin-columns__side" aria-label="Preview">
                <span className="admin-eyebrow">Live preview · blocked page</span>
                <div className="admin-preview">
                    <img className="admin-preview__wall" src={Background} alt="" />
                    <div className="admin-preview__ticket">
                        <MarvinFigure grey className="admin-preview__marvin" />
                        <div>
                            <span className="admin-preview__title">This ticket isn't valid here</span>
                            {/* The owner's own message, previewed the way the blocked page renders it */}
                            <span className="admin-preview__message" dangerouslySetInnerHTML={{ __html: sanitizeMessage(draft.defaultAccessDeniedMessage || 'Access Denied') }}></span>
                        </div>
                    </div>
                </div>
            </aside>
        </div>
    );
};

export default General;
