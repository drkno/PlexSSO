import React from 'react';
import Background from '../../../img/background.jpg';
import Marvin from '../../../img/marvin.png';
import MarvinLarge from '../../../../raw/marvin.png';
import './Ticket.css';

/** The poster wall with today's -10° dark band across it. */
export const PosterBackdrop = ({ muted = false, children }) => (
    <div className={`poster-backdrop${muted ? ' poster-backdrop--muted' : ''}`}>
        <img className="poster-backdrop__wall" src={Background} alt="" />
        <div className="poster-backdrop__band" aria-hidden="true"></div>
        <div className="poster-backdrop__content">{children}</div>
    </div>
);

export const MarvinFigure = ({ className = '', grey = false }) => (
    <img
        className={`marvin${grey ? ' marvin--grey' : ''} ${className}`}
        src={Marvin}
        srcSet={`${Marvin} 1x, ${MarvinLarge} 3x`}
        width="58"
        height="100"
        alt="" />
);

/**
 * A cinema ticket: an "ADMIT ONE" stub with Marvin, and a paper body for the content.
 * A voided ticket (access refused) is tilted, greyed and stamped.
 */
const Ticket = ({ voided = false, stamp, children, label }) => (
    <main className={`ticket${voided ? ' ticket--void' : ''}`} aria-label={label}>
        <div className="ticket__stub" aria-hidden="true">
            <span className="ticket__admit">ADMIT</span>
            <MarvinFigure grey={voided} />
            <span className="ticket__admit ticket__one">ONE</span>
        </div>
        <div className="ticket__body">
            {stamp && <div className="ticket__stamp" aria-hidden="true">{stamp}</div>}
            <span className="ticket__venue">{window.location.hostname}</span>
            {children}
        </div>
    </main>
);

export const TicketFacts = ({ facts }) => (
    <dl className="ticket__facts">
        {facts.map(([term, value]) => (
            <div key={term}>
                <dt>{term}</dt>
                <dd>{value}</dd>
            </div>
        ))}
    </dl>
);

export default Ticket;
