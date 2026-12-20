import React, { useCallback, useEffect, useRef, useState } from 'react';
import { BrowserRouter, Navigate, Route, Routes, useLocation } from 'react-router-dom';
import { AuthProvider, useAuth } from './context/AuthContext';
import { ThemeProvider } from './theme/ThemeContext';
import { UserRealtimeProvider } from './context/UserRealtimeContext';
import { LogoDefs, LogoMark, Wordmark } from './proto/Brand';
import AuthScreen from './proto/AuthScreen';
import ChatRoomApp from './proto/ChatRoomApp';
import RevealOverlay from './proto/RevealOverlay';

function PrototypeSplash() {
  return (
    <div id="splash" role="status" aria-live="polite">
      <h2 className="brand d" style={{ fontSize: 28 }}>
        <LogoMark />
        <Wordmark />
      </h2>
      <div className="mk" aria-hidden="true">
        {[0, 1, 2, 3, 4].map((i) => (
          <i key={i} style={{ '--i': i } as React.CSSProperties} />
        ))}
      </div>
      <p>Getting your rooms ready…</p>
    </div>
  );
}

function tokenFromLocation(): string {
  try {
    const hash = window.location.hash.replace(/^#/, '');
    const fromHash = new URLSearchParams(hash).get('token');
    if (fromHash) return fromHash;
  } catch {
    // ignore
  }
  return '';
}

function CompleteScreen() {
  const location = useLocation();
  void location;
  return <AuthScreen mode="complete" token={tokenFromLocation()} />;
}

function ResetScreen() {
  const location = useLocation();
  void location;
  return <AuthScreen mode="reset" token={tokenFromLocation()} />;
}

type Phase = 'intro' | 'outro' | 'app';

function AppRoutes() {
  const { user, loading } = useAuth();
  const [phase, setPhase] = useState<Phase>('intro');
  const userIdRef = useRef<number | null>(null);

  const done = useCallback(() => {
    setPhase((p) => (p === 'intro' ? 'outro' : p));
  }, []);

  useEffect(() => {
    const id = user?.id ?? null;
    if (!id) {
      userIdRef.current = null;
      setPhase('intro');
      return;
    }
    if (userIdRef.current && userIdRef.current !== id) setPhase('intro');
    userIdRef.current = id;
  }, [user]);

  useEffect(() => {
    if (phase !== 'outro') return;
    const t = window.setTimeout(() => setPhase('app'), 420);
    return () => window.clearTimeout(t);
  }, [phase]);

  const showReveal = !!user && (phase === 'intro' || phase === 'outro');
  const entering = phase !== 'intro';

  return (
    <>
      <LogoDefs />
      {user ? (
        <Routes>
          <Route path="/complete-signup" element={<CompleteScreen />} />
          <Route path="/signup/complete" element={<CompleteScreen />} />
          <Route path="/reset-password" element={<ResetScreen />} />
          <Route path="/" element={<Navigate to="/rooms" replace />} />
          <Route path="/rooms" element={<ChatRoomApp entering={entering} />} />
          <Route path="/rooms/:slug" element={<ChatRoomApp entering={entering} />} />
          <Route path="*" element={<Navigate to="/rooms" replace />} />
        </Routes>
      ) : loading ? (
        <PrototypeSplash />
      ) : (
        <Routes>
          <Route path="/complete-signup" element={<CompleteScreen />} />
          <Route path="/signup/complete" element={<CompleteScreen />} />
          <Route path="/reset-password" element={<ResetScreen />} />
          <Route path="/login" element={<AuthScreen mode="login" token="" />} />
          <Route path="/signup" element={<AuthScreen mode="signup" token="" />} />
          <Route path="/register" element={<Navigate to="/signup" replace />} />
          <Route path="/forgot-password" element={<AuthScreen mode="forgot" token="" />} />
          <Route path="/" element={<Navigate to="/login" replace />} />
          <Route path="*" element={<Navigate to="/login" replace />} />
        </Routes>
      )}
      {showReveal ? <RevealOverlay onDone={done} leaving={phase === 'outro'} /> : null}
    </>
  );
}

export default function App() {
  return (
    <ThemeProvider>
      <AuthProvider>
        <BrowserRouter>
          <UserRealtimeProvider>
            <AppRoutes />
          </UserRealtimeProvider>
        </BrowserRouter>
      </AuthProvider>
    </ThemeProvider>
  );
}