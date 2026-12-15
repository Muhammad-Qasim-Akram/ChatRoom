import React, { createContext, useCallback, useContext, useEffect, useMemo, useState } from 'react';

export type ThemeChoice = 'light' | 'dark';
export type ResolvedTheme = 'light' | 'dark';

interface ThemeContextValue {
  choice: ThemeChoice;
  resolvedTheme: ResolvedTheme;
  theme: ResolvedTheme;
  resolved: ResolvedTheme;
  setTheme: (choice: ThemeChoice) => void;
  setChoice: (choice: ThemeChoice) => void;
  toggleTheme: () => void;
}

const ThemeContext = createContext<ThemeContextValue | null>(null);

function initialTheme(): ResolvedTheme {
  try {
    const saved = window.localStorage.getItem('fh-theme') || window.localStorage.getItem('chatroom_theme');
    if (saved === 'dark' || saved === 'light') return saved;
  } catch {
    return 'light';
  }
  return window.matchMedia?.('(prefers-color-scheme: dark)').matches ? 'dark' : 'light';
}

export function ThemeProvider({ children }: { children: React.ReactNode }) {
  const [resolvedTheme, setResolvedTheme] = useState<ResolvedTheme>(() => initialTheme());

  useEffect(() => {
    document.documentElement.dataset.theme = resolvedTheme;
  }, [resolvedTheme]);

  const setChoice = useCallback((next: ThemeChoice) => {
    setResolvedTheme(next);
    try {
      window.localStorage.setItem('fh-theme', next);
      window.localStorage.setItem('chatroom_theme', next);
    } catch {
      setResolvedTheme(next);
    }
  }, []);

  const toggleTheme = useCallback(() => {
    setResolvedTheme((current) => {
      const next = current === 'dark' ? 'light' : 'dark';
      try {
        window.localStorage.setItem('fh-theme', next);
        window.localStorage.setItem('chatroom_theme', next);
      } catch {
        return next;
      }
      return next;
    });
  }, []);

  const value = useMemo<ThemeContextValue>(
    () => ({
      choice: resolvedTheme,
      resolvedTheme,
      theme: resolvedTheme,
      resolved: resolvedTheme,
      setTheme: setChoice,
      setChoice,
      toggleTheme,
    }),
    [resolvedTheme, setChoice, toggleTheme]
  );

  return <ThemeContext.Provider value={value}>{children}</ThemeContext.Provider>;
}

export function useTheme() {
  const ctx = useContext(ThemeContext);
  if (!ctx) throw new Error('useTheme must be used within a ThemeProvider');
  return ctx;
}
