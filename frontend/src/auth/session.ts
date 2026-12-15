import axios from 'axios';
import { tokenStore } from './tokenStore';
import type { TokenResponse } from '../types';

export const API_BASE = process.env.REACT_APP_API_URL || 'http://localhost:5086/api';

// Plain client with no interceptors, so refreshing can never recurse.
const bare = axios.create({ baseURL: API_BASE });

export function jwtExpiresAt(token: string): number | null {
  try {
    const payload = token.split('.')[1];
    const json = atob(payload.replace(/-/g, '+').replace(/_/g, '/'));
    const { exp } = JSON.parse(json) as { exp?: number };
    return typeof exp === 'number' ? exp * 1000 : null;
  } catch {
    return null;
  }
}

function isFresh(token: string, marginSeconds: number): boolean {
  const exp = jwtExpiresAt(token);
  return exp !== null && exp - Date.now() > marginSeconds * 1000;
}

async function doRefresh(failedAccess: string | null): Promise<string> {
  // Another tab may already have refreshed while we waited for the lock.
  const current = tokenStore.getAccess();
  if (current && current !== failedAccess && isFresh(current, 5)) return current;

  const refresh = tokenStore.getRefresh();
  if (!refresh) throw new Error('no_session');

  try {
    const res = await bare.post<TokenResponse>('/auth/refresh', { refresh });
    tokenStore.setTokens(res.data.access, res.data.refresh);
    return res.data.access;
  } catch (error) {
    const status = axios.isAxiosError(error) ? error.response?.status : undefined;
    // The backend answers 401 for invalid AND reused tokens: either way, sign out.
    if (status === 400 || status === 401 || status === 403) tokenStore.clear('expired');
    throw error;
  }
}

let inFlight: Promise<string> | null = null;

/** One refresh at a time per tab, and one at a time across tabs (Web Locks). */
export function refreshAccessToken(failedAccess: string | null): Promise<string> {
  if (!inFlight) {
    const run = () => doRefresh(failedAccess);
    const request =
      typeof navigator !== 'undefined' && navigator.locks
        ? navigator.locks.request('chatroom-token-refresh', run)
        : run();
    inFlight = Promise.resolve(request).finally(() => {
      inFlight = null;
    });
  }
  return inFlight;
}