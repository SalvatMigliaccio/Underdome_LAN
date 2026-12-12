import { useCallback, useEffect, useMemo, useRef, useState } from 'react';
import type { ReactNode } from 'react';
import { getMe, login as apiLogin, logout as apiLogout } from '../api/authApi';
import { apiClient } from '../api/client';
import type { AuthenticatedOperator } from '../api/types';
import { installAudioUnlockListeners } from '../lib/sound';
import { AuthContext } from './useAuth';
import type { AuthStatus, LockReason } from './useAuth';

export interface AuthProviderProps {
  children: ReactNode;
}

const DEFAULT_INACTIVITY_MINUTES = 15;
const ACTIVITY_EVENTS = ['pointerdown', 'keydown', 'touchstart'] as const;

export function AuthProvider({ children }: AuthProviderProps) {
  const [status, setStatus] = useState<AuthStatus>('loading');
  const [operator, setOperator] = useState<AuthenticatedOperator | null>(null);
  const [inactivityMinutes, setInactivityMinutes] = useState<number>(DEFAULT_INACTIVITY_MINUTES);
  const [lockReason, setLockReason] = useState<LockReason>(null);

  const statusRef = useRef<AuthStatus>(status);
  useEffect(() => {
    statusRef.current = status;
  }, [status]);

  // Sblocca AudioContext al primo gesto utente sul tablet/smartphone (PN-02).
  useEffect(() => installAudioUnlockListeners(), []);

  // Qualunque 401 da API riporta immediatamente al login (SC-14).
  useEffect(() => {
    apiClient.setUnauthorizedHandler(() => {
      if (statusRef.current === 'authenticated') {
        setOperator(null);
        setStatus('unauthenticated');
        setLockReason('expired');
      }
    });
    return () => {
      apiClient.setUnauthorizedHandler(null);
    };
  }, []);

  // Verifica sessione iniziale tramite GET /api/auth/me.
  useEffect(() => {
    const controller = new AbortController();
    let cancelled = false;

    void getMe(controller.signal)
      .then((session) => {
        if (cancelled) {
          return;
        }
        setOperator(session.operator);
        setInactivityMinutes(Math.max(1, session.inactivityMinutes));
        setLockReason(null);
        setStatus('authenticated');
      })
      .catch(() => {
        if (cancelled) {
          return;
        }
        setOperator(null);
        setStatus('unauthenticated');
      });

    return () => {
      cancelled = true;
      controller.abort();
    };
  }, []);

  const login = useCallback(async (operatorId: string, pin: string) => {
    const session = await apiLogin(operatorId, pin);
    setOperator(session.operator);
    setInactivityMinutes(Math.max(1, session.inactivityMinutes));
    setLockReason(null);
    setStatus('authenticated');
  }, []);

  const lock = useCallback(async (reason: 'inactivity' | 'manual' = 'manual') => {
    try {
      await apiLogout();
    } catch {
      // Anche in caso di sessione gia' scaduta o rete assente, la UI blocca subito la vista.
    } finally {
      setOperator(null);
      setStatus('unauthenticated');
      setLockReason(reason === 'inactivity' ? 'inactivity' : 'inactivity');
    }
  }, []);

  const clearLockReason = useCallback(() => {
    setLockReason(null);
  }, []);

  const updateInactivityMinutes = useCallback((minutes: number) => {
    setInactivityMinutes(Math.max(1, Math.trunc(minutes)));
  }, []);

  // Timer di inattività lato client sincronizzato con inactivityMinutes dal server (SC-14).
  useEffect(() => {
    if (status !== 'authenticated' || inactivityMinutes <= 0) {
      return;
    }

    const timeoutMs = inactivityMinutes * 60_000;
    let timerId: ReturnType<typeof setTimeout> | null = null;

    const resetTimer = () => {
      if (timerId !== null) {
        clearTimeout(timerId);
      }
      timerId = setTimeout(() => {
        void lock('inactivity');
      }, timeoutMs);
    };

    resetTimer();

    for (const eventName of ACTIVITY_EVENTS) {
      window.addEventListener(eventName, resetTimer, { passive: true });
    }

    return () => {
      if (timerId !== null) {
        clearTimeout(timerId);
      }
      for (const eventName of ACTIVITY_EVENTS) {
        window.removeEventListener(eventName, resetTimer);
      }
    };
  }, [status, inactivityMinutes, lock]);

  const value = useMemo(
    () => ({
      status,
      operator,
      inactivityMinutes,
      lockReason,
      login,
      lock,
      clearLockReason,
      setInactivityMinutes: updateInactivityMinutes,
    }),
    [
      status,
      operator,
      inactivityMinutes,
      lockReason,
      login,
      lock,
      clearLockReason,
      updateInactivityMinutes,
    ],
  );

  return <AuthContext.Provider value={value}>{children}</AuthContext.Provider>;
}
