import axios, { AxiosError, AxiosInstance, InternalAxiosRequestConfig } from 'axios';
import { API_BASE, refreshAccessToken } from '../auth/session';
import { tokenStore } from '../auth/tokenStore';

const api: AxiosInstance = axios.create({ baseURL: API_BASE });

type Retriable = InternalAxiosRequestConfig & { _retry?: boolean };

// A 401 from these means "wrong credentials/link", not "token expired".
const NO_REFRESH = [
  '/auth/login',
  '/auth/refresh',
  '/auth/signup',
  '/auth/forgot-password',
  '/auth/reset-password',
];

api.interceptors.request.use((config) => {
  const token = tokenStore.getAccess();
  if (token && !config.headers.Authorization) {
    config.headers.Authorization = `Bearer ${token}`;
  }
  return config;
});

api.interceptors.response.use(
  (response) => response,
  async (error: AxiosError) => {
    const original = error.config as Retriable | undefined;
    if (error.response?.status !== 401 || !original || original._retry) {
      return Promise.reject(error);
    }
    const url = original.url ?? '';
    if (NO_REFRESH.some((part) => url.includes(part)) || !tokenStore.getRefresh()) {
      return Promise.reject(error);
    }

    original._retry = true;
    const sentHeader = original.headers.get('Authorization');
    const sent = typeof sentHeader === 'string' ? sentHeader.replace(/^Bearer\s+/i, '') : null;
    try {
      const fresh = await refreshAccessToken(sent);
      original.headers.set('Authorization', `Bearer ${fresh}`);
      return api(original);
    } catch {
      return Promise.reject(error);
    }
  }
);

export default api;