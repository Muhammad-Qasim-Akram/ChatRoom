import React, { useState } from 'react';
import { Link } from 'react-router-dom';
import { getAuthErrorMessage, getErrorBody, resendVerification, verifyEmail } from '../api/auth';
import { Mail } from 'lucide-react';

// Legacy-account email verification (6-digit code emailed at registration).
// Note: the server only enables this for legacy accounts (410 otherwise);
// new signups verify their email during the /register flow itself.
export default function VerifyEmailPage() {
  const [email, setEmail] = useState<string>('');
  const [code, setCode] = useState<string>('');
  const [error, setError] = useState<string>('');
  const [success, setSuccess] = useState<string>('');
  const [loading, setLoading] = useState<boolean>(false);

  const handleVerify = async (e: React.FormEvent) => {
    e.preventDefault();
    setError('');
    setSuccess('');
    setLoading(true);
    try {
      await verifyEmail({ email: email.trim(), code: code.trim() });
      setSuccess('Your email is verified. You can now sign in.');
    } catch (err) {
      setError(getAuthErrorMessage(err, 'Could not verify your email. Check the code and try again.'));
    } finally {
      setLoading(false);
    }
  };

  const handleResend = async () => {
    setError('');
    setSuccess('');
    setLoading(true);
    try {
      const res = await resendVerification({ email: email.trim() });
      setSuccess(res.data.message || 'If an account exists, a new code has been sent.');
    } catch (err) {
      if (getErrorBody(err)?.error === 'legacy_signup_disabled') {
        setError('Email verification for existing accounts is disabled on this server. Create a new account through signup instead.');
      } else {
        setError(getAuthErrorMessage(err, 'Could not resend the code. Try again.'));
      }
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
              <h2>Verify your email</h2>
              <p className="form-subtitle">
                Enter the 6-digit code from your email to activate your account.
              </p>
            </div>

            {success && <p className="success-msg">{success}</p>}
            {error && <p className="error-msg">{error}</p>}

            <form onSubmit={handleVerify} className="auth-form">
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
                />
              </div>

              <button type="submit" className="submit-btn" disabled={loading || code.length !== 6}>
                {loading ? 'Verifying…' : 'Verify email'}
              </button>
            </form>

            <div className="form-footer">
              <p>
                Didn&apos;t get a code?{' '}
                <button type="button" className="link-btn" onClick={handleResend} disabled={loading || !email}>
                  Resend code
                </button>
              </p>
              <p>
                <Link to="/login" className="link-btn">Back to sign in</Link>
              </p>
            </div>
          </div>
        </div>
      </div>
    </div>
  );
}
