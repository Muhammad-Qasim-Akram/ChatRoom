import React from 'react';
import { Moon, Sun } from 'lucide-react';
import '../../styles/auth.css';
import { Logo } from '../brand/Logo';
import { useTheme } from '../../theme/ThemeContext';

interface AuthLayoutProps {
  title: string;
  subtitle?: string;
  children: React.ReactNode;
  footer?: React.ReactNode;
}

function DemoBubbles() {
  return (
    <div className="cr-demo-chat" aria-hidden="true">
      <div className="cr-demo-bubble cr-demo-bubble--other">
        <span className="cr-demo-avatar cr-demo-avatar--a">M</span>
        <span className="cr-demo-lines">
          <span />
          <span />
        </span>
      </div>
      <div className="cr-demo-bubble cr-demo-bubble--own">
        <span className="cr-demo-avatar cr-demo-avatar--b">A</span>
        <span className="cr-demo-lines">
          <span />
        </span>
      </div>
      <div className="cr-demo-bubble cr-demo-bubble--other">
        <span className="cr-demo-avatar cr-demo-avatar--c">S</span>
        <span className="cr-demo-lines">
          <span />
          <span />
          <span />
        </span>
      </div>
    </div>
  );
}

export function AuthLayout({ title, subtitle, children, footer }: AuthLayoutProps) {
  const { resolvedTheme, toggleTheme } = useTheme();
  const dark = resolvedTheme === 'dark';

  return (
    <div className="cr-auth" data-theme={resolvedTheme}>
      <div className="cr-auth-shell">
        <aside className="cr-brand-panel">
          <div className="cr-brand-top">
            <Logo size={44} />
          </div>
          <div className="cr-brand-copy">
            <p className="cr-brand-eyebrow">ChatRoom</p>
            <h2>Good conversations start here.</h2>
            <p>
              Rooms for friends, teams, and communities — with secure sign-in,
              private links, and a calm place to catch up.
            </p>
            <DemoBubbles />
          </div>
          <p className="cr-brand-footnote">Secure by design · No public posts</p>
        </aside>

        <main className="cr-auth-main">
          <button
            type="button"
            className="cr-theme-toggle"
            onClick={toggleTheme}
            aria-label={dark ? 'Switch to light theme' : 'Switch to dark theme'}
            title={dark ? 'Switch to light theme' : 'Switch to dark theme'}
          >
            {dark ? <Sun size={18} aria-hidden="true" /> : <Moon size={18} aria-hidden="true" />}
          </button>
          <section className="cr-card" aria-labelledby="cr-auth-title">
            <div className="cr-card-header">
              <h1 id="cr-auth-title">{title}</h1>
              {subtitle ? <p>{subtitle}</p> : null}
            </div>
            {children}
            {footer ? <div className="cr-card-footer">{footer}</div> : null}
          </section>
        </main>
      </div>
    </div>
  );
}

export default AuthLayout;
