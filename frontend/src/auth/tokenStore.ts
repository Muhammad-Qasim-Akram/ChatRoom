import type { UserResponse } from '../types';

const ACCESS = 'access_token';
const REFRESH = 'refresh_token';
const USER = 'user';

export type StoreEvent = 'change' | 'expired';
type Listener = (event: StoreEvent) => void;
const listeners = new Set<Listener>();

function emit(event: StoreEvent) {
  listeners.forEach((listener) => listener(event));
}

function holder(): Storage | null {
  try {
    if (localStorage.getItem(REFRESH) || localStorage.getItem(ACCESS)) return localStorage;
    if (sessionStorage.getItem(REFRESH) || sessionStorage.getItem(ACCESS)) return sessionStorage;
  } catch {
    /* storage unavailable */
  }
  return null;
}

export const tokenStore = {
  getAccess(): string | null {
    return holder()?.getItem(ACCESS) ?? null;
  },
  getRefresh(): string | null {
    return holder()?.getItem(REFRESH) ?? null;
  },
  getUser(): UserResponse | null {
    try {
      const raw = holder()?.getItem(USER);
      return raw ? (JSON.parse(raw) as UserResponse) : null;
    } catch {
      return null;
    }
  },
  setSession(access: string, refresh: string, user: UserResponse, remember: boolean) {
    const target = remember ? localStorage : sessionStorage;
    const other = remember ? sessionStorage : localStorage;
    target.setItem(ACCESS, access);
    target.setItem(REFRESH, refresh);
    target.setItem(USER, JSON.stringify(user));
    other.removeItem(ACCESS);
    other.removeItem(REFRESH);
    other.removeItem(USER);
    emit('change');
  },
  setTokens(access: string, refresh: string) {
    const target = holder() ?? localStorage;
    target.setItem(ACCESS, access);
    target.setItem(REFRESH, refresh);
    emit('change');
  },
  setUser(user: UserResponse) {
    const target = holder();
    if (!target) return;
    target.setItem(USER, JSON.stringify(user));
    emit('change');
  },
  clear(reason?: 'expired') {
    for (const storage of [localStorage, sessionStorage]) {
      try {
        storage.removeItem(ACCESS);
        storage.removeItem(REFRESH);
        storage.removeItem(USER);
      } catch {
        //this is just for the  u know what ignore it 
      }
    }
    emit(reason === 'expired' ? 'expired' : 'change');
  },
  subscribe(listener: Listener): () => void {
    listeners.add(listener);
    return () => {
      listeners.delete(listener);
    };
  },
};

// Another tab logged in/out or refreshed: tell this tab.
window.addEventListener('storage', (event) => {
  if (event.key === null || event.key === ACCESS || event.key === REFRESH || event.key === USER) {
    emit('change');
  }
});