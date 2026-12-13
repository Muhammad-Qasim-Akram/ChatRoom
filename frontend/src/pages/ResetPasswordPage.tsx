import React, { useEffect, useState } from 'react';
import { Link, useLocation } from 'react-router-dom';
import {
  describeReason,
  getAuthErrorMessage,
  getErrorBody,
  resetPassword,
  validateResetPassword,
} from '../api/auth';
import { Lock, Eye, EyeOff } from 'lucide-react';

// Reset emails link here with the token in the URL fragment:
//   /reset-password#token=...
// (fragment, not query, so the token never reaches the server logs/history
// of the page request itself). A ?token= fallback is accepted for robustness.
function readToken(hash: string, search: string): string {
  const fromHash = new URLSearchParams(hash.replace(/^#/, '')).get('token');
  if (fromHash) return fromHash;
  return new URLSearchParams(search).get('token') ?? '';
}

type Status = 'validating' | 'ready' | 'invalid' | 'done';

export default function ResetPasswordPage() {
  const location = useLocation();
  const [token] = useState(() => readToken(location.hash, location.search));
  const [status, setStatus] = useState<Status>(token ? 'validating' : 'invalid');
  const [maskedEmail, setMaskedEmail] = useState<string | null>(null);
  const [invalidReason, setInvalidReason] = useState<string>('invalid');
  const [newPassword, setNewPassword] = useState<string>('');
  const [confirmPassword, setConfirmPassword] = useState<string>('');
  const [showPassword, setShowPassword] = useState<boolean>(false);
  const [error, setError] = useState<string>('');
  const [loading, setLoading] = useState<boolean>(false);

  useEffect(() => {
    if (!token) return;
    let cancelled = false;
    validateResetPassword({ token })
      .then((res) => {
        if (cancelled) return;
        if (res.data.valid) {
          setMaskedEmail(res.data.masked_email);
          setStatus('ready');
        } else {
          setInvalidReason(res.data.reason ?? 'invalid');
          setStatus('invalid');
        }
      })
      .catch(() => {
        if (!cancelled) {
          setInvalidReason('invalid');
          setStatus('invalid');
        }
      });
    return () => {
      cancelled = true;
    };
  }, [token]);

  const handleSubmit = async (e: React.FormEvent) => {
    e.preventDefault();
    setError('');
    if (newPassword !== confirmPassword) {
      setError('Passwords do not match.');
      return;
    }
    setLoading(true);
    try {
      await resetPassword({ token, new_password: newPassword });
      setStatus('done');
    } catch (err) {
      const body = getErrorBody(err);
      if (body?.error === 'token_invalid') {
        setInvalidReason(body.reason ?? 'invalid');
        setStatus('invalid');
        return;
      }
      setError(getAuthErrorMessage(err, 'Could not reset your password. Try again.'));
    } finally {
      setLoading(false);
    }
  };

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
              <h2>Set a new password</h2>
              <p className="form-subtitle">
                {status === 'ready' && maskedEmail
                  ? `For account ${maskedEmail}`
                  : 'Choose a new password for your account.'}
              </p>
            </div>

            {status === 'validating' && <p className="form-subtitle">Checking your reset link…</p>}

            {status === 'invalid' && (
              <>
                <p className="error-msg">
                  This reset link is {describeReason(invalidReason)}.
                </p>
                <div className="form-footer">
                  <Link to="/forgot-password" className="link-btn">Request a new reset link</Link>
                  {' · '}
                  <Link to="/login" className="link-btn">Back to sign in</Link>
                </div>
              </>
            )}

            {status === 'done' && (
              <>
                <p className="success-msg">
                  Your password has been reset. You are now signed out everywhere —
                  sign in with your new password.
                </p>
                <div className="form-footer">
                  <Link to="/login" className="link-btn">Sign in</Link>
                </div>
              </>
            )}

            {status === 'ready' && (
              <form onSubmit={handleSubmit} className="auth-form">
                <div className="field">
                  <label>New password</label>
                  <div className="input-with-icon">
                    <Lock size={16} className="input-icon" />
                    <input
                      type={showPassword ? 'text' : 'password'}
                      value={newPassword}
                      onChange={(e) => setNewPassword(e.target.value)}
                      placeholder="••••••••"
                      required
                      minLength={8}
                      maxLength={128}
                      autoFocus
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
                </div>

                <div className="field">
                  <label>Confirm new password</label>
                  <div className="input-with-icon">
                    <Lock size={16} className="input-icon" />
                    <input
                      type={showPassword ? 'text' : 'password'}
                      value={confirmPassword}
                      onChange={(e) => setConfirmPassword(e.target.value)}
                      placeholder="••••••••"
                      required
                      minLength={8}
                      maxLength={128}
                    />
                  </div>
                  {newPassword && confirmPassword && newPassword !== confirmPassword && (
                    <p className="error-msg">Passwords do not match.</p>
                  )}
                </div>

                {error && <p className="error-msg">{error}</p>}

                <button type="submit" className="submit-btn" disabled={loading}>
                  {loading ? 'Resetting…' : 'Reset password'}
                </button>
              </form>
            )}
          </div>
        </div>
      </div>
    </div>
  );
}
