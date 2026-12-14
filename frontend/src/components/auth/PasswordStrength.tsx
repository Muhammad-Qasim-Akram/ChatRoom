import React from 'react';

const COMMON_PASSWORDS = new Set([
  'password',
  '123456',
  '12345678',
  '123456789',
  '1234567890',
  'qwerty',
  'abc123',
  'password1',
  'admin',
  'welcome',
  'letmein',
  'monkey',
  'dragon',
  'sunshine',
  'master',
  'hello',
  'freedom',
  'whatever',
  'qazwsx',
  'trustno1',
  'password123',
  'welcome1',
  'admin123',
  'passw0rd',
  'p@ssw0rd',
  '123123',
  '111111',
  '000000',
  '123321',
  '654321',
  'superman',
  'batman',
  'starwars',
  'iloveyou',
  'football',
  'baseball',
  'mustang',
  'shadow',
  'ashley',
  'michael',
  'charlie',
  'andrew',
  'jennifer',
  'jessica',
  'michelle',
]);

export function passwordIssue(password: string, username = '', email = ''): string | null {
  if (password.length < 8) return 'Use at least 8 characters.';
  if (password.length > 128) return 'Use at most 128 characters.';
  if (COMMON_PASSWORDS.has(password.toLowerCase())) return 'This password is too common.';
  if (username.trim() && password.toLowerCase() === username.trim().toLowerCase()) {
    return 'Your password cannot be the same as your username.';
  }
  const emailLocalPart = email.includes('@') ? email.split('@')[0] : email;
  if (emailLocalPart && !emailLocalPart.includes('*') && password.toLowerCase() === emailLocalPart.toLowerCase()) {
    return 'Your password cannot be the same as your email.';
  }
  return null;
}

export function strengthScore(password: string): number {
  if (password.length < 8) return 0;
  let score = 1;
  if (password.length >= 12) score += 1;
  if (/[A-Z]/.test(password) && /[a-z]/.test(password) && /\d/.test(password)) score += 1;
  if (/[^A-Za-z0-9]/.test(password) && password.length >= 10) score += 1;
  return Math.min(4, Math.max(1, score));
}

export function strengthLabel(password: string): string {
  if (password.length < 8) return 'Too short';
  return ['Weak', 'Weak', 'Okay', 'Good', 'Strong'][strengthScore(password)];
}

interface PasswordStrengthProps {
  password: string;
}

export function PasswordStrength({ password }: PasswordStrengthProps) {
  if (!password) return null;
  const score = strengthScore(password);
  return (
    <div className="cr-password-strength" aria-live="polite">
      <div className="cr-password-strength-row">
        <span>Password strength</span>
        <strong>{strengthLabel(password)}</strong>
      </div>
      <div className="cr-password-bars" data-score={score} aria-hidden="true">
        {[1, 2, 3, 4].map((segment) => (
          <span key={segment} className={segment <= score ? 'active' : ''} />
        ))}
      </div>
    </div>
  );
}

export default PasswordStrength;
