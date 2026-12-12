import { fireEvent, render, screen, waitFor } from '@testing-library/react';
import { afterEach, describe, expect, it as test, vi } from 'vitest';
import { ConnectivityState, StationState } from '../../api/types';
import type { PanelStationView, StationProfileView } from '../../api/types';
import { it } from '../../i18n/it';
import { RatesAndProfilesSection } from './RatesAndProfilesSection';
import * as settingsApi from './settingsApi';

function makeStation(overrides: Partial<PanelStationView>): PanelStationView {
  return {
    id: 'st-1',
    number: 1,
    displayName: 'PC 01',
    profileId: 'prof-normal',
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
    ...overrides,
  };
}

const PROFILES: StationProfileView[] = [
  {
    id: 'prof-normal',
    name: 'Normale',
    overlayCombo: 'Select+Start',
    excludedInputDevices: [],
  },
  {
    id: 'prof-sim',
    name: 'Simulatore',
    overlayCombo: 'LB+RB+Back',
    excludedInputDevices: ['Fanatec Wheel'],
  },
];

describe('RatesAndProfilesSection (PN-12, PN-13, TR-01, D-23)', () => {
  afterEach(() => {
    vi.restoreAllMocks();
  });

  test('aggiorna tariffa PC 1 a "3,50" (350 centesimi esatti) e profilo PC 11', async () => {
    vi.spyOn(settingsApi, 'getProfiles').mockResolvedValue(PROFILES);
    const updateRateSpy = vi.spyOn(settingsApi, 'updateStationRate').mockResolvedValue({
      id: 'rate-1',
      stationId: 'st-1',
      centsPerHour: 350,
      effectiveFrom: '2026-12-12T12:00:00Z',
      createdBy: 'op-1',
    });
    const assignProfileSpy = vi.spyOn(settingsApi, 'assignStationProfile').mockResolvedValue({
      id: 'st-11',
      number: 11,
      displayName: 'Simulatore 11',
      profileId: 'prof-sim',
      profileName: 'Simulatore',
    });

    const onStationsChanged = vi.fn().mockResolvedValue(undefined);
    const onFeedback = vi.fn();

    const stations: PanelStationView[] = [
      makeStation({ id: 'st-1', number: 1, displayName: 'PC 01', rateCentsPerHour: 300 }),
      makeStation({
        id: 'st-11',
        number: 11,
        displayName: 'Simulatore 11',
        profileId: 'prof-normal',
        profileName: 'Normale',
        rateCentsPerHour: 400,
      }),
    ];

    render(
      <RatesAndProfilesSection
        stations={stations}
        isAdmin
        onStationsChanged={onStationsChanged}
        onFeedback={onFeedback}
      />,
    );

    expect(await screen.findByText(it.settings.rates.sessionNotice)).toBeInTheDocument();
    expect(screen.getByText('PC 01')).toBeInTheDocument();
    expect(screen.getByText('Simulatore 11')).toBeInTheDocument();

    const rateInput = screen.getByLabelText(it.settings.rates.rateInputAria('01'));
    fireEvent.change(rateInput, { target: { value: '3,50' } });

    const saveRateButton = screen.getAllByRole('button', { name: it.settings.rates.saveRate })[0];
    expect(saveRateButton).toBeDefined();
    if (saveRateButton !== undefined) {
      fireEvent.click(saveRateButton);
    }

    await waitFor(() => {
      expect(updateRateSpy).toHaveBeenCalledWith('st-1', 350);
    });
    expect(onStationsChanged).toHaveBeenCalledTimes(1);

    const profileSelect11 = screen.getByLabelText(it.settings.rates.profileSelectAria('11'));
    fireEvent.change(profileSelect11, { target: { value: 'prof-sim' } });

    const saveProfileButton = screen.getAllByRole('button', {
      name: it.settings.rates.saveProfile,
    })[1];
    expect(saveProfileButton).toBeDefined();
    if (saveProfileButton !== undefined) {
      fireEvent.click(saveProfileButton);
    }

    await waitFor(() => {
      expect(assignProfileSpy).toHaveBeenCalledWith('st-11', { profileId: 'prof-sim' });
    });
    expect(onStationsChanged).toHaveBeenCalledTimes(2);
  });

  test('aggiorna i dettagli di un profilo (overlayCombo ed excludedInputDevices)', async () => {
    vi.spyOn(settingsApi, 'getProfiles').mockResolvedValue(PROFILES);
    const updateProfileSpy = vi.spyOn(settingsApi, 'updateProfile').mockResolvedValue({
      id: 'prof-sim',
      name: 'Simulatore',
      overlayCombo: 'View+Menu',
      excludedInputDevices: ['Fanatec Wheel', 'Fanatec Pedals'],
    });
    const onStationsChanged = vi.fn().mockResolvedValue(undefined);
    const onFeedback = vi.fn();

    render(
      <RatesAndProfilesSection
        stations={[makeStation({ id: 'st-1', number: 1 })]}
        isAdmin
        onStationsChanged={onStationsChanged}
        onFeedback={onFeedback}
      />,
    );

    const overlayInput = (
      await screen.findAllByLabelText(new RegExp(it.settings.rates.profileOverlayLabel))
    )[1];
    expect(overlayInput).toBeDefined();
    if (overlayInput !== undefined) {
      fireEvent.change(overlayInput, { target: { value: 'View+Menu' } });
    }

    const excludedInput = screen.getAllByLabelText(it.settings.rates.profileExcludedLabel)[1];
    expect(excludedInput).toBeDefined();
    if (excludedInput !== undefined) {
      fireEvent.change(excludedInput, {
        target: { value: 'Fanatec Wheel, Fanatec Pedals' },
      });
    }

    const profileSaveButton = screen
      .getAllByRole('button', {
        name: it.settings.rates.profileSaveButton,
      })
      .at(-1);
    // I primi pulsanti sono nelle righe tabella ("Salva profilo"), gli ultimi due sono i form dei 2 profili.
    expect(profileSaveButton).toBeDefined();
    if (profileSaveButton !== undefined) {
      fireEvent.click(profileSaveButton);
    }

    await waitFor(() => {
      expect(updateProfileSpy).toHaveBeenCalledWith('prof-sim', {
        name: 'Simulatore',
        overlayCombo: 'View+Menu',
        excludedInputDevices: ['Fanatec Wheel', 'Fanatec Pedals'],
      });
    });
  });
});
