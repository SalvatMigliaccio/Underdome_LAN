// Piano 032, criterio 3: la connessione SignalR al pannello è creata con l'header di background. [SC-14]

import { describe, expect, it, vi } from 'vitest';

const withUrl = vi.fn();

vi.mock('@microsoft/signalr', () => {
  class FakeBuilder {
    withUrl(url: string, options?: unknown) {
      withUrl(url, options);
      return this;
    }
    withAutomaticReconnect() {
      return this;
    }
    configureLogging() {
      return this;
    }
    build() {
      return {};
    }
  }
  return { HubConnectionBuilder: FakeBuilder, LogLevel: { Warning: 3 } };
});

describe('createPanelHubConnection (piano 032; SC-14)', () => {
  it('passa X-Underdome-Background: 1 nelle opzioni di withUrl', async () => {
    const { createPanelHubConnection, PANEL_HUB_URL } = await import('./panelHub');

    createPanelHubConnection();

    expect(withUrl).toHaveBeenCalledTimes(1);
    expect(withUrl).toHaveBeenCalledWith(PANEL_HUB_URL, {
      headers: { 'X-Underdome-Background': '1' },
    });
  });
});
