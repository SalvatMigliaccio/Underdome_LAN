import { act, render } from '@testing-library/react';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import type { ForegroundChangedMessage } from '../bridge/protocol';
import { fakePad } from '../test/fakeGamepad';
import type { NavAction } from './actions';
import { useControllerNavigation } from './useControllerNavigation';
import { usePause } from './usePause';

const A = 0;

function foreground(
  gameInForeground: boolean,
  shellInForeground = !gameInForeground,
): ForegroundChangedMessage {
  return { type: 'foregroundChanged', gameInForeground, shellInForeground, catalogItemId: null };
}

interface HarnessProps {
  fg: ForegroundChangedMessage | null;
  getGamepads: () => readonly (Gamepad | null)[];
  actions: NavAction[];
  excluded?: readonly string[];
}

function Harness({ fg, getGamepads, actions, excluded = [] }: HarnessProps) {
  const paused = usePause(fg);
  useControllerNavigation({
    paused,
    excludedDevices: excluded,
    getGamepads,
    onAction: (a) => {
      actions.push(a);
      return true;
    },
    onGesture: () => undefined,
  });
  return null;
}

beforeEach(() => {
  vi.useFakeTimers({
    toFake: [
      'requestAnimationFrame',
      'cancelAnimationFrame',
      'setTimeout',
      'clearTimeout',
      'performance',
    ],
  });
});

afterEach(() => {
  vi.useRealTimers();
  document.documentElement.classList.remove('ud-paused');
});

describe('FE-04 / NF-03 pausa con il gioco in primo piano', () => {
  it('gioco in primo piano per 1 s: nessuna chiamata a getGamepads e classe ud-paused sulla radice', () => {
    const getGamepads = vi.fn(() => [fakePad()]);
    const actions: NavAction[] = [];
    render(<Harness fg={foreground(true)} getGamepads={getGamepads} actions={actions} />);
    act(() => {
      vi.advanceTimersByTime(1000);
    });
    expect(getGamepads).not.toHaveBeenCalled();
    expect(document.documentElement.classList.contains('ud-paused')).toBe(true);
  });

  it('shell non in primo piano (altra app) vale come pausa; senza foreground no', () => {
    const getGamepads = vi.fn(() => []);
    const { rerender } = render(<Harness fg={null} getGamepads={getGamepads} actions={[]} />);
    act(() => {
      vi.advanceTimersByTime(100);
    });
    expect(getGamepads).toHaveBeenCalled();
    expect(document.documentElement.classList.contains('ud-paused')).toBe(false);
    rerender(<Harness fg={foreground(false, false)} getGamepads={getGamepads} actions={[]} />);
    getGamepads.mockClear();
    act(() => {
      vi.advanceTimersByTime(1000);
    });
    expect(getGamepads).not.toHaveBeenCalled();
    expect(document.documentElement.classList.contains('ud-paused')).toBe(true);
  });

  it('documento nascosto vale come pausa', () => {
    const getGamepads = vi.fn(() => []);
    const visibility = vi.spyOn(document, 'visibilityState', 'get').mockReturnValue('hidden');
    render(<Harness fg={null} getGamepads={getGamepads} actions={[]} />);
    act(() => {
      vi.advanceTimersByTime(500);
    });
    expect(getGamepads).not.toHaveBeenCalled();
    visibility.mockReturnValue('visible');
    act(() => {
      document.dispatchEvent(new Event('visibilitychange'));
    });
    act(() => {
      vi.advanceTimersByTime(100);
    });
    expect(getGamepads).toHaveBeenCalled();
  });

  it('in pausa la tastiera è ignorata (nessun preventDefault, nessuna azione)', () => {
    const actions: NavAction[] = [];
    render(<Harness fg={foreground(true)} getGamepads={() => []} actions={actions} />);
    const event = new KeyboardEvent('keydown', { key: 'ArrowDown', cancelable: true });
    window.dispatchEvent(event);
    expect(event.defaultPrevented).toBe(false);
    expect(actions).toEqual([]);
  });

  it('ripresa con A già premuto: nessuna azione finché non viene rilasciato, poi 1 confirm', () => {
    let pressed: number[] = [A];
    const getGamepads = vi.fn(() => [fakePad({ pressed })]);
    const actions: NavAction[] = [];
    const { rerender } = render(
      <Harness fg={foreground(true)} getGamepads={getGamepads} actions={actions} />,
    );
    act(() => {
      vi.advanceTimersByTime(500);
    });
    rerender(<Harness fg={foreground(false)} getGamepads={getGamepads} actions={actions} />);
    act(() => {
      vi.advanceTimersByTime(1000);
    });
    expect(getGamepads).toHaveBeenCalled();
    expect(actions).toEqual([]);
    expect(document.documentElement.classList.contains('ud-paused')).toBe(false);
    pressed = [];
    act(() => {
      vi.advanceTimersByTime(100);
    });
    pressed = [A];
    act(() => {
      vi.advanceTimersByTime(500);
    });
    expect(actions).toEqual(['confirm']);
  });
});

describe('FE-05 / FE-07 ciclo del controller', () => {
  it('croce tenuta: azioni dal ciclo requestAnimationFrame con ripetizione', () => {
    let pressed: number[] = [];
    const actions: NavAction[] = [];
    render(<Harness fg={null} getGamepads={() => [fakePad({ pressed })]} actions={actions} />);
    act(() => {
      vi.advanceTimersByTime(50);
    });
    pressed = [13];
    act(() => {
      vi.advanceTimersByTime(600);
    });
    // 1 alla pressione (~64 ms), poi a ~464 e ~584 ms; la successiva (~704 ms) è oltre i 650 ms.
    expect(actions).toEqual(['down', 'down', 'down']);
  });

  it('il volante escluso dal profilo non produce azioni', () => {
    let pressed: number[] = [];
    const actions: NavAction[] = [];
    render(
      <Harness
        fg={null}
        excluded={['fanatec']}
        getGamepads={() => [fakePad({ id: 'Fanatec ClubSport (Vendor: 0eb7)', pressed })]}
        actions={actions}
      />,
    );
    act(() => {
      vi.advanceTimersByTime(50);
    });
    pressed = [A, 13];
    act(() => {
      vi.advanceTimersByTime(1000);
    });
    expect(actions).toEqual([]);
  });
});
