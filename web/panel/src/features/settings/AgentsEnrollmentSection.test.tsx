import { fireEvent, render, screen, waitFor } from '@testing-library/react';
import { afterEach, describe, expect, it as test, vi } from 'vitest';
import { ConnectivityState, StationState } from '../../api/types';
import type { PanelStationView } from '../../api/types';
import { it } from '../../i18n/it';
import { AgentsEnrollmentSection } from './AgentsEnrollmentSection';
import * as settingsApi from './settingsApi';

const STATION_1: PanelStationView = {
  id: 'st-1',
  number: 1,
  displayName: 'PC 01',
  profileId: 'prof-1',
  profileName: 'Normale',
  isEnabled: true,
  rateCentsPerHour: 300,
  minimumMinutes: 30,
  hasAgentToken: true,
  macAddress: 'AA:BB:CC:DD:EE:01',
  lastIp: '192.168.1.101',
  agentVersion: '1.0.0',
  state: StationState.Ready,
  connectivity: ConnectivityState.Online,
  lastSeenAt: '2026-12-12T10:00:00Z',
  wakeExpiresAt: null,
  foregroundApp: null,
  runningCatalogItemId: null,
  runningCatalogItemName: null,
  pendingAccessRequest: null,
  activeSession: null,
  openAlertsCount: 0,
};

describe('AgentsEnrollmentSection (SC-13)', () => {
  afterEach(() => {
    vi.restoreAllMocks();
  });

  test('genera codice monouso mostrato nella modale con scadenza e revoca token solo dopo conferma', async () => {
    const expiresAt = new Date(Date.now() + 10 * 60 * 1000).toISOString();
    const createCodeSpy = vi.spyOn(settingsApi, 'createEnrollmentCode').mockResolvedValue({
      stationNumber: 1,
      code: 'ABCD-EFGH',
      expiresAt,
    });
    const revokeSpy = vi.spyOn(settingsApi, 'revokeAgentToken').mockResolvedValue(undefined);
    const onStationsChanged = vi.fn().mockResolvedValue(undefined);
    const onFeedback = vi.fn();

    render(
      <AgentsEnrollmentSection
        stations={[STATION_1]}
        onStationsChanged={onStationsChanged}
        onFeedback={onFeedback}
      />,
    );

    fireEvent.click(screen.getByRole('button', { name: it.settings.agents.generateCodeButton }));

    await waitFor(() => {
      expect(createCodeSpy).toHaveBeenCalledWith('st-1');
    });

    expect(await screen.findByText('ABCD-EFGH')).toBeInTheDocument();
    expect(screen.getByText(/Scade tra/)).toBeInTheDocument();

    // Chiude modale codice -> codice rimosso dal DOM
    fireEvent.click(screen.getByRole('button', { name: it.settings.agents.codeModal.doneButton }));
    expect(screen.queryByText('ABCD-EFGH')).not.toBeInTheDocument();

    // Click Revoca token -> apre conferma, NON invia ancora la POST
    fireEvent.click(screen.getByRole('button', { name: it.settings.agents.revokeTokenButton }));
    expect(revokeSpy).not.toHaveBeenCalled();

    const confirmButton = screen
      .getAllByRole('button', {
        name: it.settings.agents.revokeModal.confirm,
      })
      .at(-1);
    expect(confirmButton).toBeDefined();
    if (confirmButton !== undefined) {
      fireEvent.click(confirmButton);
    }

    await waitFor(() => {
      expect(revokeSpy).toHaveBeenCalledWith('st-1');
    });
    expect(onStationsChanged).toHaveBeenCalledTimes(1);
    expect(onFeedback).toHaveBeenCalledWith('info', it.settings.agents.revokedFeedback('01'));
  });
});
