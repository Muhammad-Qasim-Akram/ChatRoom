import api from './api';
import type {
  LinkValidateResponse,
  LoginRequest,
  MessageResponse,
  ResetPasswordRequest,
  SignupCompleteRequest,
  TokenResponse,
  UserResponse,
  UsernameAvailableResponse,
} from '../types';

export const loginUser = (data: LoginRequest) => api.post<TokenResponse>('/auth/login', data);

export const logoutUser = (refresh: string) => api.post('/auth/logout', { refresh });

export const getProfile = (accessToken?: string) =>
  api.get<UserResponse>(
    '/auth/profile',
    accessToken ? { headers: { Authorization: `Bearer ${accessToken}` } } : undefined
  );

export const signupStart = (email: string) => api.post<MessageResponse>('/auth/signup/start', { email });

export const signupValidate = (token: string) =>
  api.post<LinkValidateResponse>('/auth/signup/validate', { token });

export const signupComplete = (data: SignupCompleteRequest) =>
  api.post<TokenResponse>('/auth/signup/complete', data);

export const checkUsername = (u: string) =>
  api.get<UsernameAvailableResponse>('/auth/username-available', { params: { u } });

export const forgotPassword = (email: string) =>
  api.post<MessageResponse>('/auth/forgot-password', { email });

export const resetPasswordValidate = (token: string) =>
  api.post<LinkValidateResponse>('/auth/reset-password/validate', { token });

export const resetPassword = (data: ResetPasswordRequest) =>
  api.post<MessageResponse>('/auth/reset-password', data);
