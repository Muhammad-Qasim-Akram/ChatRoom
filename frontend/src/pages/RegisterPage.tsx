import React, { useEffect, useRef, useState } from 'react';
import { useNavigate } from 'react-router-dom';
import { useAuth } from '../context/AuthContext';
import {
  checkUsernameAvailable,
  describeReason,
  getAuthErrorMessage,
  getErrorBody,
  getProfile,
  signupComplete,
  signupStart,
  signupValidate,
} from '../api/auth';
import { Lock, Eye, EyeOff, Mail } from 'lucide-react';

type Step = 'email' | 'code' | 'details';

export default function RegisterPage() {
  const [step, setStep] = useState<Step>('email');
  const [email, setEmail] = useState<string>('');
  const [code, setCode] = useState<string>('');
  const [maskedEmail, setMaskedEmail] = useState<string | null>(null);
  const [username, setUsername] = useState<string>('');
  const [usernameState, setUsernameState] = useState<'idle' | 'checking' | 'available' | 'taken'>('idle');
  const [password, setPassword] = useState<string>('');
  const [confirmPassword, setConfirmPassword] = useState<string>('');
  const [showPassword, setShowPassword] = useState<boolean>(false);
  const [showConfirmPassword, setShowConfirmPassword] = useState<boolean>(false);
  const [error, setError] = useState<string>('');
  const [loading, setLoading] = useState<boolean>(false);

  const navigate = useNavigate();
  const { login } = useAuth();
  const usernameRequest = useRef(0);

  const passwordStrength = (pw: string): { score: number; label: string } => {
    let score = 0;
    if (pw.length >= 8) score += 1;
    if (/[A-Z]/.test(pw)) score += 1;
    if (/[0-9]/.test(pw)) score += 1;
    if (/[^A-Za-z0-9]/.test(pw)) score += 1;
    if (pw.length >= 12) score += 1;
    const labels = ['Too weak', 'Weak', 'Fair', 'Good', 'Strong'];
    return { score: Math.min(score, 5), label: labels[Math.min(score, 4)] };
  };

  // Debounced username availability check in the details step.
  useEffect(() => {
    if (step !== 'details') return;
    const name = username.trim();
    if (name.length < 3) {
      setUsernameState('idle');
      return;
    }
    setUsernameState('checking');
    const token = ++usernameRequest.current;
    const timer = setTimeout(() => {
      checkUsernameAvailable(name)
        .then((res) => {
          if (usernameRequest.current === token) {
            setUsernameState(res.data.available ? 'available' : 'taken');
          }
        })
        .catch(() => {
          if (usernameRequest.current === token) setUsernameState('idle');
        });
    }, 400);
    return () => clearTimeout(timer);
  }, [username, step]);

  const handleEmailSubmit = async (e: React.FormEvent) => {
    e.preventDefault();
    setError('');
    setLoading(true);
    try {
      await signupStart({ email: email.trim() });
      setStep('code');
    } catch (err) {
      setError(getAuthErrorMessage(err, 'Could not start signup. Try again.'));
    } finally {
      setLoading(false);
    }
  };

  const handleCodeSubmit = async (e: React.FormEvent) => {
    e.preventDefault();
    setError('');
    setLoading(true);
    try {
      const res = await signupValidate({ token: code.trim() });
      if (!res.data.valid) {
        setError(`This code is ${describeReason(res.data.reason ?? 'invalid')}. Request a new code.`);
        return;
      }
      setMaskedEmail(res.data.masked_email);
      setStep('details');
    } catch (err) {
      setError(getAuthErrorMessage(err, 'Could not verify the code. Try again.'));
    } finally {
      setLoading(false);
    }
  };

  const handleDetailsSubmit = async (e: React.FormEvent) => {
    e.preventDefault();
    setError('');
    if (password !== confirmPassword) {
      setError('Passwords do not match.');
      return;
    }
    if (usernameState === 'taken') {
      setError('That username is taken. Choose another.');
      return;
    }
    setLoading(true);
    try {
      const res = await signupComplete({
        token: code.trim(),
        username: username.trim(),
        password,
      });
      const tokens = res.data;
      const profileRes = await getProfile(tokens.access);
      login(profileRes.data, tokens, true);
      navigate('/rooms');
    } catch (err) {
      const body = getErrorBody(err);
      // A consumed/expired code surfaces as 400 signup_link_invalid: send the
      // user back to request a fresh code.
      if (body?.error === 'signup_link_invalid') {
        setStep('email');
        setCode('');
        setError('That signup code has expired or was already used. Start again to get a new code.');
        return;
      }
      setError(getAuthErrorMessage(err, 'Could not create your account. Try again.'));
    } finally {
      setLoading(false);
    }
  };

  const handleResend = async () => {
    setError('');
    setLoading(true);
    try {
      await signupStart({ email: email.trim() });
      setCode('');
      setError('');
    } catch (err) {
      setError(getAuthErrorMessage(err, 'Could not resend the code. Try again.'));
    } finally {
      setLoading(false);
    }
  };

  const stepTitle =
    step === 'email'
      ? 'Create an account'
      : step === 'code'
        ? 'Check your email'
        : 'Finish setting up';

  const stepSubtitle =
    step === 'email'
      ? 'Enter your email and we will send you a 6-digit code.'
      : step === 'code'
        ? `Enter the 6-digit code sent to ${email || 'your email'}.`
        : `Verified ${maskedEmail ?? email}. Choose a username and password.`;

  return (
    <div className="auth-page">
      <div className="auth-layout">
        <div className="auth-brand-panel">
          <div className="brand-content">
            <div className="brand-logo">CR</div>
            <h1 className="brand-name">ChatRoom</h1>
            <p className="brand-tagline">Connect. Chat. Share.</p>
          </div>
        </div>

        <div className="auth-form-panel">
          <div className="form-card">
            <div className="form-header">
              <h2>{stepTitle}</h2>
              <p className="form-subtitle">{stepSubtitle}</p>
            </div>

            {error && <p className="error-msg">{error}</p>}

            {step === 'email' && (
              <form onSubmit={handleEmailSubmit} className="auth-form">
                <div className="field">
                  <label>Email</label>
                  <div className="input-with-icon">
                    <Mail size={16} className="input-icon" />
                    <input
                      type="email"
                      value={email}
                      onChange={(e) => setEmail(e.target.value)}
                      placeholder="you@example.com"
                      required
                      autoFocus
                    />
                  </div>
                </div>
                <button type="submit" className="submit-btn" disabled={loading}>
                  {loading ? 'Sending…' : 'Send code'}
                </button>
              </form>
            )}

            {step === 'code' && (
              <form onSubmit={handleCodeSubmit} className="auth-form">
                <div className="field">
                  <label>6-digit code</label>
                  <input
                    type="text"
                    inputMode="numeric"
                    autoComplete="one-time-code"
                    value={code}
                    onChange={(e) => setCode(e.target.value.replace(/\D/g, '').slice(0, 6))}
                    placeholder="123456"
                    required
                    autoFocus
                  />
                </div>
                <button type="submit" className="submit-btn" disabled={loading || code.length !== 6}>
                  {loading ? 'Verifying…' : 'Verify code'}
                </button>
                <div className="form-footer">
                  <p>
                    Didn&apos;t get a code?{' '}
                    <button type="button" className="link-btn" onClick={handleResend} disabled={loading}>
                      Resend
                    </button>
                  </p>
                  <p>
                    <button
                      type="button"
                      className="link-btn"
                      onClick={() => { setStep('email'); setCode(''); setError(''); }}
                    >
                      Use a different email
                    </button>
                  </p>
                </div>
              </form>
            )}

            {step === 'details' && (
              <form onSubmit={handleDetailsSubmit} className="auth-form">
                <div className="field">
                  <label>Username</label>
                  <input
                    type="text"
                    value={username}
                    onChange={(e) => setUsername(e.target.value)}
                    placeholder="ahmedraza"
                    required
                    autoFocus
                  />
                  {usernameState === 'checking' && <p className="form-subtitle">Checking…</p>}
                  {usernameState === 'available' && <p className="success-msg">Username is available.</p>}
                  {usernameState === 'taken' && <p className="error-msg">That username is taken.</p>}
                </div>

                <div className="field">
                  <label>Password</label>
                  <div className="input-with-icon">
                    <Lock size={16} className="input-icon" />
                    <input
                      type={showPassword ? 'text' : 'password'}
                      value={password}
                      onChange={(e) => setPassword(e.target.value)}
                      placeholder="••••••••"
                      required
                      minLength={8}
                      maxLength={128}
                    />
                    <button
                      type="button"
                      className="toggle-password"
                      onClick={() => setShowPassword(!showPassword)}
                      title="Show password"
                    >
                      {showPassword ? <EyeOff size={16} /> : <Eye size={16} />}
                    </button>
                  </div>
                  {password && (
                    <div className="password-strength">
                      <span className="strength-label">
                        {passwordStrength(password).label}
                      </span>
                      <div className="strength-bar">
                        {[1, 2, 3, 4, 5].map((i) => (
                          <div
                            key={i}
                            className={`strength-segment ${
                              i <= passwordStrength(password).score ? 'active' : ''
                            }`}
                          />
                        ))}
                      </div>
                    </div>
                  )}
                </div>

                <div className="field">
                  <label>Confirm password</label>
                  <div className="input-with-icon">
                    <Lock size={16} className="input-icon" />
                    <input
                      type={showConfirmPassword ? 'text' : 'password'}
                      value={confirmPassword}
                      onChange={(e) => setConfirmPassword(e.target.value)}
                      placeholder="••••••••"
                      required
                      minLength={8}
                      maxLength={128}
                    />
                    <button
                      type="button"
                      className="toggle-password"
                      onClick={() => setShowConfirmPassword(!showConfirmPassword)}
                      title="Show password"
                    >
                      {showConfirmPassword ? <EyeOff size={16} /> : <Eye size={16} />}
                    </button>
                  </div>
                  {password && confirmPassword && password !== confirmPassword && (
                    <p className="error-msg">Passwords do not match.</p>
                  )}
                </div>

                <button
                  type="submit"
                  className="submit-btn"
                  disabled={loading || usernameState === 'taken'}
                >
                  {loading ? 'Creating account…' : 'Create account'}
                </button>
              </form>
            )}

            <div className="form-footer">
              <p>Already have an account?{' '}
                <button
                  type="button"
                  className="link-btn"
                  onClick={() => { navigate('/login'); }}
                >
                  Sign in
                </button>
              </p>
            </div>
          </div>
        </div>
      </div>
    </div>
  );
}
