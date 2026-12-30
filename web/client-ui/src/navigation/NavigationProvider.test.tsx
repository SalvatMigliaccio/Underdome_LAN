import { act, fireEvent, render, screen } from '@testing-library/react';
import { StrictMode, useState } from 'react';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import type { UiSound, UiSounds } from '../audio/uiSounds';
import { useFocusable, useNavAction } from './hooks';
import { NavigationProvider, NavigationScope } from './NavigationProvider';

interface ItemProps {
  id: string;
  section: string;
  rect: readonly [number, number, number, number];
  onConfirm?: () => void;
  /** Diventa `autoFocus` di useFocusable (nome diverso per la regola jsx-a11y/no-autofocus). */
  initial?: boolean;
}

function Item({ id, section, rect, onConfirm, initial }: ItemProps) {
  const { ref, focused } = useFocusable({
    id,
    section,
    onConfirm: onConfirm ?? (() => undefined),
    ...(initial === undefined ? {} : { autoFocus: initial }),
  });
  return (
    <button
      ref={ref}
      type="button"
      data-testid={id}
      data-rect={rect.join(',')}
      data-is-focused={String(focused)}
    >
      {id}
    </button>
  );
}

/** Griglia 4×2 (sezione "games") e barra di 2 pulsanti sopra (sezione "tabs"). */
function Grid({ onConfirm }: { onConfirm?: (id: string) => void }) {
  const items = [];
  for (let row = 0; row < 2; row++) {
    for (let col = 0; col < 4; col++) {
      const id = `g${String(row + 1)}${String(col + 1)}`;
      items.push(
        <Item
          key={id}
          id={id}
          section="games"
          rect={[col * 220, 100 + row * 120, 200, 100]}
          onConfirm={() => onConfirm?.(id)}
          initial={id === 'g11'}
        />,
      );
    }
  }
  return (
    <>
      {items}
      <Item id="t1" section="tabs" rect={[0, 0, 100, 50]} />
      <Item id="t2" section="tabs" rect={[120, 0, 100, 50]} />
    </>
  );
}

function spySounds(): UiSounds & { played: UiSound[] } {
  const played: UiSound[] = [];
  return {
    played,
    play: (s) => {
      played.push(s);
    },
    unlock: vi.fn(),
  };
}

const flush = () =>
  act(async () => {
    await Promise.resolve();
    await Promise.resolve();
  });

function renderNav(ui: React.ReactNode, sounds = spySounds(), paused = false) {
  const result = render(
    <NavigationProvider paused={paused} excludedDevices={[]} sounds={sounds} getGamepads={() => []}>
      {ui}
    </NavigationProvider>,
  );
  return { ...result, sounds };
}

function focusedIds(): string[] {
  return Array.from(document.querySelectorAll<HTMLElement>('[data-focused="true"]')).map(
    (e) => e.dataset.testid ?? '',
  );
}

const key = (k: string) => fireEvent.keyDown(window, { key: k });

beforeEach(() => {
  vi.spyOn(HTMLElement.prototype, 'getBoundingClientRect').mockImplementation(function (
    this: HTMLElement,
  ) {
    const [left = 0, top = 0, width = 0, height = 0] = (this.dataset.rect ?? '0,0,0,0')
      .split(',')
      .map(Number);
    return {
      left,
      top,
      width,
      height,
      x: left,
      y: top,
      right: left + width,
      bottom: top + height,
      toJSON: () => ({}),
    };
  });
});

afterEach(() => {
  vi.restoreAllMocks();
});

describe('FE-05 focus unico e visibile', () => {
  it('all’avvio il focus va all’elemento autoFocus, con focus DOM e data-focused', async () => {
    renderNav(<Grid />);
    await flush();
    expect(focusedIds()).toEqual(['g11']);
    expect(document.activeElement).toBe(screen.getByTestId('g11'));
    expect(screen.getByTestId('g11')).toHaveAttribute('data-is-focused', 'true');
  });

  it('un solo elemento ha data-focused dopo ogni spostamento', async () => {
    renderNav(<Grid />);
    await flush();
    for (const k of ['ArrowRight', 'ArrowDown', 'ArrowLeft', 'ArrowUp', 'ArrowRight']) {
      act(() => {
        key(k);
      });
      expect(focusedIds()).toHaveLength(1);
    }
    expect(focusedIds()).toEqual(['g12']);
    expect(screen.getByTestId('g11')).toHaveAttribute('data-is-focused', 'false');
  });
});

