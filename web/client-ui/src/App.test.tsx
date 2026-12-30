import { render, screen } from '@testing-library/react';
import { afterEach, describe, expect, it as test } from 'vitest';
import { App } from './App';
import { createUnavailableBridge } from './bridge/shellBridge';
import { diagnostics } from './i18n/diagnostics';
import { it } from './i18n/it';

afterEach(() => {
  window.history.replaceState(null, '', '/');
});

describe('FE-02 / SC-12 la postazione mostra la struttura definitiva di M5', () => {
  test('senza shell: "Collegamento in corso", senza la schermata provvisoria', () => {
    render(<App bridge={createUnavailableBridge()} />);
    expect(
      screen.getByRole('heading', { level: 1, name: it.status.connectingTitle }),
    ).toBeInTheDocument();
    expect(screen.queryByText(diagnostics.title)).toBeNull();
  });

  test('in sviluppo, con ?diagnostics, si apre la schermata di diagnostica del 043', async () => {
    window.history.replaceState(null, '', '/?diagnostics');
    render(<App bridge={createUnavailableBridge()} />);
    expect(
      await screen.findByRole('heading', { level: 1, name: diagnostics.title }),
    ).toBeInTheDocument();
  });
});
