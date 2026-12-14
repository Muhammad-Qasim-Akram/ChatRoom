import React from 'react';

export function LogoDefs() {
  return (
    <svg width="0" height="0" style={{ position: 'absolute' }} aria-hidden="true">
      <symbol id="lg" viewBox="0 0 40 40">
        <path
          d="M20 3C10.6 3 3 10 3 18.8c0 4.4 2 8.3 5.2 11L7 36.5l6.6-3.2c2 .7 4.2 1 6.4 1 9.4 0 17-7 17-15.8S29.4 3 20 3z"
          fill="#f28c4b"
        />
        <path d="M26 13a8.5 8.5 0 1 0 0 12" fill="none" stroke="#231f1e" strokeWidth="3.4" strokeLinecap="round" />
      </symbol>
    </svg>
  );
}

export function LogoMark({ className }: { className?: string }) {
  return (
    <svg className={className ?? 'lg'} viewBox="0 0 40 40" aria-hidden="true">
      <use href="#lg" />
    </svg>
  );
}

export function Wordmark() {
  return (
    <span className="wm">
      Chat<b>Room</b>
    </span>
  );
}
