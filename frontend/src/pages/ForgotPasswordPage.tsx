import React, { useState } from 'react';
import { Link } from 'react-router-dom';
import { forgotPassword, getAuthErrorMessage } from '../api/auth';
import { Mail } from 'lucide-react';

export default function ForgotPasswordPage() {
  const [email, setEmail] = useState<string>('');
  const [error, setError] = useState<string>('');
  const [sent, setSent] = useState<boolean>(false);
  const [loading, setLoading] = useState<boolean>(false);

  const handleSubmit = async (e: React.FormEvent) => {
    e.preventDefault();
    setError('');
    setLoading(true);
    try {
      // The server always responds 200 (anti-enumeration): unknown emails and
      // cooldown/limited requests look identical to a sent reset email.
      await forgotPassword({ email: email.trim() });
      setSent(true);
    } catch (err) {
      setError(getAuthErrorMessage(err, 'Could not process your request. Try again.'));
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
              <h2>Reset your password</h2>
              <p className="form-subtitle">
                Enter your account email and we will send you a reset link.
              </p>
            </div>

            {sent ? (
              <>
                <p className="success-msg">
                  If an account with that email exists, a password reset link has been sent.
                  Check your inbox (and spam folder) — the link expires in 30 minutes.
                </p>
                <div className="form-footer">
                  <Link to="/login" className="link-btn">Back to sign in</Link>
                </div>
              </>
            ) : (
              <form onSubmit={handleSubmit} className="auth-form">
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

                {error && <p className="error-msg">{error}</p>}

                <button type="submit" className="submit-btn" disabled={loading}>
                  {loading ? 'Sending…' : 'Send reset link'}
                </button>

                <div className="form-footer">
                  <Link to="/login" className="link-btn">Back to sign in</Link>
                </div>
              </form>
            )}
          </div>
        </div>
      </div>
    </div>
  );
}
