// Auth boundary types. snake_case JSON, matching the C# DTOs.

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

export interface TokenResponse {
  access: string;
  refresh: string;
}

export interface UserResponse {
  id: number;
  username: string;
  email: string;
  date_joined: string;
  email_verified_at: string | null;
}

export interface MessageResponse {
  message: string;
}

export type LinkReason = 'expired' | 'used' | 'superseded' | 'invalid';

export interface LinkValidateResponse {
  valid: boolean;
  masked_email: string | null;
  expires_at: string | null; // UTC; may arrive without a trailing "Z"
  reason: LinkReason | null;
}

export interface SignupCompleteRequest {
  token: string;
  username: string;
  password: string;
}

export interface ResetPasswordRequest {
  token: string;
  new_password: string;
}

export interface UsernameAvailableResponse {
  available: boolean;
}