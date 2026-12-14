import React, { useEffect, useRef, useState } from 'react';
import { Link, useLocation, useNavigate } from 'react-router-dom';
import { Check, Lock, User } from 'lucide-react';
import { parseApiError } from '../api/errors';
import { checkUsername, getProfile, signupComplete, signupValidate } from '../api/auth';
import { useAuth } from '../context/AuthContext';
import { parseUtc } from '../utils/time';
import type { LinkReason } from '../types';
import { AuthLayout } from '../components/auth/AuthLayout';
import { LinkProblem } from '../components/auth/LinkProblem';
import { PasswordStrength, passwordIssue } from '../components/auth/PasswordStrength';
import { Button } from '../components/ui/Button';
import { Field } from '../components/ui/Field';
import { Notice } from '../components/ui/Notice';

type Phase = 'checking' | 'invalid' | 'neterror' | 'ready' | 'emailTaken';
type UsernameState = 'idle' | 'checking' | 'available' | 'taken' | 'invalid';

const USERNAME_PATTERN = /^[a-z0-9_]{3,24}$/i;

function tokenFromHash(hash: string): string {
  return new URLSearchParams(hash.replace(/^#/, '')).get('token') ?? '';
}

export default function CompleteSignupPage() {
  const location = useLocation();
  const navigate = useNavigate();
  const { login } = useAuth();
  const [token] = useState(() => tokenFromHash(location.hash));
  const [phase, setPhase] = useState<Phase>(token ? 'checking' : 'invalid');
  const [reason, setReason] = useState<LinkReason>('invalid');
  const [maskedEmail, setMaskedEmail] = useState<string | null>(null);
  const [expiresAt, setExpiresAt] = useState<string | null>(null);
  const [attempt, setAttempt] = useState(0);
  const [username, setUsername] = useState('');
  const [usernameState, setUsernameState] = useState<UsernameState>('idle');
  const [password, setPassword] = useState('');
  const [confirmPassword, setConfirmPassword] = useState('');
  const [error, setError] = useState<string | null>(null);
  const [loading, setLoading] = useState(false);
  const usernameRequestRef = useRef(0);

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
    signupValidate(token)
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

  useEffect(() => {
    const cleanUsername = username.trim();
    if (phase !== 'ready') return;
    if (!cleanUsername) {
      setUsernameState('idle');
      return;
    }
    if (!USERNAME_PATTERN.test(cleanUsername)) {
      setUsernameState('invalid');
      return;
    }
    setUsernameState('checking');
    const requestId = ++usernameRequestRef.current;
    const timer = window.setTimeout(() => {
      checkUsername(cleanUsername)
        .then((res) => {
          if (usernameRequestRef.current === requestId) {
            setUsernameState(res.data.available ? 'available' : 'taken');
          }
        })
        .catch(() => {
          if (usernameRequestRef.current === requestId) setUsernameState('idle');
        });
    }, 450);
    return () => window.clearTimeout(timer);
  }, [phase, username]);

  const issue = passwordIssue(password, username);
  const expiresDate = parseUtc(expiresAt);
  const expiresInMinutes = expiresDate
    ? Math.max(1, Math.ceil((expiresDate.getTime() - Date.now()) / 60000))
    : null;

  const usernameHint =
    usernameState === 'checking' ? (
      'Checking username…'
    ) : usernameState === 'available' ? (
      <span className="cr-status-ok">
        <Check size={14} aria-hidden="true" /> Username is available.
      </span>
    ) : usernameState === 'taken' ? (
      <span className="cr-status-error">That username is taken.</span>
    ) : usernameState === 'invalid' ? (
      'Use 3–24 characters: letters, numbers, or underscores.'
    ) : (
      '3–24 characters: letters, numbers, or underscores.'
    );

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
    if (usernameState === 'taken') {
      setError('That username is taken. Choose another.');
      return;
    }
    setLoading(true);
    try {
      const res = await signupComplete({ token, username: username.trim(), password });
      const tokens = res.data;
      const profile = await getProfile(tokens.access);
      login(profile.data, tokens, true);
      navigate('/rooms', { replace: true });
    } catch (err) {
      const parsed = parseApiError(err, 'Could not create your account. Try again.');
      if (parsed.code === 'email_taken') {
        setPhase('emailTaken');
        return;
      }
      if (parsed.code === 'signup_link_invalid') {
        setReason(parsed.reason ?? 'invalid');
        setPhase('invalid');
        return;
      }
      if (parsed.code === 'username_taken') setUsernameState('taken');
      setError(parsed.message);
    } finally {
      setLoading(false);
    }
  };

  const title =
    phase === 'ready'
      ? 'Finish signing up'
      : phase === 'emailTaken'
        ? 'Account already exists'
        : phase === 'invalid'
          ? 'This link can’t be used'
          : phase === 'neterror'
            ? 'We couldn’t check your link'
            : 'Checking your link';

  const subtitle =
    phase === 'ready'
      ? maskedEmail
        ? `Creating your account for ${maskedEmail}.`
        : 'Choose a username and password to finish.'
      : phase === 'checking'
        ? 'Making sure this sign-up link is still valid.'
        : 'Request a new sign-up link to continue.';

  return (
    <AuthLayout
      title={title}
      subtitle={subtitle}
      footer={
        <p>
          Already have an account? <Link to="/login">Sign in</Link>
        </p>
      }
    >
      {phase === 'checking' ? (
        <>
          <Notice variant="info">Checking your sign-up link…</Notice>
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
          <LinkProblem reason={reason} kind="sign-up" />
          <div className="cr-inline-actions">
            <Link to="/signup">Request a new sign-up link</Link>
            <Link to="/login">Sign in</Link>
          </div>
        </>
      ) : null}

      {phase === 'emailTaken' ? (
        <>
          <Notice variant="error" title="This email already has an account">
            Try signing in instead, or request a password reset if you’ve forgotten your password.
          </Notice>
          <div className="cr-inline-actions">
            <Link to="/login">Sign in</Link>
            <Link to="/forgot-password">Reset password</Link>
          </div>
        </>
      ) : null}

      {phase === 'ready' ? (
        <>
          {error ? <Notice variant="error">{error}</Notice> : null}
          <form className="cr-form" onSubmit={handleSubmit} noValidate>
            <Field
              label="Username"
              name="username"
              autoComplete="username"
              placeholder="ahmedraza"
              value={username}
              onChange={(event) => setUsername(event.target.value)}
              icon={<User size={17} aria-hidden="true" />}
              hint={usernameHint}
              required
              autoFocus
            />
            <div>
              <Field
                label="Password"
                name="password"
                type="password"
                passwordToggle
                autoComplete="new-password"
                placeholder="••••••••"
                value={password}
                onChange={(event) => setPassword(event.target.value)}
                icon={<Lock size={17} aria-hidden="true" />}
                error={issue && password ? issue : null}
                required
              />
              <PasswordStrength password={password} />
            </div>
            <Field
              label="Confirm password"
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
            <Button
              type="submit"
              loading={loading}
              disabled={usernameState === 'checking' || usernameState === 'taken' || Boolean(issue)}
            >
              {loading ? 'Creating account…' : 'Create account'}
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