describe('FE-05 con StrictMode (effetti doppi)', () => {
  it('focus unico e navigazione funzionano anche con registrazioni ripetute', async () => {
    render(
      <StrictMode>
        <NavigationProvider
          paused={false}
          excludedDevices={[]}
          sounds={spySounds()}
          getGamepads={() => []}
        >
          <Grid />
        </NavigationProvider>
      </StrictMode>,
    );
    await flush();
    expect(focusedIds()).toEqual(['g11']);
    act(() => {
      key('ArrowDown');
    });
    expect(focusedIds()).toEqual(['g21']);
  });
});

describe('FE-06 tastiera e mouse in parallelo', () => {
  it('frecce, Invio, Esc e PagGiù producono le azioni corrispondenti', async () => {
    const confirmed: string[] = [];
    const back = vi.fn();
    function Screen() {
      useNavAction('back', back);
      return <Grid onConfirm={(id) => confirmed.push(id)} />;
    }
    renderNav(<Screen />);
    await flush();
    act(() => {
      key('ArrowRight');
    });
    expect(focusedIds()).toEqual(['g12']);
    act(() => {
      key('Enter');
    });
    expect(confirmed).toEqual(['g12']);
    act(() => {
      key('Escape');
    });
    expect(back).toHaveBeenCalledTimes(1);
    act(() => {
      key('PageDown');
    });
    expect(focusedIds()).toEqual(['t1']);
    act(() => {
      key('PageUp');
    });
    expect(focusedIds()).toEqual(['g12']);
  });

  it('i tasti della navigazione chiamano preventDefault, gli altri no', async () => {
    renderNav(<Grid />);
    await flush();
    expect(fireEvent.keyDown(window, { key: 'ArrowDown' })).toBe(false);
    expect(fireEvent.keyDown(window, { key: 'a' })).toBe(true);
  });

  it('passare col mouse dà il focus, il clic conferma quel pulsante', async () => {
    const confirmed: string[] = [];
    renderNav(<Grid onConfirm={(id) => confirmed.push(id)} />);
    await flush();
    const target = screen.getByTestId('g23');
    fireEvent.mouseEnter(target);
    expect(focusedIds()).toEqual(['g23']);
    expect(document.activeElement).toBe(target);
    fireEvent.click(target);
    expect(confirmed).toEqual(['g23']);
  });

  it('Esc senza nessun gestore di "indietro" chiama il gestore del menu', async () => {
    const menu = vi.fn();
    function Screen() {
      useNavAction('menu', menu);
      return <Grid />;
    }
    renderNav(<Screen />);
    await flush();
    act(() => {
      key('Escape');
    });
    expect(menu).toHaveBeenCalledTimes(1);
  });
});

describe('FE-05 sezioni (LB/RB)', () => {
  it('cambiando sezione si torna all’ultimo elemento a fuoco di quella sezione', async () => {
    renderNav(<Grid />);
    await flush();
    act(() => {
      key('ArrowDown');
      key('ArrowRight');
    });
    expect(focusedIds()).toEqual(['g22']);
    act(() => {
      key('PageDown');
    });
    expect(focusedIds()).toEqual(['t1']);
    act(() => {
      key('ArrowRight');
    });
    expect(focusedIds()).toEqual(['t2']);
    act(() => {
      key('PageDown'); // ultima sezione: nessun giro
    });
    expect(focusedIds()).toEqual(['t2']);
    act(() => {
      key('PageUp');
    });
    expect(focusedIds()).toEqual(['g22']);
    act(() => {
      key('PageDown');
    });
    expect(focusedIds()).toEqual(['t2']);
  });
});

describe('FE-05 ambito modale', () => {
  function WithModal() {
    const [open, setOpen] = useState(false);
    return (
      <>
        <Grid
          onConfirm={() => {
            setOpen(true);
          }}
        />
        {open && (
          <NavigationScope id="confirm-dialog">
            <ModalBody
              onClose={() => {
                setOpen(false);
              }}
            />
          </NavigationScope>
        )}
      </>
    );
  }
  function ModalBody({ onClose }: { onClose: () => void }) {
    useNavAction('back', onClose);
    return (
      <>
        <Item id="yes" section="dialog" rect={[300, 400, 100, 50]} onConfirm={onClose} initial />
        <Item id="no" section="dialog" rect={[420, 400, 100, 50]} onConfirm={onClose} />
      </>
    );
  }

  it('la navigazione resta nel modale e alla chiusura il focus torna dove era', async () => {
    renderNav(<WithModal />);
    await flush();
    act(() => {
      key('ArrowRight');
      key('ArrowRight');
    });
    expect(focusedIds()).toEqual(['g13']);
    act(() => {
      key('Enter');
    });
    await flush();
    expect(focusedIds()).toEqual(['yes']);
    act(() => {
      key('ArrowRight');
    });
    expect(focusedIds()).toEqual(['no']);
    for (const k of ['ArrowUp', 'ArrowRight', 'ArrowDown', 'PageUp', 'PageDown']) {
      act(() => {
        key(k);
      });
      expect(focusedIds()).toEqual(['no']);
    }
    // Il mouse non porta il focus fuori dal modale.
    fireEvent.mouseEnter(screen.getByTestId('g11'));
    expect(focusedIds()).toEqual(['no']);
    act(() => {
      key('Escape');
    });
    await flush();
    expect(screen.queryByTestId('yes')).toBeNull();
    expect(focusedIds()).toEqual(['g13']);
    expect(document.activeElement).toBe(screen.getByTestId('g13'));
  });
});

