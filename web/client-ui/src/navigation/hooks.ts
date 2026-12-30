// Hook per le schermate: elementi navigabili, ambiti modali, gestori di "indietro" e "menu" (piano 059, par. 5.4).
// Req: FE-05, FE-06
import {
  useContext,
  useEffect,
  useLayoutEffect,
  useRef,
  useState,
  useSyncExternalStore,
} from 'react';
import { NavigationContext, ScopeContext } from './context';
import type { HandledAction, NavigationController } from './navigationController';

function useController(): NavigationController {
  const controller = useContext(NavigationContext);
  if (controller === null) {
    throw new Error('useFocusable/useNavAction/useNavigationScope richiedono NavigationProvider');
  }
  return controller;
}

export interface FocusableOptions {
  id: string;
  section: string;
  disabled?: boolean;
  onConfirm: () => void;
  autoFocus?: boolean;
}

export interface FocusableResult<T extends HTMLElement> {
  ref: (element: T | null) => void;
  focused: boolean;
}

/**
 * Registra un elemento navigabile. Il focus è il focus DOM vero; l'elemento a fuoco porta `data-focused`.
 * Mouse sopra = focus, clic = conferma (FE-06): l'elemento deve essere un `button` vero.
 */
export function useFocusable<T extends HTMLElement = HTMLButtonElement>(
  options: FocusableOptions,
): FocusableResult<T> {
  const controller = useController();
  const scope = useContext(ScopeContext);
  const [element, setElement] = useState<T | null>(null);
  const { id, section } = options;
  const autoFocus = options.autoFocus === true;

  const latest = useRef(options);
  useLayoutEffect(() => {
    latest.current = options;
  });

  useEffect(() => {
    if (element === null) {
      return;
    }
    const unregister = controller.register({
      id,
      section,
      scope,
      element,
      autoFocus,
      isDisabled: () => latest.current.disabled === true,
      confirm: () => {
        latest.current.onConfirm();
      },
    });
    const onMouseEnter = () => {
      controller.hover(id);
    };
    const onClick = () => {
      controller.click(id);
    };
    const onFocus = () => {
      controller.domFocused(id);
    };
    element.addEventListener('mouseenter', onMouseEnter);
    element.addEventListener('click', onClick);
    element.addEventListener('focus', onFocus);
    return () => {
      element.removeEventListener('mouseenter', onMouseEnter);
      element.removeEventListener('click', onClick);
      element.removeEventListener('focus', onFocus);
      unregister();
    };
  }, [controller, element, id, section, scope, autoFocus]);

  const focused = useSyncExternalStore(
    controller.subscribe,
    () => controller.getFocusedId() === id && element !== null,
  );

  return { ref: setElement, focused };
}

/**
 * Apre un ambito modale finché il componente è montato: la navigazione resta dentro e alla chiusura il focus
 * torna all'elemento precedente. Gli elementi dell'ambito vanno resi dentro `<NavigationScope id>`.
 */
export function useNavigationScope(id: string): void {
  const controller = useController();
  useEffect(() => {
    controller.pushScope(id);
    return () => {
      controller.popScope(id);
    };
  }, [controller, id]);
}

/** Gestore di `back` o `menu` per l'ambito corrente; vince l'ultimo registrato nell'ambito più in alto. */
export function useNavAction(action: HandledAction, handler: () => void, enabled = true): void {
  const controller = useController();
  const scope = useContext(ScopeContext);
  const latest = useRef(handler);
  useLayoutEffect(() => {
    latest.current = handler;
  });
  useEffect(() => {
    if (!enabled) {
      return;
    }
    return controller.registerHandler(scope, action, () => {
      latest.current();
    });
  }, [controller, scope, action, enabled]);
}
