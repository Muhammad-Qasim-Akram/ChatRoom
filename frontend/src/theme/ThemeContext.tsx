import React, { createContext, useCallback, useContext, useEffect, useMemo, useState } from 'react';

export type ThemeChoice = 'system' | 'light' | 'dark';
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

const STORAGE_KEY = 'chatroom_theme';

const ThemeContext = createContext<ThemeContextValue | null>(null);

function storedChoice(): ThemeChoice {
  try {
    const value = window.localStorage.getItem(STORAGE_KEY);
    return value === 'light' || value === 'dark' || value === 'system' ? value : 'system';
  } catch {
    return 'system';
  }
}

function systemTheme(): ResolvedTheme {
  return window.matchMedia?.('(prefers-color-scheme: dark)').matches ? 'dark' : 'light';
}

export function ThemeProvider({ children }: { children: React.ReactNode }) {
  const [choice, setChoiceState] = useState<ThemeChoice>(() => storedChoice());
  const [resolvedTheme, setResolvedTheme] = useState<ResolvedTheme>(() =>
    storedChoice() === 'dark' ? 'dark' : storedChoice() === 'light' ? 'light' : systemTheme()
  );

  useEffect(() => {
    const media = window.matchMedia('(prefers-color-scheme: dark)');
    const update = () => {
      setResolvedTheme(choice === 'system' ? (media.matches ? 'dark' : 'light') : choice);
    };
    update();
    media.addEventListener?.('change', update);
    return () => media.removeEventListener?.('change', update);
  }, [choice]);

  const setChoice = useCallback((next: ThemeChoice) => {
    setChoiceState(next);
    try {
      window.localStorage.setItem(STORAGE_KEY, next);
    } catch {
      setChoiceState(next);
    }
  }, []);

  const toggleTheme = useCallback(() => {
    setChoice(resolvedTheme === 'dark' ? 'light' : 'dark');
  }, [resolvedTheme, setChoice]);

  const value = useMemo<ThemeContextValue>(
    () => ({
      choice,
      resolvedTheme,
      theme: resolvedTheme,
      resolved: resolvedTheme,
      setTheme: setChoice,
      setChoice,
      toggleTheme,
    }),
    [choice, resolvedTheme, setChoice, toggleTheme]
  );

  return <ThemeContext.Provider value={value}>{children}</ThemeContext.Provider>;
}

export function useTheme() {
  const ctx = useContext(ThemeContext);
  if (!ctx) throw new Error('useTheme must be used within a ThemeProvider');
  return ctx;
}
