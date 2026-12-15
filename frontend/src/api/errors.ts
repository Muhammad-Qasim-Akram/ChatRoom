import axios from 'axios';
import type { LinkReason } from '../types';
import { formatWait } from '../hooks/useCountdown';

export interface ParsedError {
  status: number | null;
  code: string | null;
  reason: LinkReason | null;
  message: string;
  retryAfterSeconds: number | null;
  retryAfter: number | null;
  data: Record<string, unknown> | null;
}

export const ERROR_MESSAGES: Record<string, string> = {
  signup_cooldown: 'A sign-up link was just requested. Wait a moment before requesting another.',
  signup_limit_reached: 'You have reached today’s sign-up email limit. Try again tomorrow.',
  rate_limited: 'Too many attempts. Please wait before trying again.',
  signup_link_invalid: 'This sign-up link is invalid. Request a new one.',
  token_invalid: 'This link is invalid. Request a new one.',
  username_taken: 'That username is taken. Choose another.',
  email_taken: 'An account with this email already exists. Try signing in instead.',
  email_not_verified: 'Please verify your email before signing in. We sent you a new verification code.',
  legacy_signup_disabled: 'Email verification for existing accounts is disabled on this server. Use the email sign-up flow instead.',
  request_required: 'Enter your email to continue.',
  request_limit_reached: 'Too many requests. Please try again later.',
};

const LINK_REASONS: LinkReason[] = ['expired', 'used', 'superseded', 'invalid'];

function isRecord(value: unknown): value is Record<string, unknown> {
  return typeof value === 'object' && value !== null && !Array.isArray(value);
}

function asLinkReason(value: unknown): LinkReason | null {
  return typeof value === 'string' && (LINK_REASONS as string[]).includes(value) ? (value as LinkReason) : null;
}

function sentence(value: string): string {
  const trimmed = value.trim();
  if (!trimmed) return trimmed;
  const capitalized = trimmed.charAt(0).toUpperCase() + trimmed.slice(1);
  return /[.!?]$/.test(capitalized) ? capitalized : `${capitalized}.`;
}

export function describeReason(reason: LinkReason | string | null | undefined): string {
  switch (reason) {
    case 'expired':
      return 'expired';
    case 'used':
      return 'already used';
    case 'superseded':
      return 'superseded by a newer link';
    default:
      return 'invalid';
  }
}

function firstArrayMessage(value: unknown): string | null {
  if (Array.isArray(value)) {
    for (const item of value) {
      const message = firstArrayMessage(item);
      if (message) return message;
    }
    return null;
  }
  if (typeof value === 'string' && value.trim()) return value;
  return null;
}

function fieldMessage(data: Record<string, unknown>): string | null {
  const errors = data.errors;
  if (isRecord(errors)) {
    for (const key of ['password', 'new_password', 'username', 'email', 'non_field_errors']) {
      const message = firstArrayMessage(errors[key]);
      if (message) return message;
    }
    for (const value of Object.values(errors)) {
      const message = firstArrayMessage(value);
      if (message) return message;
    }
  }

  for (const key of ['password', 'new_password', 'username', 'email', 'non_field_errors', 'detail', 'message']) {
    const message = firstArrayMessage(data[key]);
    if (message) return message;
  }

  for (const [key, value] of Object.entries(data)) {
    if (key === 'error' || key === 'code' || key === 'reason') continue;
    const message = firstArrayMessage(value);
    if (message) return message;
  }
  return null;
}

function retryAfterFromHeader(error: unknown): number | null {
  if (!axios.isAxiosError(error)) return null;
  const raw = error.response?.headers?.['retry-after'];
  const value = Array.isArray(raw) ? raw[0] : raw;
  if (value === undefined || value === null) return null;
  const seconds = Number(value);
  if (Number.isFinite(seconds)) return Math.max(0, Math.ceil(seconds));
  const date = Date.parse(String(value));
  return Number.isNaN(date) ? null : Math.max(0, Math.ceil((date - Date.now()) / 1000));
}

function retryAfterFromBody(data: Record<string, unknown> | null): number | null {
  if (!data) return null;
  for (const key of ['retry_after_seconds', 'retryAfterSeconds', 'retry_after', 'retryAfter']) {
    const value = data[key];
    if (typeof value === 'number' && Number.isFinite(value)) return Math.max(0, Math.ceil(value));
    if (typeof value === 'string' && value.trim() && Number.isFinite(Number(value))) {
      return Math.max(0, Math.ceil(Number(value)));
    }
  }
  return null;
}

export function parseApiError(error: unknown, fallback = 'Something went wrong. Try again.'): ParsedError {
  if (!axios.isAxiosError(error)) {
    return {
      status: null,
      code: null,
      reason: null,
      message: fallback,
      retryAfterSeconds: null,
      retryAfter: null,
      data: null,
    };
  }

  const status = error.response?.status ?? null;
  const rawData = error.response?.data;
  const data = isRecord(rawData) ? rawData : null;
  const code =
    typeof data?.error === 'string' && data.error
      ? data.error
      : typeof data?.code === 'string' && data.code
        ? data.code
        : null;
  const reason = asLinkReason(data?.reason);
  const retryAfterSeconds = retryAfterFromBody(data) ?? retryAfterFromHeader(error);

  if (!error.response) {
    return {
      status,
      code,
      reason,
      message: 'Cannot reach the server. Check that the backend is running and try again.',
      retryAfterSeconds,
      retryAfter: retryAfterSeconds,
      data,
    };
  }

  let message: string;
  if (status === 429 && retryAfterSeconds !== null) {
    message = `Too many attempts. Try again in ${formatWait(retryAfterSeconds)}.`;
  } else if ((code === 'token_invalid' || code === 'signup_link_invalid') && reason) {
    message = `This ${code === 'signup_link_invalid' ? 'sign-up' : 'reset'} link is ${describeReason(reason)}. Request a new one.`;
  } else if (code && ERROR_MESSAGES[code]) {
    message = ERROR_MESSAGES[code];
  } else {
    const fromField = data ? fieldMessage(data) : null;
    if (fromField) {
      message = sentence(fromField);
    } else if (status === 401) {
      message = 'Incorrect username or password.';
    } else if (status === 403) {
      message = 'You do not have permission to do that.';
    } else if (status === 404) {
      message = 'We could not find that. Check the link and try again.';
    } else if (status !== null && status >= 500) {
      message = 'Server error. Please try again in a moment.';
    } else if (code) {
      message = sentence(code.replace(/_/g, ' '));
    } else {
      message = fallback;
    }
  }

  return {
    status,
    code,
    reason,
    message,
    retryAfterSeconds,
    retryAfter: retryAfterSeconds,
    data,
  };
}
