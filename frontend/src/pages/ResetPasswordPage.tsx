import React, { useEffect, useState } from 'react';
import { Link, useLocation, useNavigate } from 'react-router-dom';
import { Lock } from 'lucide-react';
import { parseApiError } from '../api/errors';
import { resetPassword, resetPasswordValidate } from '../api/auth';
import { useAuth } from '../context/AuthContext';
import { parseUtc } from '../utils/time';
import type { LinkReason } from '../types';
import { AuthLayout } from '../components/auth/AuthLayout';
import { LinkProblem } from '../components/auth/LinkProblem';
import { PasswordStrength, passwordIssue } from '../components/auth/PasswordStrength';
import { Button } from '../components/ui/Button';
import { Field } from '../components/ui/Field';
import { Notice } from '../components/ui/Notice';

type Phase = 'checking' | 'invalid' | 'neterror' | 'ready' | 'done';

function tokenFromHash(hash: string): string {
  return new URLSearchParams(hash.replace(/^#/, '')).get('token') ?? '';
}

export default function ResetPasswordPage() {
  const location = useLocation();
  const navigate = useNavigate();
  const { clearSession } = useAuth();
  const [token] = useState(() => tokenFromHash(location.hash));
  const [phase, setPhase] = useState<Phase>(token ? 'checking' : 'invalid');
  const [reason, setReason] = useState<LinkReason>('invalid');
  const [maskedEmail, setMaskedEmail] = useState<string | null>(null);
  const [expiresAt, setExpiresAt] = useState<string | null>(null);
  const [attempt, setAttempt] = useState(0);
  const [password, setPassword] = useState('');
  const [confirmPassword, setConfirmPassword] = useState('');
  const [error, setError] = useState<string | null>(null);
  const [loading, setLoading] = useState(false);

  useEffect(() => {
    window.history.replaceState(window.history.state, '', `${location.pathname}${location.search}`);
  }, [location.pathname, location.search]);

  useEffect(() => {
    if (!token) {
      setPhase('invalid');
      setReason('invalid');
      return;
    }
    let cancelled = false;
    setPhase('checking');
    resetPasswordValidate(token)
      .then((res) => {
        if (cancelled) return;
        if (res.data.valid) {
          setMaskedEmail(res.data.masked_email);
          setExpiresAt(res.data.expires_at);
          setPhase('ready');
        } else {
          setReason(res.data.reason ?? 'invalid');
          setPhase('invalid');
        }
      })
      .catch(() => {
        if (!cancelled) setPhase('neterror');
      });
    return () => {
      cancelled = true;
    };
  }, [token, attempt]);

  const issue = passwordIssue(password);
  const expiresDate = parseUtc(expiresAt);
  const expiresInMinutes = expiresDate
    ? Math.max(1, Math.ceil((expiresDate.getTime() - Date.now()) / 60000))
    : null;

  const handleSubmit = async (event: React.FormEvent) => {
    event.preventDefault();
    setError(null);
    if (password !== confirmPassword) {
      setError('Passwords do not match.');
      return;
    }
    if (issue) {
      setError(issue);
      return;
    }
    setLoading(true);
    try {
      await resetPassword({ token, new_password: password });
      clearSession();
      setPhase('done');
    } catch (err) {
      const parsed = parseApiError(err, 'Could not reset your password. Try again.');
      if (parsed.code === 'token_invalid') {
        setReason(parsed.reason ?? 'invalid');
        setPhase('invalid');
        return;
      }
      setError(parsed.message);
    } finally {
      setLoading(false);
    }
  };

  const title =
    phase === 'done'
      ? 'Password updated'
      : phase === 'ready'
        ? 'Set a new password'
        : phase === 'invalid'
          ? 'This link can’t be used'
          : phase === 'neterror'
            ? 'We couldn’t check your link'
            : 'Checking your link';

  const subtitle =
    phase === 'ready'
      ? maskedEmail
        ? `For account ${maskedEmail}.`
        : 'Choose a new password for your account.'
      : phase === 'done'
        ? 'You’re signed out everywhere. Sign in with your new password.'
        : phase === 'checking'
          ? 'Making sure this reset link is still valid.'
          : 'Request a new reset link to continue.';

  return (
    <AuthLayout
      title={title}
      subtitle={subtitle}
      footer={
        <p>
          <Link to="/login">Back to sign in</Link>
        </p>
      }
    >
      {phase === 'checking' ? (
        <>
          <Notice variant="info">Checking your reset link…</Notice>
          <p className="cr-checking-note" role="status">
            This usually takes a moment.
          </p>
        </>
      ) : null}

      {phase === 'neterror' ? (
        <>
          <Notice variant="error" title="We couldn’t reach the server">
            Check your connection and try checking the link again.
          </Notice>
          <Button type="button" variant="ghost" onClick={() => setAttempt((value) => value + 1)}>
            Try again
          </Button>
        </>
      ) : null}

      {phase === 'invalid' ? (
        <>
          <LinkProblem reason={reason} kind="reset" />
          <div className="cr-inline-actions">
            <Link to="/forgot-password">Request a new reset link</Link>
            <Link to="/login">Sign in</Link>
          </div>
        </>
      ) : null}

      {phase === 'done' ? (
        <>
          <Notice variant="success" title="Your password has been reset">
            For security, all existing sessions were signed out. Sign in with your new password.
          </Notice>
          <Button type="button" onClick={() => navigate('/login', { replace: true })}>
            Sign in
          </Button>
        </>
      ) : null}

      {phase === 'ready' ? (
        <>
          {error ? <Notice variant="error">{error}</Notice> : null}
          <form className="cr-form" onSubmit={handleSubmit} noValidate>
            <div>
              <Field
                label="New password"
                name="newPassword"
                type="password"
                passwordToggle
                autoComplete="new-password"
                placeholder="••••••••"
                value={password}
                onChange={(event) => setPassword(event.target.value)}
                icon={<Lock size={17} aria-hidden="true" />}
                error={issue && password ? issue : null}
                required
                autoFocus
              />
              <PasswordStrength password={password} />
            </div>
            <Field
              label="Confirm new password"
              name="confirmPassword"
              type="password"
              passwordToggle
              autoComplete="new-password"
              placeholder="••••••••"
              value={confirmPassword}
              onChange={(event) => setConfirmPassword(event.target.value)}
              icon={<Lock size={17} aria-hidden="true" />}
              error={confirmPassword && password !== confirmPassword ? 'Passwords do not match.' : null}
              required
            />
            <Button type="submit" loading={loading} disabled={Boolean(issue)}>
              {loading ? 'Resetting…' : 'Reset password'}
            </Button>
          </form>
          {expiresInMinutes ? (
            <p className="cr-expire-note">This link expires in about {expiresInMinutes} minutes.</p>
          ) : null}
        </>
      ) : null}
    </AuthLayout>
  );
}
