import axios, { AxiosInstance, AxiosRequestConfig } from 'axios';

const baseURL = process.env.REACT_APP_API_URL || 'http://localhost:5086/api';

const api: AxiosInstance = axios.create({
  baseURL,
});

// --- Token storage helpers (same keys AuthContext uses) ------------------------

interface StoredTokens {
  access: string;
  refresh: string;
  storage: Storage;
}

function readTokens(): StoredTokens | null {
  for (const storage of [localStorage, sessionStorage]) {
    const access = storage.getItem('access_token');
    const refresh = storage.getItem('refresh_token');
    if (access && refresh) return { access, refresh, storage };
  }
  return null;
}

function writeTokens(access: string, refresh: string) {
  const existing = readTokens();
  const storage = existing?.storage ?? localStorage;
  storage.setItem('access_token', access);
  storage.setItem('refresh_token', refresh);
  // Keep AuthContext state (and anything reading accessToken) in sync.
  window.dispatchEvent(new CustomEvent('chatroom:tokens-refreshed', { detail: { access, refresh } }));
}

export function clearStoredSession() {
  for (const storage of [localStorage, sessionStorage]) {
    storage.removeItem('access_token');
    storage.removeItem('refresh_token');
    storage.removeItem('user');
  }
}

api.interceptors.request.use((config) => {
  const token = localStorage.getItem('access_token') || sessionStorage.getItem('access_token');
  if (token && !config.headers.Authorization) {
    config.headers.Authorization = `Bearer ${token}`;
  }
  return config;
});

// --- Refresh-on-401 -------------------------------------------------------------
// Access tokens live 15 minutes. On a 401 (from an expired access token) we
// rotate the refresh token once (single-flight shared by concurrent requests),
// persist the new pair in the same storage, notify AuthContext via a window
// event, and retry the original request. If refresh fails, the stored session
// is cleared and AuthContext is told to sign the user out.

const PUBLIC_AUTH_PATHS = [
  '/auth/login',
  '/auth/refresh',
  '/auth/register',
  '/auth/signup/start',
  '/auth/signup/validate',
  '/auth/signup/complete',
  '/auth/forgot-password',
  '/auth/reset-password',
  '/auth/reset-password/validate',
  '/auth/verify-email',
  '/auth/resend-verification',
  '/auth/username-available',
];

function isPublicAuthRequest(url?: string): boolean {
  if (!url) return false;
  return PUBLIC_AUTH_PATHS.some((p) => url === p || url.startsWith(`${p}?`) || url.startsWith(`${p}/`));
}

let refreshInFlight: Promise<{ access: string; refresh: string } | null> | null = null;

async function refreshTokensOnce(): Promise<{ access: string; refresh: string } | null> {
  const existing = readTokens();
  if (!existing) return null;
  try {
    // Bare axios (no interceptors) so a failing refresh can't recurse.
    const res = await axios.post<{ access: string; refresh: string }>(
      `${baseURL}/auth/refresh`,
      { refresh: existing.refresh },
    );
    writeTokens(res.data.access, res.data.refresh);
    return res.data;
  } catch {
    return null;
  }
}

api.interceptors.response.use(
  (response) => response,
  async (error) => {
    const config = error?.config as (AxiosRequestConfig & { _retried?: boolean }) | undefined;
    const status = error?.response?.status;

    if (
      status !== 401 ||
      !config ||
      config._retried ||
      isPublicAuthRequest(config.url)
    ) {
      return Promise.reject(error);
    }

    refreshInFlight ??= refreshTokensOnce().finally(() => {
      refreshInFlight = null;
    });

    const tokens = await refreshInFlight;
    if (!tokens) {
      clearStoredSession();
      window.dispatchEvent(new Event('chatroom:session-expired'));
      return Promise.reject(error);
    }

    config._retried = true;
    config.headers = { ...(config.headers ?? {}), Authorization: `Bearer ${tokens.access}` };
    return api.request(config);
  },
);

export default api;
