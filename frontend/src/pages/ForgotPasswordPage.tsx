import React, { useState } from 'react';
import { Link } from 'react-router-dom';
import { Mail } from 'lucide-react';
import { parseApiError } from '../api/errors';
import { forgotPassword } from '../api/auth';
import { formatWait, useCountdown } from '../hooks/useCountdown';
import { AuthLayout } from '../components/auth/AuthLayout';
import { Button } from '../components/ui/Button';
import { Field } from '../components/ui/Field';
import { Notice } from '../components/ui/Notice';

export default function ForgotPasswordPage() {
  const [email, setEmail] = useState('');
  const [sent, setSent] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const [loading, setLoading] = useState(false);
  const wait = useCountdown();

  const send = async () => {
    setError(null);
    setLoading(true);
    try {
      await forgotPassword(email.trim());
      setSent(true);
      wait.start(60);
    } catch (err) {
      const parsed = parseApiError(err, 'Could not process your request. Try again.');
      if (parsed.status === 429) wait.start(parsed.retryAfterSeconds ?? 60);
      setError(parsed.message);
    } finally {
      setLoading(false);
    }
  };

  return (
    <AuthLayout
      title="Reset your password"
      subtitle="Enter your account email and we’ll send you a secure reset link."
      footer={
        <p>
          Remembered it? <Link to="/login">Back to sign in</Link>
        </p>
      }
    >
      {error ? <Notice variant="error">{error}</Notice> : null}

      {sent ? (
        <>
          <Notice variant="success" title="Check your inbox">
            If an account with that email exists, a password reset link has been sent. Check your inbox and spam
            folder — the link expires in 30 minutes.
          </Notice>
          <div className="cr-form">
            <Button type="button" variant="ghost" onClick={() => void send()} loading={loading} disabled={wait.seconds > 0}>
              {wait.seconds > 0 ? `Resend in ${formatWait(wait.seconds)}` : 'Resend reset link'}
            </Button>
            <Button type="button" variant="ghost" onClick={() => setSent(false)} disabled={loading}>
              Use a different email
            </Button>
          </div>
        </>
      ) : (
        <form
          className="cr-form"
          onSubmit={(event) => {
            event.preventDefault();
            void send();
          }}
          noValidate
        >
          <Field
            label="Email"
            name="email"
            type="email"
            autoComplete="email"
            placeholder="you@example.com"
            value={email}
            onChange={(event) => setEmail(event.target.value)}
            icon={<Mail size={17} aria-hidden="true" />}
            required
            autoFocus
          />
          <Button type="submit" loading={loading} disabled={wait.seconds > 0}>
            {loading
              ? 'Sending…'
              : wait.seconds > 0
                ? `Try again in ${formatWait(wait.seconds)}`
                : 'Send reset link'}
          </Button>
        </form>
      )}
    </AuthLayout>
  );
}
