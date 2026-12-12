import { fireEvent, render, screen } from '@testing-library/react';
import { afterEach, describe, expect, it as test, vi } from 'vitest';
import { ConnectivityState, StationState } from '../../api/types';
import type { OperatorRole, PanelStationView } from '../../api/types';
import { it } from '../../i18n/it';
import { AuthContext } from '../../state/useAuth';
import type { AuthContextValue } from '../../state/useAuth';
import { RealtimeContext } from '../../state/useRealtime';
import type { RealtimeContextValue } from '../../state/useRealtime';
import * as stationsApi from '../stations/stationsApi';
import * as settingsApi from './settingsApi';
import { SettingsPage } from './SettingsPage';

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

function renderSettingsPage(role: OperatorRole) {
  const authValue: AuthContextValue = {
    status: 'authenticated',
    operator: { id: 'op-1', name: role === 'Admin' ? 'Max' : 'Luca', role },
    inactivityMinutes: 15,
    lockReason: null,
    login: vi.fn(),
    lock: vi.fn(),
    clearLockReason: vi.fn(),
    setInactivityMinutes: vi.fn(),
  };

  const realtimeValue: RealtimeContextValue = {
    connectionStatus: 'connected',
    subscribe: () => () => undefined,
    onReconnected: () => () => undefined,
  };

  return render(
    <AuthContext.Provider value={authValue}>
      <RealtimeContext.Provider value={realtimeValue}>
        <SettingsPage />
      </RealtimeContext.Provider>
    </AuthContext.Provider>,
  );
}

describe('SettingsPage (PN-14, PN-15, NF-10)', () => {
  afterEach(() => {
    vi.restoreAllMocks();
  });

  test('per Operator nasconde le tab Operatori e Agenti e mostra controlli in sola lettura', async () => {
    vi.spyOn(stationsApi, 'listStations').mockResolvedValue([STATION_1]);
    vi.spyOn(settingsApi, 'getProfiles').mockResolvedValue([
      {
        id: 'prof-1',
        name: 'Normale',
        overlayCombo: 'Select+Start',
        excludedInputDevices: [],
      },
    ]);
    vi.spyOn(settingsApi, 'getSettings').mockResolvedValue({
      billingMinimumMinutes: 30,
      accessRequestTimeoutSeconds: 180,
      panelInactivityMinutes: 15,
      alertsSessionHourly: true,
      wakeTimeoutSeconds: 120,
      catalogVersion: 1,
    });
    vi.spyOn(settingsApi, 'getWakeSchedules').mockResolvedValue([]);

    renderSettingsPage('Operator');

    expect(await screen.findByText(it.settings.readOnlyNotice)).toBeInTheDocument();
    expect(screen.getByRole('tab', { name: it.settings.tabs.rates })).toBeInTheDocument();
    expect(screen.getByRole('tab', { name: it.settings.tabs.general })).toBeInTheDocument();
    expect(screen.getByRole('tab', { name: it.settings.tabs.wake })).toBeInTheDocument();
    expect(screen.queryByRole('tab', { name: it.settings.tabs.operators })).not.toBeInTheDocument();
    expect(screen.queryByRole('tab', { name: it.settings.tabs.agents })).not.toBeInTheDocument();

    // Nessun pulsante Salva in Tariffe e Profili
    expect(
      screen.queryByRole('button', { name: it.settings.rates.saveRate }),
    ).not.toBeInTheDocument();

    // Passa a Generali -> nessun pulsante Salva impostazioni
    fireEvent.click(screen.getByRole('tab', { name: it.settings.tabs.general }));
    expect(
      await screen.findByLabelText(
        new RegExp(it.settings.general.billingMinimumLabel.replace(/[()]/g, '\\$&')),
      ),
    ).toBeDisabled();
    expect(
      screen.queryByRole('button', { name: it.settings.general.saveButton }),
    ).not.toBeInTheDocument();

    // Passa a Sveglie WoL -> nessun pulsante + Nuova sveglia
    fireEvent.click(screen.getByRole('tab', { name: it.settings.tabs.wake }));
    expect(await screen.findByText(it.settings.wake.empty)).toBeInTheDocument();
    expect(
      screen.queryByRole('button', { name: it.settings.wake.addButton }),
    ).not.toBeInTheDocument();
  });

  test('per Admin mostra tutte le 5 sotto-sezioni senza banner di sola lettura', async () => {
    vi.spyOn(stationsApi, 'listStations').mockResolvedValue([STATION_1]);
    vi.spyOn(settingsApi, 'getProfiles').mockResolvedValue([]);

    renderSettingsPage('Admin');

    expect(await screen.findByText('PC 01')).toBeInTheDocument();
    expect(screen.queryByText(it.settings.readOnlyNotice)).not.toBeInTheDocument();
    expect(screen.getByRole('tab', { name: it.settings.tabs.rates })).toBeInTheDocument();
    expect(screen.getByRole('tab', { name: it.settings.tabs.general })).toBeInTheDocument();
    expect(screen.getByRole('tab', { name: it.settings.tabs.operators })).toBeInTheDocument();
    expect(screen.getByRole('tab', { name: it.settings.tabs.agents })).toBeInTheDocument();
    expect(screen.getByRole('tab', { name: it.settings.tabs.wake })).toBeInTheDocument();
  });
});
