import { render, screen } from '@testing-library/react';
import { describe, expect, it as test } from 'vitest';
import { App } from './App';
import { createUnavailableBridge } from './bridge/shellBridge';
import { it } from './i18n/it';

describe('NF-10 / Q76 la postazione in M4 mostra la schermata provvisoria', () => {
  test('mostra il titolo preso da i18n/it.ts e l’errore agent-unavailable senza shell', async () => {
    render(<App bridge={createUnavailableBridge()} />);
    expect(
      screen.getByRole('heading', { level: 1, name: it.diagnostics.title }),
    ).toBeInTheDocument();
    expect(await screen.findByRole('alert')).toHaveTextContent('agent-unavailable');
  });
});
