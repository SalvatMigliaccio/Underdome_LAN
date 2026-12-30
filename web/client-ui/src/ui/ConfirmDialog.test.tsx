import { act, fireEvent, render, screen } from '@testing-library/react';
import { useState } from 'react';
import { afterEach, beforeEach, describe, expect, it as test, vi } from 'vitest';
import { it } from '../i18n/it';
import { useFocusable } from '../navigation/hooks';
import { NavigationProvider } from '../navigation/NavigationProvider';
import { silentSounds } from '../audio/uiSounds';
import { ConfirmDialog } from './ConfirmDialog';

const flush = () =>
  act(async () => {
    await Promise.resolve();
    await Promise.resolve();
  });

function Opener({ onOpen }: { onOpen: () => void }) {
  const { ref } = useFocusable({
    id: 'opener',
    section: 'main',
    onConfirm: onOpen,
    autoFocus: true,
  });
  return (
    <button ref={ref} type="button">
      apri
    </button>
  );
}

function Harness({ onConfirm }: { onConfirm: () => void }) {
  const [open, setOpen] = useState(false);
  return (
    <NavigationProvider
      paused={false}
      excludedDevices={[]}
      sounds={silentSounds}
      getGamepads={() => []}
    >
      <Opener
        onOpen={() => {
          setOpen(true);
        }}
      />
      {open && (
        <ConfirmDialog
          title="Termina sessione"
          text="Vuoi davvero terminare?"
          tone="danger"
          onConfirm={() => {
            onConfirm();
            setOpen(false);
          }}
          onCancel={() => {
            setOpen(false);
          }}
        />
      )}
    </NavigationProvider>
  );
}

beforeEach(() => {
  // Conferma a sinistra, Annulla a destra, come nel layout della finestra.
  vi.spyOn(HTMLElement.prototype, 'getBoundingClientRect').mockImplementation(function (
    this: HTMLElement,
  ) {
    const left =
      this.textContent === it.dialog.cancel ? 300 : this.textContent === it.dialog.confirm ? 0 : 0;
    const top = this.textContent === 'apri' ? -500 : 0;
    return {
      left,
      top,
      width: 200,
      height: 60,
      x: left,
      y: top,
      right: left + 200,
      bottom: top + 60,
      toJSON: () => ({}),
    };
  });
});

afterEach(() => {
  vi.restoreAllMocks();
});

async function openDialog(onConfirm = vi.fn()) {
  render(<Harness onConfirm={onConfirm} />);
  await flush();
  act(() => {
    fireEvent.keyDown(window, { key: 'Enter' });
  });
  await flush();
  return onConfirm;
}

describe('FE-05 finestra di conferma', () => {
  test('apre con il focus su "Annulla"; B (Esc) chiude senza confermare e il focus torna dove era', async () => {
    const onConfirm = await openDialog();
    expect(screen.getByRole('dialog', { name: /Termina sessione/ })).toBeInTheDocument();
    expect(document.activeElement).toHaveTextContent(it.dialog.cancel);
    expect(document.activeElement).toHaveAttribute('data-focused', 'true');
    act(() => {
      fireEvent.keyDown(window, { key: 'Escape' });
    });
    await flush();
    expect(screen.queryByRole('dialog')).toBeNull();
    expect(onConfirm).not.toHaveBeenCalled();
    expect(document.activeElement).toHaveTextContent('apri');
  });

  test('a sinistra "Conferma", A conferma; la navigazione non esce dalla finestra', async () => {
    const onConfirm = await openDialog();
    act(() => {
      fireEvent.keyDown(window, { key: 'ArrowUp' });
    });
    expect(document.activeElement).toHaveTextContent(it.dialog.cancel);
    act(() => {
      fireEvent.keyDown(window, { key: 'ArrowLeft' });
    });
    expect(document.activeElement).toHaveTextContent(it.dialog.confirm);
    act(() => {
      fireEvent.keyDown(window, { key: 'Enter' });
    });
    expect(onConfirm).toHaveBeenCalledTimes(1);
  });

  test('il clic su "Annulla" chiude senza confermare', async () => {
    const onConfirm = await openDialog();
    fireEvent.click(screen.getByRole('button', { name: it.dialog.cancel }));
    expect(screen.queryByRole('dialog')).toBeNull();
    expect(onConfirm).not.toHaveBeenCalled();
  });
});
