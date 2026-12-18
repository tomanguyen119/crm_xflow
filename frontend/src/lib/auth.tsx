import { createContext, useCallback, useContext, useEffect, useMemo, useState, type ReactNode } from 'react';
import { useQueryClient } from '@tanstack/react-query';
import { api } from './api';
import { hasPermission, type PermissionRequirement } from './permissions';
import type { CurrentUser, LoginResponse } from '@/types/auth';
import i18n, { LANG_KEY, type Lang } from '@/i18n';

interface AuthState {
  user: CurrentUser | null;
  initializing: boolean;
  login: (email: string, password: string, totpCode?: string) => Promise<{ requiresTwoFactor: boolean }>;
  logout: () => Promise<void>;
  reloadUser: () => Promise<void>;
  can: (required: PermissionRequirement) => boolean;
  setLanguage: (lang: Lang) => Promise<void>;
}

const AuthContext = createContext<AuthState | null>(null);

function applyLanguage(lang: Lang) {
  localStorage.setItem(LANG_KEY, lang);
  void i18n.changeLanguage(lang);
}

export function AuthProvider({ children }: { children: ReactNode }) {
  const [user, setUser] = useState<CurrentUser | null>(null);
  const [initializing, setInitializing] = useState(true);
  const qc = useQueryClient();

  const adoptUser = useCallback((u: CurrentUser) => {
    setUser(u);
    const explicit = localStorage.getItem(LANG_KEY) as Lang | null;
    const pref = u.preferredLanguage === 'en' ? 'en' : u.preferredLanguage === 'vi' ? 'vi' : null;
    if (explicit && pref && explicit !== pref) {
      // the user picked a language before signing in: keep it and sync it to the profile
      void api.put('auth/me/language', { language: explicit }).catch(() => undefined);
    } else if (pref) applyLanguage(pref);
  }, []);

  useEffect(() => {
    const off = api.onAuthFailure(() => {
      setUser(null);
      qc.clear();
    });
    (async () => {
      try {
        if (api.getRefreshToken() && (await api.refresh())) {
          adoptUser(await api.get<CurrentUser>('auth/me'));
        }
      } catch {
        api.clearTokens();
      } finally {
        setInitializing(false);
      }
    })();
    return off;
  }, [adoptUser, qc]);

  const login = useCallback(
    async (email: string, password: string, totpCode?: string) => {
      const res = await api.post<LoginResponse>('auth/login', { email, password, totpCode: totpCode || undefined }, { anonymous: true });
      if (res.requiresTwoFactor && !res.accessToken) return { requiresTwoFactor: true };
      if (!res.accessToken || !res.refreshToken) throw new Error('Invalid login response');
      api.setTokens({ accessToken: res.accessToken, refreshToken: res.refreshToken });
      adoptUser(res.user ?? (await api.get<CurrentUser>('auth/me')));
      return { requiresTwoFactor: false };
    },
    [adoptUser],
  );

  const logout = useCallback(async () => {
    const refreshToken = api.getRefreshToken();
    try {
      if (refreshToken) await api.post('auth/logout', { refreshToken });
    } catch {
      /* ignore network errors on logout */
    }
    api.clearTokens();
    setUser(null);
    qc.clear();
  }, [qc]);

  const reloadUser = useCallback(async () => {
    setUser(await api.get<CurrentUser>('auth/me'));
  }, []);

  const setLanguage = useCallback(
    async (lang: Lang) => {
      applyLanguage(lang);
      if (user) {
        await api.put('auth/me/language', { language: lang });
        setUser({ ...user, preferredLanguage: lang });
      }
    },
    [user],
  );

  const can = useCallback((required: PermissionRequirement) => hasPermission(user?.permissions, required), [user]);

  const value = useMemo(() => ({ user, initializing, login, logout, reloadUser, can, setLanguage }), [user, initializing, login, logout, reloadUser, can, setLanguage]);
  return <AuthContext.Provider value={value}>{children}</AuthContext.Provider>;
}

export function useAuth(): AuthState {
  const ctx = useContext(AuthContext);
  if (!ctx) throw new Error('useAuth must be used within AuthProvider');
  return ctx;
}

export function useCan() {
  return useAuth().can;
}
