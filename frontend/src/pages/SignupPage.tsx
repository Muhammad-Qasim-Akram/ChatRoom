import React, { useState } from 'react';
import { Link } from 'react-router-dom';
import { Mail } from 'lucide-react';
import { parseApiError } from '../api/errors';
import { signupStart } from '../api/auth';
import { formatWait, useCountdown } from '../hooks/useCountdown';
import { AuthLayout } from '../components/auth/AuthLayout';
import { Button } from '../components/ui/Button';
import { Field } from '../components/ui/Field';
import { Notice } from '../components/ui/Notice';

export default function SignupPage() {
  const [email, setEmail] = useState('');
  const [sentTo, setSentTo] = useState<string | null>(null);
  const [resent, setResent] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const [loading, setLoading] = useState(false);
  const wait = useCountdown();

  const send = async (isResend: boolean) => {
    const cleanEmail = email.trim();
    setError(null);
    setLoading(true);
    try {
      await signupStart(cleanEmail);
      setSentTo(cleanEmail);
      setResent(isResend);
      wait.start(30);
    } catch (err) {
      const parsed = parseApiError(err, 'Could not send the sign-up link. Try again.');
      if (parsed.status === 429) wait.start(parsed.retryAfterSeconds ?? 30);
      setError(parsed.message);
    } finally {
      setLoading(false);
    }
  };

  const handleSubmit = async (event: React.FormEvent) => {
    event.preventDefault();
    await send(false);
  };

  const resetToForm = () => {
    setSentTo(null);
    setResent(false);
    setError(null);
    wait.clear();
  };

  return (
    <AuthLayout
      title="Create your account"
      subtitle="Enter your email and we’ll send you a secure sign-up link."
      footer={
        <p>
          Already have an account? <Link to="/login">Sign in</Link>
        </p>
      }
    >
      {error ? <Notice variant="error">{error}</Notice> : null}

      {sentTo ? (
        <>
          <Notice variant="success" title={resent ? 'A new link is on its way' : 'Check your inbox'}>
            We sent a sign-up link to <strong>{sentTo}</strong>. It expires in 30 minutes. You can request up to
            four links per day.
          </Notice>
          <div className="cr-form">
            <Button
              type="button"
              variant="ghost"
              onClick={() => void send(true)}
              loading={loading}
              disabled={wait.seconds > 0}
            >
              {wait.seconds > 0 ? `Resend in ${formatWait(wait.seconds)}` : 'Resend sign-up link'}
            </Button>
            <Button type="button" variant="ghost" onClick={resetToForm} disabled={loading}>
              Use a different email
            </Button>
          </div>
        </>
      ) : (
        <form className="cr-form" onSubmit={handleSubmit} noValidate>
          <Field
            label="Email"
            name="email"
            type="email"
            autoComplete="email"
            placeholder="you@example.com"
            value={email}
            onChange={(event) => setEmail(event.target.value)}
            icon={<Mail size={17} aria-hidden="true" />}
            hint="We’ll never post your email publicly."
            required
            autoFocus
          />
          <Button type="submit" loading={loading} disabled={wait.seconds > 0}>
            {loading
              ? 'Sending…'
              : wait.seconds > 0
                ? `Try again in ${formatWait(wait.seconds)}`
                : 'Send sign-up link'}
          </Button>
        </form>
      )}
    </AuthLayout>
  );
}
