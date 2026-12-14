import React, { useState } from 'react';
import { Link, useLocation, useNavigate } from 'react-router-dom';
import { Lock, User } from 'lucide-react';
import { parseApiError } from '../api/errors';
import { getProfile, loginUser } from '../api/auth';
import { useAuth } from '../context/AuthContext';
import { formatWait, useCountdown } from '../hooks/useCountdown';
import { AuthLayout } from '../components/auth/AuthLayout';
import { Button } from '../components/ui/Button';
import { Field } from '../components/ui/Field';
import { Notice } from '../components/ui/Notice';

function safeFrom(state: unknown): string | null {
  if (!state || typeof state !== 'object') return null;
  const from = (state as { from?: unknown }).from;
  if (!from || typeof from !== 'object') return null;
  const pathname = (from as { pathname?: unknown }).pathname;
  const search = (from as { search?: unknown }).search;
  if (typeof pathname !== 'string' || !pathname.startsWith('/') || pathname.startsWith('//')) return null;
  return typeof search === 'string' && search.startsWith('?') ? `${pathname}${search}` : pathname;
}

export default function LoginPage() {
  const { login, logoutError, sessionExpired } = useAuth();
  const navigate = useNavigate();
  const location = useLocation();
  const [username, setUsername] = useState('');
  const [password, setPassword] = useState('');
  const [rememberMe, setRememberMe] = useState(true);
  const [error, setError] = useState<string | null>(null);
  const [loading, setLoading] = useState(false);
  const wait = useCountdown();

  const handleSubmit = async (event: React.FormEvent) => {
    event.preventDefault();
    setError(null);
    setLoading(true);
    try {
      const res = await loginUser({ username: username.trim(), password });
      const tokens = res.data;
      const profile = await getProfile(tokens.access);
      login(profile.data, tokens, rememberMe);
      navigate(safeFrom(location.state) ?? '/rooms', { replace: true });
    } catch (err) {
      const parsed = parseApiError(err, 'Sign-in failed. Check your username and password.');
      if (parsed.status === 429) wait.start(parsed.retryAfterSeconds ?? 60);
      setError(parsed.message);
    } finally {
      setLoading(false);
    }
  };

  return (
    <AuthLayout
      title="Welcome back"
      subtitle="Sign in to continue to your rooms."
      footer={
        <p>
          Don’t have an account? <Link to="/signup">Sign up</Link>
        </p>
      }
    >
      {sessionExpired ? (
        <Notice variant="error" title="Your session expired">
          Sign in again to continue.
        </Notice>
      ) : null}
      {logoutError ? (
        <Notice variant="info" title="Signed out">
          {logoutError}
        </Notice>
      ) : null}
      {error ? <Notice variant="error">{error}</Notice> : null}
      {wait.seconds > 0 ? (
        <Notice variant="info">Too many attempts. Try again in {formatWait(wait.seconds)}.</Notice>
      ) : null}

      <form className="cr-form" onSubmit={handleSubmit} noValidate>
        <Field
          label="Username"
          name="username"
          autoComplete="username"
          placeholder="ahmedraza"
          value={username}
          onChange={(event) => setUsername(event.target.value)}
          icon={<User size={17} aria-hidden="true" />}
          required
          autoFocus
        />
        <Field
          label="Password"
          name="password"
          type="password"
          passwordToggle
          autoComplete="current-password"
          placeholder="••••••••"
          value={password}
          onChange={(event) => setPassword(event.target.value)}
          icon={<Lock size={17} aria-hidden="true" />}
          required
        />
        <div className="cr-row-between">
          <label className="cr-checkbox-label">
            <input type="checkbox" checked={rememberMe} onChange={(event) => setRememberMe(event.target.checked)} />
            Remember me
          </label>
          <Link to="/forgot-password">Forgot password?</Link>
        </div>
        <Button type="submit" loading={loading} disabled={wait.seconds > 0}>
          {loading ? 'Signing in…' : wait.seconds > 0 ? `Try again in ${formatWait(wait.seconds)}` : 'Sign in'}
        </Button>
      </form>
    </AuthLayout>
  );
}
