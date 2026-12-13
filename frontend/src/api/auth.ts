import axios from 'axios';
import api from './api';
import type {
  ChangePasswordRequest,
  ForgotPasswordRequest,
  LoginRequest,
  MessageResponse,
  RefreshRequest,
  RegisterRequest,
  ResendVerificationRequest,
  ResetPasswordRequest,
  ResetPasswordValidateRequest,
  ResetPasswordValidateResponse,
  SessionDto,
  SignupCompleteRequest,
  SignupStartRequest,
  SignupValidateRequest,
  SignupValidateResponse,
  TokenResponse,
  UsernameAvailableResponse,
  UserResponse,
  VerifyEmailRequest,
} from '../types';

// NOTE on paths: backend attribute routes have NO trailing slash
// (e.g. /api/auth/login). The old Django-style "/auth/login/" paths 404.

export const registerUser = (data: RegisterRequest) => {
  // Legacy registration. The server returns 410 legacy_signup_disabled unless
  // legacy accounts are enabled; the signup UI uses the email-first flow below.
  return api.post<UserResponse>('/auth/register', data);
};

export const signupStart = (data: SignupStartRequest) => {
  return api.post<MessageResponse>('/auth/signup/start', data);
};

export const signupValidate = (data: SignupValidateRequest) => {
  return api.post<SignupValidateResponse>('/auth/signup/validate', data);
};

export const signupComplete = (data: SignupCompleteRequest) => {
  return api.post<TokenResponse>('/auth/signup/complete', data);
};

export const checkUsernameAvailable = (username: string) => {
  return api.get<UsernameAvailableResponse>('/auth/username-available', {
    params: { u: username },
  });
};

export const loginUser = (data: LoginRequest) => {
  return api.post<TokenResponse>('/auth/login', data);
};

export const refreshUser = (data: RefreshRequest) => {
  return api.post<TokenResponse>('/auth/refresh', data);
};

export const logoutUser = (refresh: string) => {
  return api.post('/auth/logout', { refresh });
};

export const logoutAllUser = () => {
  return api.post('/auth/logout-all', {});
};

export const changePassword = (data: ChangePasswordRequest) => {
  return api.post<TokenResponse>('/auth/change-password', data);
};

export const forgotPassword = (data: ForgotPasswordRequest) => {
  return api.post<MessageResponse>('/auth/forgot-password', data);
};

export const validateResetPassword = (data: ResetPasswordValidateRequest) => {
  return api.post<ResetPasswordValidateResponse>('/auth/reset-password/validate', data);
};

export const resetPassword = (data: ResetPasswordRequest) => {
  return api.post<MessageResponse>('/auth/reset-password', data);
};

export const verifyEmail = (data: VerifyEmailRequest) => {
  return api.post<MessageResponse>('/auth/verify-email', data);
};

export const resendVerification = (data: ResendVerificationRequest) => {
  return api.post<MessageResponse>('/auth/resend-verification', data);
};

export const getProfile = (accessToken?: string) => {
  return api.get<UserResponse>('/auth/profile', accessToken
    ? { headers: { Authorization: `Bearer ${accessToken}` } }
    : undefined);
};

export const listSessions = () => {
  return api.get<SessionDto[]>('/auth/sessions');
};

export const revokeSession = (id: string) => {
  return api.delete(`/auth/sessions/${id}`);
};

// --- Error helpers -------------------------------------------------------------

export interface ApiErrorBody {
  error?: string;
  detail?: string;
  reason?: string;
  retry_after_seconds?: number;
  [key: string]: unknown;
}

export function getErrorBody(err: unknown): ApiErrorBody | null {
  if (axios.isAxiosError(err)) {
    const data = err.response?.data;
    if (data && typeof data === 'object') return data as ApiErrorBody;
  }
  return null;
}

/**
 * Turn an axios auth error into a user-facing message.
 * Handles: {detail}, {error} codes, {field:[msg]} validation bodies,
 * token_invalid reasons, and 429 retry_after_seconds.
 */
export function getAuthErrorMessage(err: unknown, fallback = 'Something went wrong, try again.'): string {
  if (axios.isAxiosError(err)) {
    const status = err.response?.status;
    const data = getErrorBody(err);
    if (!err.response) {
      return 'Cannot reach the server. Check that the backend is running and try again.';
    }
    if (data) {
      if (typeof data.detail === 'string' && data.detail) return data.detail;
      if (status === 429 && typeof data.retry_after_seconds === 'number') {
        const secs = data.retry_after_seconds;
        return secs >= 60
          ? `Too many attempts. Try again in ${Math.ceil(secs / 60)} minute${secs >= 120 ? 's' : ''}.`
          : `Too many attempts. Try again in ${secs} seconds.`;
      }
      if (data.error === 'token_invalid' && typeof data.reason === 'string') {
        return `This reset link is ${describeReason(data.reason)}. Request a new one.`;
      }
      if (typeof data.error === 'string' && data.error) {
        return describeErrorCode(data.error, data);
      }
      // Validation body: {field: ["msg", ...]}
      for (const value of Object.values(data)) {
        if (Array.isArray(value) && value.length > 0) return String(value[0]);
        if (typeof value === 'string' && value) return value;
      }
    }
    if (status === 401) return 'Your session has expired. Please sign in again.';
    if (status === 403) return 'You do not have permission to do that.';
    if (status && status >= 500) return 'Server error. Please try again in a moment.';
  }
  return fallback;
}

export function describeReason(reason: string): string {
  switch (reason) {
    case 'expired': return 'expired';
    case 'used': return 'already used';
    case 'superseded': return 'superseded by a newer code';
    default: return 'invalid';
  }
}

export function describeErrorCode(code: string, data?: ApiErrorBody | null): string {
  switch (code) {
    case 'email_not_verified':
      return 'Please verify your email before signing in.';
    case 'legacy_signup_disabled':
      return 'Email verification for existing accounts is disabled on this server. Use the email signup flow instead.';
    case 'signup_link_invalid':
      return `This signup code is ${describeReason(String(data?.reason ?? 'invalid'))}. Request a new code.`;
    case 'signup_cooldown':
      return 'A code was just requested. Wait a moment before requesting another.';
    case 'signup_limit_reached':
      return 'Too many signup attempts for this email or network. Try again later.';
    case 'username_taken':
      return 'That username is taken. Choose another.';
    case 'email_taken':
      return 'An account with this email already exists. Try signing in instead.';
    case 'request_limit_reached':
      return 'Too many requests. Please try again later.';
    case 'session_not_found':
      return 'That session no longer exists.';
    default:
      return code.replace(/_/g, ' ').replace(/^\w/, (c) => c.toUpperCase()) + '.';
  }
}
