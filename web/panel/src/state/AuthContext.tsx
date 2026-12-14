import { useCallback, useEffect, useMemo, useRef, useState } from 'react';
import type { ReactNode } from 'react';
import { getMe, login as apiLogin, logout as apiLogout } from '../api/authApi';
import { apiClient } from '../api/client';
import { ApiError } from '../lib/errors';
import type { AuthenticatedOperator } from '../api/types';
import { installAudioUnlockListeners } from '../lib/sound';
import { AuthContext } from './useAuth';
import type { AuthStatus, LockReason } from './useAuth';

export interface AuthProviderProps {
  children: ReactNode;
}

const DEFAULT_INACTIVITY_MINUTES = 15;
const ACTIVITY_EVENTS = ['pointerdown', 'keydown', 'touchstart'] as const;
/** Intervallo massimo tra due rinnovi espliciti della sessione su attività locale (piano 032, Q58). */
const MAX_TOUCH_INTERVAL_MS = 60_000;

/** Intervallo minimo tra rinnovi su attività locale: min(1 minuto, inattività / 4). */
function computeTouchIntervalMs(inactivityMinutes: number): number {
  return Math.min(MAX_TOUCH_INTERVAL_MS, (inactivityMinutes * 60_000) / 4);
}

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
        apiClient.resetSessionTracking();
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
    apiClient.resetSessionTracking();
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
      apiClient.resetSessionTracking();
      setOperator(null);
      setStatus('unauthenticated');
      setLockReason(reason);
    }
  }, []);

  const clearLockReason = useCallback(() => {
    setLockReason(null);
  }, []);

  const updateInactivityMinutes = useCallback((minutes: number) => {
    setInactivityMinutes(Math.max(1, Math.trunc(minutes)));
  }, []);

  // Rinnovo esplicito della sessione sull'attività locale (piano 032, Q58): GET /api/auth/me
  // interattivo, al massimo una volta per intervallo; 401 -> login con "Sessione scaduta".
  const touchInFlightRef = useRef(false);
  const lastTouchAttemptAtRef = useRef<number | null>(null);

  const touchSession = useCallback(async () => {
    touchInFlightRef.current = true;
    lastTouchAttemptAtRef.current = Date.now();
    try {
      const session = await getMe();
      if (statusRef.current !== 'authenticated') {
        return;
      }
      setInactivityMinutes(Math.max(1, session.inactivityMinutes));
    } catch (err: unknown) {
      if (err instanceof ApiError && err.status === 401 && statusRef.current === 'authenticated') {
        apiClient.setCsrfToken(null);
        apiClient.resetSessionTracking();
        setOperator(null);
        setStatus('unauthenticated');
        setLockReason('expired');
      }
      // Altri errori (rete): ignorati, il prossimo gesto ritenta dopo l'intervallo.
    } finally {
      touchInFlightRef.current = false;
    }
  }, []);

  // Timer di inattività lato client sincronizzato con inactivityMinutes dal server (SC-14).
  useEffect(() => {
    if (status !== 'authenticated' || inactivityMinutes <= 0) {
      return;
    }

    const timeoutMs = inactivityMinutes * 60_000;
    const touchIntervalMs = computeTouchIntervalMs(inactivityMinutes);
    let timerId: ReturnType<typeof setTimeout> | null = null;

    const maybeTouchSession = () => {
      if (statusRef.current !== 'authenticated' || touchInFlightRef.current) {
        return;
      }
      const lastSeen = Math.max(
        apiClient.getLastInteractiveAt() ?? 0,
        lastTouchAttemptAtRef.current ?? 0,
      );
      if (Date.now() - lastSeen >= touchIntervalMs) {
        void touchSession();
      }
    };

    const resetTimer = () => {
      if (timerId !== null) {
        clearTimeout(timerId);
      }
      timerId = setTimeout(() => {
        void lock('inactivity');
      }, timeoutMs);
    };

    const onActivity = () => {
      resetTimer();
      maybeTouchSession();
    };

    resetTimer();

    for (const eventName of ACTIVITY_EVENTS) {
      window.addEventListener(eventName, onActivity, { passive: true });
    }

    return () => {
      if (timerId !== null) {
        clearTimeout(timerId);
      }
      for (const eventName of ACTIVITY_EVENTS) {
        window.removeEventListener(eventName, onActivity);
      }
    };
  }, [status, inactivityMinutes, lock, touchSession]);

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
