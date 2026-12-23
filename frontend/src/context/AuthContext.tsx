import React, { createContext, useCallback, useContext, useEffect, useRef, useState } from 'react';
import axios from 'axios';
import { getProfile, logoutUser } from '../api/auth';
import { clearAvatarUrlCache } from '../api/avatarUrls';
import { tokenStore } from '../auth/tokenStore';
import { jwtExpiresAt, refreshAccessToken } from '../auth/session';
import type { UserResponse } from '../types';

interface AuthContextValue {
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
  sessionExpired: boolean;
  clearSession: () => void;
}

const AuthContext = createContext<AuthContextValue | null>(null);

export function AuthProvider({ children }: { children: React.ReactNode }) {
  const [user, setUser] = useState<UserResponse | null>(() => tokenStore.getUser());
  const [accessToken, setAccessToken] = useState<string | null>(() => tokenStore.getAccess());
  const [logoutError, setLogoutError] = useState<string | null>(null);
  const [sessionExpired, setSessionExpired] = useState(false);
  const [loading, setLoading] = useState(true);
  const validatedUserRef = useRef<number | null>(null);

  const syncFromStore = useCallback(() => {
    const nextAccess = tokenStore.getAccess();
    const nextUser = tokenStore.getUser();
    setAccessToken(nextAccess);
    setUser(nextUser && nextAccess ? nextUser : null);
    if (nextAccess && nextUser) setSessionExpired(false);
  }, []);

  useEffect(() => {
    syncFromStore();
    const timer = window.setTimeout(() => setLoading(false), 600);
    const unsubscribe = tokenStore.subscribe((event) => {
      if (event === 'expired') {
        setUser(null);
        setAccessToken(null);
        setSessionExpired(true);
        validatedUserRef.current = null;
        return;
      }
      syncFromStore();
    });
    return () => {
      window.clearTimeout(timer);
      unsubscribe();
    };
  }, [syncFromStore]);

  useEffect(() => {
    clearAvatarUrlCache();
  }, [user?.id]);

  useEffect(() => {
    if (!user || !accessToken || validatedUserRef.current === user.id) return;
    validatedUserRef.current = user.id;
    let cancelled = false;
    getProfile(accessToken)
      .then((res) => {
        if (cancelled) return;
        tokenStore.setUser(res.data);
        setUser(res.data);
      })
      .catch((error: unknown) => {
        validatedUserRef.current = null;
        if (axios.isAxiosError(error) && error.response?.status === 401 && !tokenStore.getRefresh()) {
          setUser(null);
          setAccessToken(null);
        }
      });
    return () => {
      cancelled = true;
    };
  }, [accessToken, user?.id]);

  useEffect(() => {
    if (!accessToken) return;
    const expiresAt = jwtExpiresAt(accessToken);
    if (!expiresAt) return;

    let timer: number | undefined;
    const refresh = () => {
      void refreshAccessToken(accessToken).catch(() => undefined);
    };
    const schedule = () => {
      if (timer !== undefined) window.clearTimeout(timer);
      const delay = Math.max(5000, expiresAt - Date.now() - 90000);
      timer = window.setTimeout(refresh, delay);
    };
    const onVisibilityChange = () => {
      if (!document.hidden && expiresAt - Date.now() < 60000) refresh();
    };

    schedule();
    document.addEventListener('visibilitychange', onVisibilityChange);
    return () => {
      if (timer !== undefined) window.clearTimeout(timer);
      document.removeEventListener('visibilitychange', onVisibilityChange);
    };
  }, [accessToken]);

  const login = useCallback(
    (userData: UserResponse, tokens: { access: string; refresh: string }, rememberMe = true) => {
      setLogoutError(null);
      setSessionExpired(false);
      validatedUserRef.current = null;
      tokenStore.setSession(tokens.access, tokens.refresh, userData, rememberMe);
      setAccessToken(tokens.access);
      setUser(userData);
    },
    []
  );

  const clearSession = useCallback(() => {
    tokenStore.clear();
    setUser(null);
    setAccessToken(null);
    setSessionExpired(false);
    validatedUserRef.current = null;
  }, []);

  const logout = useCallback(async () => {
    const refreshToken = tokenStore.getRefresh();
    let warning: string | null = null;
    if (refreshToken) {
      try {
        await logoutUser(refreshToken);
      } catch (error) {
        const status = axios.isAxiosError(error) ? error.response?.status : undefined;
        if (status !== 401) {
          warning =
            'You are signed out on this device, but the server could not confirm refresh-token revocation.';
        }
      }
    }
    tokenStore.clear();
    setUser(null);
    setAccessToken(null);
    setSessionExpired(false);
    setLogoutError(warning);
    validatedUserRef.current = null;
  }, []);

  return (
    <AuthContext.Provider
      value={{
        user,
        accessToken,
        login,
        logout,
        logoutError,
        loading,
        sessionExpired,
        clearSession,
      }}
    >
      {children}
    </AuthContext.Provider>
  );
}

export function useAuth() {
  const ctx = useContext(AuthContext);
  if (!ctx) throw new Error('useAuth must be used within an AuthProvider');
  return ctx;
}
