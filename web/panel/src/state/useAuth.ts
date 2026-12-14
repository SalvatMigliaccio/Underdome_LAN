import { createContext, useContext } from 'react';
import type { AuthenticatedOperator } from '../api/types';

export type AuthStatus = 'loading' | 'unauthenticated' | 'authenticated';
export type LockReason = 'inactivity' | 'manual' | 'expired' | null;

export interface AuthContextValue {
  status: AuthStatus;
  operator: AuthenticatedOperator | null;
  inactivityMinutes: number;
  lockReason: LockReason;
  login: (operatorId: string, pin: string) => Promise<void>;
  lock: (reason?: 'inactivity' | 'manual') => Promise<void>;
  clearLockReason: () => void;
  setInactivityMinutes?: (minutes: number) => void;
}

export const AuthContext = createContext<AuthContextValue | null>(null);

export function useAuth(): AuthContextValue {
  const ctx = useContext(AuthContext);
  if (ctx === null) {
    throw new Error('useAuth deve essere usato dentro AuthProvider');
  }
  return ctx;
}
