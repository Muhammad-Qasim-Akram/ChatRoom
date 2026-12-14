import React, { useCallback, useEffect, useRef, useState } from 'react';
import { useNavigate } from 'react-router-dom';
import { parseApiError } from '../api/errors';
import {
  forgotPassword,
  getProfile,
  loginUser,
  resetPassword,
  resetPasswordValidate,
  signupComplete,
  signupStart,
  signupValidate,
  checkUsername,
} from '../api/auth';
import { useAuth } from '../context/AuthContext';
import { useTheme } from '../theme/ThemeContext';
import { useCountdown } from '../hooks/useCountdown';
import { LogoMark, Wordmark } from './Brand';

type View = 'login' | 'reg' | 'check' | 'complete' | 'forgot' | 'sent' | 'reset' | 'linkinvalid';
type Mode = 'login' | 'signup' | 'forgot' | 'complete' | 'reset';

const emailOk = (v: string) => (/^\S+@\S+\.\S+$/.test(v) ? '' : 'Enter an email like name@example.com.');

interface AuthScreenProps {
  mode: Mode;
  token: string;
}

export default function AuthScreen({ mode, token }: AuthScreenProps) {
  const navigate = useNavigate();
  const { login, clearSession, logoutError, sessionExpired } = useAuth();
  const { toggleTheme } = useTheme();
  const formRef = useRef<HTMLFormElement | null>(null);
  const toastTimer = useRef<number | undefined>(undefined);
  const sentRef = useRef<Record<string, number>>({});
  const noticedRef = useRef(false);

  const [view, setView] = useState<View>(() =>
    mode === 'complete' ? 'complete' : mode === 'reset' ? 'reset' : mode === 'signup' ? 'reg' : mode === 'forgot' ? 'forgot' : 'login'
  );
  const [vals, setVals] = useState<Record<string, string>>({});
  const [errors, setErrors] = useState<Record<string, string>>({});
  const [shown, setShown] = useState<Record<string, boolean>>({});
  const [busy, setBusy] = useState(false);
  const [pendE, setPendE] = useState('');
  const [masked, setMasked] = useState('');
  const [linkKind, setLinkKind] = useState<'sign-up' | 'reset'>(mode === 'reset' ? 'reset' : 'sign-up');
  const [toastText, setToastText] = useState('');
  const [toastOn, setToastOn] = useState(false);
  const wait = useCountdown();

  const toast = useCallback((text: string) => {
    setToastText(text);
    setToastOn(true);
    window.clearTimeout(toastTimer.current);
    toastTimer.current = window.setTimeout(() => setToastOn(false), 1900);
  }, []);

  useEffect(() => {
    if (noticedRef.current) return;
    noticedRef.current = true;
    if (sessionExpired) toast('Your session expired. Sign in again.');
    else if (logoutError) toast(logoutError);
  }, [sessionExpired, logoutError, toast]);

  useEffect(() => {
    formRef.current?.querySelector('input')?.focus();
  }, [view]);

  const validators: Record<string, (v: string) => string> = {
    lE: (v) => (v.includes('@') ? emailOk(v) : v.trim().length >= 3 ? '' : 'Enter your email or username.'),
    lP: (v) => (v ? '' : 'Enter your password.'),
    rE: emailOk,
    fE: emailOk,
    cU: (v) => (/^[a-z0-9_]{3,24}$/i.test(v) ? '' : 'Use 3 to 24 letters, numbers or underscores.'),
    cP: (v) => (v.length >= 8 ? '' : 'Use at least 8 characters.'),
    cC: (v) => (v === (vals.cP || '') ? '' : 'Passwords do not match.'),
    nP: (v) => (v.length >= 8 ? '' : 'Use at least 8 characters.'),
    nC: (v) => (v === (vals.nP || '') ? '' : 'Passwords do not match.'),
  };

  const chk = useCallback(
    (id: string, value?: string): boolean => {
      const validate = validators[id];
      if (!validate) return true;
      const message = validate(value ?? vals[id] ?? '');
      setErrors((prev) => ({ ...prev, [id]: message }));
      return !message;
    },
    [vals]
  );

  const setErr = (id: string, message: string) => setErrors((prev) => ({ ...prev, [id]: message }));

  useEffect(() => {
    if (mode !== 'complete' && mode !== 'reset') return;
    if (!token) {
      setLinkKind(mode === 'reset' ? 'reset' : 'sign-up');
      setView('linkinvalid');
      return;
    }
    let cancelled = false;
    const validate = mode === 'complete' ? signupValidate : resetPasswordValidate;
    validate(token)
      .then((res) => {
        if (cancelled) return;
        if (res.data.valid) {
          setMasked(res.data.masked_email ?? '');
        } else {
          setLinkKind(mode === 'reset' ? 'reset' : 'sign-up');
          setView('linkinvalid');
        }
      })
      .catch(() => {
        if (!cancelled) toast('Could not check your link. Check your connection and try again.');
      });
    return () => {
      cancelled = true;
    };
  }, [mode, token, toast]);

  const fld = (id: string, label: string, type: string, autoComplete: string) => (
    <div className="f">
      <label htmlFor={id}>{label}</label>
      {type === 'password' ? (
        <div className="pw">
          <input
            id={id}
            type={shown[id] ? 'text' : 'password'}
            autoComplete={autoComplete}
            value={vals[id] ?? ''}
            aria-invalid={errors[id] ? true : undefined}
            onChange={(e) => {
              setVals((prev) => ({ ...prev, [id]: e.target.value }));
              setErr(id, '');
            }}
            onBlur={(e) => {
              if (e.target.value) void chk(id, e.target.value);
            }}
          />
          <button
            type="button"
            onClick={() => setShown((prev) => ({ ...prev, [id]: !prev[id] }))}
          >
            {shown[id] ? 'Hide' : 'Show'}
          </button>
        </div>
      ) : (
        <input
          id={id}
          type={type}
          autoComplete={autoComplete}
          value={vals[id] ?? ''}
          aria-invalid={errors[id] ? true : undefined}
          onChange={(e) => {
            setVals((prev) => ({ ...prev, [id]: e.target.value }));
            setErr(id, '');
          }}
          onBlur={(e) => {
            if (e.target.value) void chk(id, e.target.value);
            if (id === 'cU' && /^[a-z0-9_]{3,24}$/i.test(e.target.value.trim())) {
              checkUsername(e.target.value.trim())
                .then((res) => {
                  if (!res.data.available) setErr('cU', 'That username is taken.');
                })
                .catch(() => undefined);
            }
          }}
        />
      )}
      <div className="er" id={`${id}-e`} role="alert">
        {errors[id] ?? ''}
      </div>
    </div>
  );

  const sw = (text: string, target: View, label: string) => (
    <p className="mu" style={{ marginTop: 16 }}>
      {text}{' '}
      <button type="button" className="lk" onClick={() => setView(target)}>
        {label}
      </button>
    </p>
  );

  const submitButton = (label: string) => (
    <button type="submit" className={`btn${busy ? ' ld' : ''}`} disabled={busy}>
      {label}
    </button>
  );

  const resendSignup = async () => {
    const email = pendE.trim().toLowerCase();
    sentRef.current[email] = (sentRef.current[email] || 0) + 1;
    if (sentRef.current[email] > 4) {
      toast('You have used all 4 links for today');
      return;
    }
    try {
      await signupStart(email);
      toast(`New link sent. ${4 - sentRef.current[email]} left today`);
      wait.start(30);
    } catch (err) {
      const parsed = parseApiError(err, 'Could not send a new link. Try again.');
      if (parsed.status === 429) wait.start(parsed.retryAfterSeconds ?? 30);
      toast(parsed.message);
    }
  };

  const onSubmit = async (e: React.FormEvent) => {
    e.preventDefault();
    const ids = view === 'complete' ? ['cU', 'cP', 'cC'] : view === 'reset' ? ['nP', 'nC'] : view === 'login' ? ['lE', 'lP'] : view === 'reg' ? ['rE'] : view === 'forgot' ? ['fE'] : [];
    let firstBad = '';
    for (const id of ids) {
      if (!chk(id) && !firstBad) firstBad = id;
    }
    if (firstBad) {
      document.getElementById(firstBad)?.focus();
      return;
    }
    setBusy(true);
    try {
      if (view === 'login') {
        const res = await loginUser({ username: (vals.lE ?? '').trim(), password: vals.lP ?? '' });
        const profile = await getProfile(res.data.access);
        login(profile.data, res.data, true);
        navigate('/rooms', { replace: true });
      } else if (view === 'reg') {
        const email = (vals.rE ?? '').trim().toLowerCase();
        try {
          await signupStart(email);
        } catch (err) {
          const parsed = parseApiError(err, 'Could not send the sign-up link. Try again.');
          setErr('rE', parsed.message);
          document.getElementById('rE')?.focus();
          return;
        }
        sentRef.current[email] = (sentRef.current[email] || 0) + 1;
        if (sentRef.current[email] > 4) {
          setErr('rE', 'You have used all 4 links for today. Try again tomorrow.');
          return;
        }
        setPendE(email);
        setView('check');
        wait.start(30);
      } else if (view === 'complete') {
        try {
          const res = await signupComplete({
            token,
            username: (vals.cU ?? '').trim(),
            password: vals.cP ?? '',
          });
          const profile = await getProfile(res.data.access);
          login(profile.data, res.data, true);
          navigate('/rooms', { replace: true });
        } catch (err) {
          const parsed = parseApiError(err, 'Could not create your account. Try again.');
          if (parsed.code === 'signup_link_invalid') {
            setLinkKind('sign-up');
            setView('linkinvalid');
          } else if (parsed.code === 'username_taken') {
            setErr('cU', 'That username is taken.');
          } else if (parsed.code === 'email_taken') {
            setErr('cU', parsed.message);
          } else {
            setErr('cP', parsed.message);
          }
        }
      } else if (view === 'reset') {
        try {
          await resetPassword({ token, new_password: vals.nP ?? '' });
          clearSession();
          setView('login');
          toast('Password updated. Sign in with your new password.');
        } catch (err) {
          const parsed = parseApiError(err, 'Could not reset your password. Try again.');
          if (parsed.code === 'token_invalid') {
            setLinkKind('reset');
            setView('linkinvalid');
          } else {
            setErr('nP', parsed.message);
          }
        }
      } else if (view === 'forgot') {
        const email = (vals.fE ?? '').trim();
        await forgotPassword(email).catch((err: unknown) => {
          const parsed = parseApiError(err, 'Could not process your request. Try again.');
          if (parsed.status === 429) toast(parsed.message);
        });
        setPendE(email);
        setView('sent');
      }
    } catch (err) {
      const parsed = parseApiError(err, 'Something went wrong. Try again.');
      if (view === 'login') setErr('lP', parsed.message);
      else toast(parsed.message);
    } finally {
      setBusy(false);
    }
  };

  const body = () => {
    switch (view) {
      case 'login':
        return (
          <>
            <h2>Welcome back</h2>
            <p className="mu">Pick up where the conversation left off.</p>
            {fld('lE', 'Email', 'email', 'email')}
            {fld('lP', 'Password', 'password', 'current-password')}
            <button type="button" className="lk" onClick={() => setView('forgot')}>
              Forgot password?
            </button>
            {submitButton('Sign in')}
            {sw('New here?', 'reg', 'Create an account')}
          </>
        );
      case 'reg':
        return (
          <>
            <h2>Create your account</h2>
            <p className="mu">Start with your email. We will send you a link to finish.</p>
            {fld('rE', 'Email', 'email', 'email')}
            {submitButton('Send me a link')}
            {sw('Already have one?', 'login', 'Sign in')}
          </>
        );
      case 'check':
        return (
          <>
            <h2>Check your email</h2>
            <p className="mu">
              We sent a sign-up link to <b>{pendE}</b>. It works for 30 minutes.
            </p>
            <p className="mu" style={{ marginTop: 8 }}>
              You can request up to 4 links a day.
            </p>
            <button
              type="button"
              className="btn"
              onClick={() => toast('Open the sign-up link from your email — it takes you to the finish page.')}
            >
              Open the link (demo)
            </button>
            <p style={{ marginTop: 14 }}>
              <button type="button" className="lk" onClick={() => void resendSignup()} disabled={wait.seconds > 0}>
                {wait.seconds > 0 ? `Resend link in ${wait.seconds}s` : 'Resend link'}
              </button>{' '}
              ·{' '}
              <button type="button" className="lk" onClick={() => setView('reg')}>
                Wrong email?
              </button>
            </p>
          </>
        );
      case 'complete':
        return (
          <>
            <h2>Finish your account</h2>
            <p className="mu">
              {masked ? (
                <>
                  Signing up as <b>{masked}</b>
                </>
              ) : (
                'Checking your link…'
              )}
            </p>
            {fld('cU', 'Username', 'text', 'username')}
            {fld('cP', 'Password', 'password', 'new-password')}
            {fld('cC', 'Confirm password', 'password', 'new-password')}
            {submitButton('Create account')}
          </>
        );
      case 'forgot':
        return (
          <>
            <h2>Reset your password</h2>
            <p className="mu">Enter your email and we will send a reset link.</p>
            {fld('fE', 'Email', 'email', 'email')}
            {submitButton('Send reset link')}
            {sw('Remembered it?', 'login', 'Back to sign in')}
          </>
        );
      case 'sent':
        return (
          <>
            <h2>Check your email</h2>
            <p className="mu">
              If an account exists for {pendE}, a reset link is on its way. It expires in 30 minutes.
            </p>
            <button type="button" className="btn" onClick={() => setView('login')}>
              Back to sign in
            </button>
          </>
        );
      case 'reset':
        return (
          <>
            <h2>Set a new password</h2>
            <p className="mu">
              {masked ? (
                <>
                  For account <b>{masked}</b>
                </>
              ) : (
                'Checking your link…'
              )}
            </p>
            {fld('nP', 'New password', 'password', 'new-password')}
            {fld('nC', 'Confirm new password', 'password', 'new-password')}
            {submitButton('Reset password')}
            {sw('Changed your mind?', 'login', 'Back to sign in')}
          </>
        );
      case 'linkinvalid':
        return (
          <>
            <h2>This link can’t be used</h2>
            <p className="mu">
              {linkKind === 'reset'
                ? 'This reset link has expired or was already used. Request a new one and use the most recent email.'
                : 'This sign-up link has expired or was already used. Request a new one and use the most recent email.'}
            </p>
            <button
              type="button"
              className="btn"
              onClick={() => setView(linkKind === 'reset' ? 'forgot' : 'reg')}
            >
              {linkKind === 'reset' ? 'Request a new reset link' : 'Request a new sign-up link'}
            </button>
            {sw('Already have an account?', 'login', 'Sign in')}
          </>
        );
    }
  };

  return (
    <div id="auth">
      <section className="aside">
        <h2 className="brand d">
          <LogoMark />
          <Wordmark />
        </h2>
        <h1>Your people, in one room.</h1>
        <div className="demo" aria-hidden="true">
          <div style={{ '--i': 0 } as React.CSSProperties}>Sunrise hike on Saturday?</div>
          <div className="me" style={{ '--i': 1 } as React.CSSProperties}>
            I’m in. Bringing coffee.
          </div>
          <div style={{ '--i': 2 } as React.CSSProperties}>Meet at 5:40?</div>
        </div>
      </section>
      <section className="fw">
        <button
          type="button"
          className="btn g"
          id="theme2"
          style={{ position: 'absolute', top: 24, right: 24 }}
          onClick={toggleTheme}
        >
          Switch theme
        </button>
        <form
          ref={formRef}
          key={view}
          className="fb"
          style={{ animation: 'in .4s' }}
          onSubmit={(e) => void onSubmit(e)}
          noValidate
        >
          {body()}
        </form>
      </section>
      <div className={`toast${toastOn ? ' s' : ''}`} role="status">
        {toastText}
      </div>
    </div>
  );
}