describe('FE-05 elemento a fuoco che sparisce', () => {
  function Dynamic({ items, generation }: { items: string[]; generation: number }) {
    return (
      <>
        {items.map((id, i) => (
          <Item
            key={`${id}-${String(generation)}`}
            id={id}
            section="games"
            rect={[i * 220, 100, 200, 100]}
          />
        ))}
        <Item id="t1" section="tabs" rect={[0, 0, 100, 50]} />
      </>
    );
  }

  it('ricreato con lo stesso id riprende il focus', async () => {
    const { rerender, sounds } = renderNav(<Dynamic items={['a', 'b', 'c']} generation={0} />);
    await flush();
    act(() => {
      key('ArrowRight');
      key('ArrowRight');
    });
    expect(focusedIds()).toEqual(['c']);
    const old = screen.getByTestId('c');
    rerender(
      <NavigationProvider
        paused={false}
        excludedDevices={[]}
        sounds={sounds}
        getGamepads={() => []}
      >
        <Dynamic items={['c', 'a', 'b']} generation={1} />
      </NavigationProvider>,
    );
    await flush();
    const fresh = screen.getByTestId('c');
    expect(fresh).not.toBe(old);
    expect(focusedIds()).toEqual(['c']);
    expect(document.activeElement).toBe(fresh);
  });

  it('senza lo stesso id va al primo della stessa sezione', async () => {
    const { rerender, sounds } = renderNav(<Dynamic items={['a', 'b', 'c']} generation={0} />);
    await flush();
    act(() => {
      key('ArrowRight');
      key('ArrowRight');
    });
    rerender(
      <NavigationProvider
        paused={false}
        excludedDevices={[]}
        sounds={sounds}
        getGamepads={() => []}
      >
        <Dynamic items={['x', 'b']} generation={0} />
      </NavigationProvider>,
    );
    await flush();
    expect(focusedIds()).toEqual(['b']);
  });
});

describe('FE-05 suoni di navigazione', () => {
  it('spostare il focus, confermare e tornare indietro chiamano il suono relativo', async () => {
    function Screen() {
      useNavAction('back', () => undefined);
      return <Grid />;
    }
    const { sounds } = renderNav(<Screen />);
    await flush();
    act(() => {
      key('ArrowDown');
      key('Enter');
      key('Escape');
    });
    expect(sounds.played).toEqual(['focus', 'confirm', 'back']);
  });

  it('nessun suono se lo spostamento non è possibile', async () => {
    const { sounds } = renderNav(<Item id="solo" section="games" rect={[0, 0, 100, 100]} />);
    await flush();
    act(() => {
      key('ArrowLeft');
      key('ArrowRight');
      key('PageDown');
    });
    expect(sounds.played).toEqual([]);
  });

  it('in pausa nessun suono e nessuna azione, né da tastiera né da mouse', async () => {
    const confirmed: string[] = [];
    const sounds = spySounds();
    const { rerender } = renderNav(<Grid onConfirm={(id) => confirmed.push(id)} />, sounds);
    await flush();
    rerender(
      <NavigationProvider paused excludedDevices={[]} sounds={sounds} getGamepads={() => []}>
        <Grid onConfirm={(id) => confirmed.push(id)} />
      </NavigationProvider>,
    );
    act(() => {
      expect(fireEvent.keyDown(window, { key: 'ArrowDown' })).toBe(true);
      key('Enter');
    });
    fireEvent.mouseEnter(screen.getByTestId('g24'));
    fireEvent.click(screen.getByTestId('g24'));
    expect(focusedIds()).toEqual(['g11']);
    expect(confirmed).toEqual([]);
    expect(sounds.played).toEqual([]);
    expect(document.documentElement).toHaveClass('ud-paused');
  });
});
