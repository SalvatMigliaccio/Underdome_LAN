// Contesti della navigazione: il controllore unico e l'ambito corrente (piano 059, par. 5.4).
import { createContext } from 'react';
import { ROOT_SCOPE, type NavigationController } from './navigationController';

export const NavigationContext = createContext<NavigationController | null>(null);

export const ScopeContext = createContext<string>(ROOT_SCOPE);
