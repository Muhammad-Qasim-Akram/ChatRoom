// Auth boundary types. Match C# Dtos/AuthDtos.cs exactly (snake_case JSON).
// C# long -> JavaScript number. C# DateTime (REST) -> ISO-8601 string.

export interface RegisterRequest {
  username: string;
  email: string;
  password: string;
  password2: string;
}

export interface LoginRequest {
  username: string;
  password: string;
}

export interface RefreshRequest {
  refresh: string;
}

export interface LogoutRequest {
  refresh: string | null;
}

export interface ChangePasswordRequest {
  current_password: string;
  new_password: string;
  client_id?: string | null;
}

// Response body for /login, /refresh, /signup/complete, /change-password.
export interface TokenResponse {
  access: string;
  refresh: string;
}

// Response body for /register and /profile.
export interface UserResponse {
  id: number;
  username: string;
  email: string;
  date_joined: string;
  email_verified_at: string | null;
}

// --- Email-first signup flow -------------------------------------------------
// POST /auth/signup/start {email} -> {message} (always generic; 429 on cooldown/caps)
// POST /auth/signup/validate {token} -> SignupValidateResponse (HTTP 200 either way)
// POST /auth/signup/complete {token, username, password} -> TokenResponse

export interface SignupStartRequest {
  email: string;
}

export interface SignupValidateRequest {
  token: string;
}

export type ValidateReason = 'expired' | 'used' | 'superseded' | 'invalid';

export interface SignupValidateResponse {
  valid: boolean;
  masked_email: string | null;
  expires_at: string | null;
  reason: ValidateReason | null;
}

export interface SignupCompleteRequest {
  token: string;
  username: string;
  password: string;
}

export interface UsernameAvailableResponse {
  available: boolean;
}

// --- Password reset ----------------------------------------------------------
// POST /auth/forgot-password {email} -> {message} (always 200, anti-enumeration)
// POST /auth/reset-password/validate {token} -> ResetPasswordValidateResponse
// POST /auth/reset-password {token, new_password} -> {message}
//   (400 {"error":"token_invalid","reason": ...} on a bad token)
// Email links point at /reset-password#token=... (fragment, not query).

export interface ForgotPasswordRequest {
  email: string;
}

export interface ResetPasswordValidateRequest {
  token: string;
}

export interface ResetPasswordValidateResponse {
  valid: boolean;
  masked_email: string | null;
  expires_at: string | null;
  reason: ValidateReason | null;
}

export interface ResetPasswordRequest {
  token: string;
  new_password: string;
}

// --- Legacy email verification (only when the server enables legacy accounts) -
export interface VerifyEmailRequest {
  email: string;
  code: string;
}

export interface ResendVerificationRequest {
  email: string;
}

export interface MessageResponse {
  message: string;
}

// --- Sessions (Phase 4) ------------------------------------------------------
export interface SessionDto {
  id: string; // refresh-token family id (guid)
  created_at: string;
  last_used_at: string;
  user_agent: string | null;
  ip: string | null; // masked: IPv4 a.b.c.0 / IPv6 first 4 hextets + ::
  current: boolean;
}
