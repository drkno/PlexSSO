import React from 'react';
import Ticket, { TicketFacts } from '../../common/components/ticket/Ticket';
import { sanitizeMessage } from '../../common/sanitize';
import { tierLabels } from '../../common/api';

const Chevron = ({ color = '#E5A00D' }) => (
    <svg className="ticket-button__chevron" viewBox="0 0 24 24" aria-hidden="true">
        <path d="M8 4l8 8-8 8" fill="none" stroke={color} strokeWidth="3.5" strokeLinecap="round" strokeLinejoin="round"></path>
    </svg>
);

export const SignInTicket = ({ target, waiting, authUrl, failed, remember, onRememberChange, onSignIn, onCancel }) => (
    <Ticket label="Sign in">
        <h1>Sign in to see the show</h1>
        <TicketFacts facts={[
            ['Now showing', target ? target.label : 'All services'],
            ['Entry by', 'Plex account']
        ]} />
        {failed && (
            <div className="ticket__alert" role="alert">
                Sign-in didn't complete. Check you have access to this server, then try again.
            </div>
        )}
        {waiting ? (
            <div>
                <div className="ticket__waiting" role="status">
                    <span className="spinner" aria-hidden="true"></span>
                    Waiting for the Plex pop-up…
                </div>
                <div className="ticket__actions">
                    {authUrl && (
                        <a className="ticket__link-button" href={authUrl} target="_blank" rel="noopener noreferrer">
                            Pop-up blocked? Open Plex sign-in
                        </a>
                    )}
                    <button type="button" className="ticket__link-button" onClick={onCancel}>Cancel</button>
                </div>
            </div>
        ) : (
            <button type="button" className="ticket-button ticket-button--wide" onClick={onSignIn} autoFocus>
                <Chevron />
                Sign in with Plex
            </button>
        )}
        <label className="ticket__remember">
            <input type="checkbox" checked={remember} onChange={e => onRememberChange(e.target.checked)} />
            Keep my ticket (remember me)
        </label>
    </Ticket>
);

const Holder = ({ user }) => (
    <div className="ticket__holder">
        {user?.thumbnail
            ? <img className="ticket__avatar" src={user.thumbnail} alt="" />
            : <span className="ticket__avatar" aria-hidden="true"></span>}
        <div>
            <span className="ticket__label">Ticket holder</span>
            <p><strong>{user?.displayName || user?.username || 'Signed in'}</strong></p>
        </div>
    </div>
);

export const SignedInTicket = ({ user, target, onSignOut }) => (
    <Ticket label="Signed in">
        <Holder user={user} />
        {target ? (
            <>
                <h1>Taking you to {target.label}…</h1>
                <div className="ticket__progress" role="progressbar" aria-label="Redirecting"><span></span></div>
                <a href={target.redirectPath}>Not moving? Continue to {target.label}</a>
            </>
        ) : (
            <>
                <h1>You're in</h1>
                <p>Open any of this server's services. Your access is re-checked with Plex every hour.</p>
            </>
        )}
        <TicketFacts facts={[
            ['Username', user?.username || '—'],
            ['Access', tierLabels[user?.tier] || '—']
        ]} />
        <div className="ticket__actions">
            {user?.isOwner && user?.adminPanelEnabled && <a className="ticket-button" href="/sso/admin">Admin</a>}
            <button type="button" className="ticket-button ticket-button--secondary" onClick={onSignOut}>Sign out</button>
        </div>
    </Ticket>
);

export const ConfirmSignOutTicket = ({ onSignOut }) => (
    <Ticket label="Sign out">
        <h1>Sign out?</h1>
        <p>You'll need to sign in again to use this server's services. Some may keep you signed in until you sign out of them too.</p>
        <div className="ticket__actions">
            <button type="button" className="ticket-button" onClick={onSignOut}>Sign out</button>
            <a className="ticket-button ticket-button--secondary" href="/">Stay signed in</a>
        </div>
    </Ticket>
);

export const SignOutFailedTicket = ({ onRetry }) => (
    <Ticket voided stamp="MISPRINT" label="Sign-out error">
        <h1>You may still be signed in</h1>
        <p>We couldn't finish signing you out. Check your connection, then try again.</p>
        <div className="ticket__actions">
            <button type="button" className="ticket-button" onClick={onRetry}>Try again</button>
        </div>
    </Ticket>
);

export const ConnectionFailedTicket = ({ onRetry }) => (
    <Ticket voided stamp="MISPRINT" label="Connection error">
        <h1>Couldn't reach the server</h1>
        <p>We couldn't finish loading this sign-in link. Check your connection, then try again.</p>
        <div className="ticket__actions">
            <button type="button" className="ticket-button" onClick={onRetry}>Try again</button>
        </div>
    </Ticket>
);

export const SignedOutTicket = () => (
    <Ticket label="Signed out">
        <h1>You're signed out</h1>
        <p>Thanks for coming. On a shared computer, close the browser too.</p>
        <div className="ticket__actions">
            <a className="ticket-button" href="/">Sign in again</a>
        </div>
    </Ticket>
);

export const NoAccessTicket = ({ user, onSignOut, onCheckAgain }) => (
    <Ticket voided stamp="NO SEAT" label="No access to this server">
        <h1>You're signed in, but not on this server</h1>
        <p>Your Plex account doesn't have access to this server yet. Ask the owner to share it with you, then check again.</p>
        <TicketFacts facts={[['Holder', user?.username || '—'], ['Access', 'None']]} />
        <div className="ticket__actions">
            <button type="button" className="ticket-button" onClick={onCheckAgain}>Check again</button>
            <button type="button" className="ticket-button ticket-button--secondary" onClick={onSignOut}>Sign out</button>
        </div>
    </Ticket>
);

/** The owner's block message. It is set by the server owner in config.json and may contain HTML. */
export const BlockedTicket = ({ message, target, user, onSignOut }) => (
    <Ticket voided stamp="NOT VALID" label="Access denied">
        <h1>{target ? `This ticket doesn't cover ${target.label}` : 'This ticket isn\'t valid here'}</h1>
        <div className="ticket__note">
            <span className="ticket__label">Note from the owner</span>
            <p dangerouslySetInnerHTML={{ __html: sanitizeMessage(message || 'Access Denied') }}></p>
        </div>
        <div className="ticket__actions">
            <button type="button" className="ticket-button" onClick={() => window.history.back()}>Go back</button>
            {onSignOut && <button type="button" className="ticket-button ticket-button--secondary" onClick={onSignOut}>Switch account</button>}
        </div>
        {user && <span className="ticket__label">Holder: {user.username} · {tierLabels[user.tier] || user.tier}</span>}
    </Ticket>
);

export const ErrorTicket = ({ onRetry }) => (
    <Ticket voided stamp="MISPRINT" label="Sign-in error">
        <h1>We couldn't verify your Plex account</h1>
        <p>Plex didn't confirm your access to this server. Signing out and back in usually fixes it. Still stuck? Tell the server owner.</p>
        <div className="ticket__actions">
            <button type="button" className="ticket-button" onClick={onRetry}>Sign out and retry</button>
        </div>
    </Ticket>
);

export const LoadingTicket = () => (
    <Ticket label="Loading">
        <div className="ticket__waiting" role="status">
            <span className="spinner" aria-hidden="true"></span>
            Checking your ticket…
        </div>
    </Ticket>
);
