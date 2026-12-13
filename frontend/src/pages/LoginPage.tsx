import React, { useState } from 'react';
import { useNavigate, Link } from 'react-router-dom';
import { useAuth } from '../context/AuthContext';
import { getAuthErrorMessage, getErrorBody, loginUser, getProfile } from '../api/auth';
import type { LoginRequest, TokenResponse } from '../types';
import { Lock, Eye, EyeOff } from 'lucide-react';

export default function LoginPage() {
  const [username, setUsername] = useState<string>('');
  const [password, setPassword] = useState<string>('');
  const [showPassword, setShowPassword] = useState<boolean>(false);
  const [rememberMe, setRememberMe] = useState<boolean>(false);
  const [error, setError] = useState<string>('');
  const [needsVerification, setNeedsVerification] = useState<boolean>(false);
  const [loading, setLoading] = useState<boolean>(false);

  const { login, logoutError } = useAuth();
  const navigate = useNavigate();

  const handleSubmit = async (e: React.FormEvent) => {
    e.preventDefault();
    setError('');
    setNeedsVerification(false);
    setLoading(true);

    try {
      const loginData: LoginRequest = { username, password };
      const res = await loginUser(loginData);
      const tokens: TokenResponse = res.data;

      const profileRes = await getProfile(tokens.access);
      login(profileRes.data, tokens, rememberMe);
      navigate('/rooms');
    } catch (err) {
      setNeedsVerification(getErrorBody(err)?.error === 'email_not_verified');
      setError(getAuthErrorMessage(err, 'Sign in failed. Check your username and password.'));
    } finally {
      setLoading(false);
    }
  };

  return (
    <div className="auth-page">
      <div className="auth-layout">
        {/* Left panel — brand */}
        <div className="auth-brand-panel">
          <div className="brand-content">
            <div className="brand-logo">CR</div>
            <h1 className="brand-name">ChatRoom</h1>
            <p className="brand-tagline">Connect. Chat. Share.</p>
          </div>
        </div>

        {/* Right panel — form */}
        <div className="auth-form-panel">
          <div className="form-card">
            <div className="form-header">
              <h2>Welcome back</h2>
              <p className="form-subtitle">
                Sign in to your account to continue
              </p>
            </div>

            {logoutError && <p className="logout-warning" role="status">{logoutError}</p>}

            <form onSubmit={handleSubmit} className="auth-form">
              <div className="field">
                <label>Username</label>
                <div className="input-with-icon">
                  <input
                    type="text"
                    value={username}
                    onChange={(e) => setUsername(e.target.value)}
                    placeholder="ahmedraza"
                    required
                    autoFocus
                  />
                </div>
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

              <div className="field remember-row">
                <label className="checkbox-label">
                  <input
                    type="checkbox"
                    checked={rememberMe}
                    onChange={(e) => setRememberMe(e.target.checked)}
                  />
                  Remember me
                </label>
                <Link to="/forgot-password" className="forgot-link">
                  Forgot password?
                </Link>
              </div>

              {error && <p className="error-msg">{error}</p>}

              {needsVerification && (
                <p className="error-msg">
                  <Link to="/verify-email" className="link-btn">Verify your email</Link> to continue.
                </p>
              )}

              <button type="submit" className="submit-btn" disabled={loading}>
                {loading ? '...' : 'Sign in'}
              </button>
            </form>

            <div className="form-footer">
              <p>Don't have an account?{' '}
                <button
                  type="button"
                  className="link-btn"
                  onClick={() => { navigate('/register'); }}
                >
                  Sign up
                </button>
              </p>
            </div>
          </div>
        </div>
      </div>
    </div>
  );
}
