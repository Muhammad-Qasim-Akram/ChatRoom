import React from 'react';
import '../../styles/auth.css';
import { LogoMark } from '../brand/Logo';
import { useTheme } from '../../theme/ThemeContext';

export function SplashScreen() {
  const { resolvedTheme } = useTheme();
  return (
    <div className="cr-auth cr-splash" data-theme={resolvedTheme} role="status" aria-live="polite">
      <div className="cr-splash-card">
        <LogoMark size={72} title="ChatRoom" />
        <div className="cr-splash-word">ChatRoom</div>
        <div className="cr-splash-bars" aria-hidden="true">
          <span />
          <span />
          <span />
          <span />
          <span />
        </div>
        <p>Getting your rooms ready…</p>
      </div>
    </div>
  );
}

export default SplashScreen;
