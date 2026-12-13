import React, { createContext, useContext, useState, useEffect } from 'react';
import { getProfile, logoutUser } from '../api/auth';
import type { UserResponse } from '../types';

const AuthContext = createContext<{
  user: UserResponse | null;
  accessToken: string | null;
  login: (
    userData: UserResponse,
    tokens: { access: string; refresh: string },
    rememberMe?: boolean
  ) => void;
  logout: () => Promise<void>;
  logoutError: string | null;
  loading: boolean;
} | null>(null);

export function AuthProvider({ children }: { children: React.ReactNode }) {
  const [user, setUser] = useState<UserResponse | null>(null);
  const [accessToken, setAccessToken] = useState<string | null>(null);
  const [logoutError, setLogoutError] = useState<string | null>(null);
  const [loading, setLoading] = useState(true);

  useEffect(() => {
    for (const storage of [localStorage, sessionStorage]) {
      const savedToken = storage.getItem('access_token');
      const savedUser = storage.getItem('user');

      if (!savedToken || !savedUser) {
        storage.removeItem('access_token');
        storage.removeItem('refresh_token');
        storage.removeItem('user');
        continue;
      }

      try {
        setAccessToken(savedToken);
        setUser(JSON.parse(savedUser) as UserResponse);
        break;
      } catch {
        storage.removeItem('access_token');
        storage.removeItem('refresh_token');
        storage.removeItem('user');
      }
    }

    setLoading(false);
  }, []);

  // Access tokens are short-lived (15 min); api.ts rotates them on 401 and
  // notifies us so React state (and WebSocket reconnects) use the new pair.
  useEffect(() => {
    const onRefreshed = (e: Event) => {
      const detail = (e as CustomEvent<{ access: string }>).detail;
      if (detail?.access) setAccessToken(detail.access);
    };
    const onExpired = () => {
      setUser(null);
      setAccessToken(null);
      for (const storage of [localStorage, sessionStorage]) {
        storage.removeItem('access_token');
        storage.removeItem('refresh_token');
        storage.removeItem('user');
      }
    };
    window.addEventListener('chatroom:tokens-refreshed', onRefreshed);
    window.addEventListener('chatroom:session-expired', onExpired);
    return () => {
      window.removeEventListener('chatroom:tokens-refreshed', onRefreshed);
      window.removeEventListener('chatroom:session-expired', onExpired);
    };
  }, []);

  // Revalidate the restored session against the server. An expired access
  // token triggers the api.ts refresh flow; if the refresh token is also
  // dead, `session-expired` clears us. Transient network errors keep the
  // optimistic session.
  useEffect(() => {
    if (!accessToken) return;
    let cancelled = false;
    getProfile()
      .then((res) => {
        if (cancelled) return;
        setUser(res.data);
        const storage = localStorage.getItem('access_token') ? localStorage : sessionStorage;
        storage.setItem('user', JSON.stringify(res.data));
      })
      .catch(() => {
        // Intentionally ignored: 401-final handled by session-expired event.
      });
    return () => {
      cancelled = true;
    };
    // Only on mount/login changes, not on every tokens-refreshed update.
  }, [user?.id]);

  const login = (
    userData: UserResponse,
    tokens: { access: string; refresh: string },
    rememberMe = true
  ) => {
    setLogoutError(null);
    setUser(userData);
    setAccessToken(tokens.access);

    const storage = rememberMe ? localStorage : sessionStorage;
    const otherStorage = rememberMe ? sessionStorage : localStorage;
    storage.setItem('access_token', tokens.access);
    storage.setItem('refresh_token', tokens.refresh);
    storage.setItem('user', JSON.stringify(userData));
    otherStorage.removeItem('access_token');
    otherStorage.removeItem('refresh_token');
    otherStorage.removeItem('user');
  };

  const logout = async () => {
    const refreshToken = localStorage.getItem('refresh_token') ||
      sessionStorage.getItem('refresh_token');

    try {
      if (refreshToken) await logoutUser(refreshToken);
      setLogoutError(null);
    } catch {
      setLogoutError(
        'You are signed out on this device, but the server could not confirm refresh-token revocation.'
      );
    } finally {
      setUser(null);
      setAccessToken(null);
      for (const storage of [localStorage, sessionStorage]) {
        storage.removeItem('access_token');
        storage.removeItem('refresh_token');
        storage.removeItem('user');
      }
    }
  };

  return (
    <AuthContext.Provider value={{ user, accessToken, login, logout, logoutError, loading }}>
      {children}
    </AuthContext.Provider>
  );
}

export function useAuth() {
  const ctx = useContext(AuthContext);
  if (!ctx) throw new Error('useAuth must be used within an AuthProvider');
  return ctx;
}
