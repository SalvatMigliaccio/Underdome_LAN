// Test QA indipendenti per Piano 027 — Scheda IMPOSTAZIONI (PN-12, PN-13, PN-14, SC-13, SC-14, WL-02, TR-01, TR-02, D-23, PN-15, PN-16, NF-09, NF-10).

import { act, fireEvent, render, screen, waitFor } from '@testing-library/react';
import { afterEach, describe, expect, it as test, vi } from 'vitest';
import { ConnectivityState, StationState } from '../../api/types';
import type {
  OperatorView,
  PanelStationView,
  StationProfileView,
  WakeScheduleView,
} from '../../api/types';
import { it } from '../../i18n/it';
import { ApiError } from '../../lib/errors';
import { AuthContext } from '../../state/useAuth';
import type { AuthContextValue } from '../../state/useAuth';
import { RealtimeContext } from '../../state/useRealtime';
import type { RealtimeContextValue } from '../../state/useRealtime';
import * as stationsApi from '../stations/stationsApi';
import { AgentsEnrollmentSection } from './AgentsEnrollmentSection';
import { GeneralSettingsSection } from './GeneralSettingsSection';
import { OperatorsSection } from './OperatorsSection';
import { RatesAndProfilesSection } from './RatesAndProfilesSection';
import * as settingsApi from './settingsApi';
import { SettingsPage } from './SettingsPage';
import { WakeSchedulesSection } from './WakeSchedulesSection';

function makeStation(overrides: Partial<PanelStationView> = {}): PanelStationView {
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

function renderWithAuth(
  ui: React.ReactElement,
  overrides: Partial<AuthContextValue> = {},
): { setInactivityMinutes: ReturnType<typeof vi.fn> } {
  const setInactivityMinutes = vi.fn();
  const value: AuthContextValue = {
    status: 'authenticated',
    operator: { id: 'op-1', name: 'Max', role: 'Admin' },
    inactivityMinutes: 15,
    lockReason: null,
    login: vi.fn(),
    lock: vi.fn(),
    clearLockReason: vi.fn(),
    setInactivityMinutes,
    ...overrides,
  };
  render(<AuthContext.Provider value={value}>{ui}</AuthContext.Provider>);
  return { setInactivityMinutes };
}

describe('QA Piano 027 – Criterio 1: RatesAndProfilesSection (PN-12, PN-13, TR-01, D-23, NF-09)', () => {
  afterEach(() => {
    vi.restoreAllMocks();
  });

  test('converte tariffe billing-rules ("3,00"->300, "4,00"->400, "3.50"->350) e rifiuta valori non validi', async () => {
    vi.spyOn(settingsApi, 'getProfiles').mockResolvedValue(PROFILES);
    const updateRateSpy = vi
      .spyOn(settingsApi, 'updateStationRate')
      .mockImplementation((stationId, centsPerHour) =>
        Promise.resolve({
          id: `rate-${stationId}`,
          stationId,
          centsPerHour,
          effectiveFrom: '2026-12-12T12:00:00Z',
          createdBy: 'op-1',
        }),
      );
    const onStationsChanged = vi.fn().mockResolvedValue(undefined);
    const onFeedback = vi.fn();

    render(
      <RatesAndProfilesSection
        stations={[makeStation({ id: 'st-1', number: 1, displayName: 'PC 01' })]}
        isAdmin
        onStationsChanged={onStationsChanged}
        onFeedback={onFeedback}
      />,
    );

    await screen.findByText(it.settings.rates.sessionNotice);
    const rateInput = screen.getByLabelText(it.settings.rates.rateInputAria('01'));
    const saveButton = screen.getByRole('button', { name: it.settings.rates.saveRate });

    // Prove negative: 0,00 (< 1 cent), 1000,01 (> 100000 cent), testo non numerico
    for (const invalid of ['0,00', '1000,01', 'abc', '-3,00']) {
      fireEvent.change(rateInput, { target: { value: invalid } });
      fireEvent.click(saveButton);
      expect(onFeedback).toHaveBeenLastCalledWith('error', it.settings.rates.rateInvalid);
    }
    expect(updateRateSpy).not.toHaveBeenCalled();

    // Casi validi billing-rules in centesimi esatti
    const validCases: readonly [string, number][] = [
      ['3,00', 300],
      ['4,00', 400],
      ['3.50', 350],
    ];
    for (const [raw, expectedCents] of validCases) {
      fireEvent.change(rateInput, { target: { value: raw } });
      fireEvent.click(saveButton);
      await waitFor(() => {
        expect(updateRateSpy).toHaveBeenLastCalledWith('st-1', expectedCents);
      });
    }
  });

  test('renderizza un numero dinamico di postazioni (14 postazioni, mai 11 hardcoded) e valida dettagli profilo', async () => {
    vi.spyOn(settingsApi, 'getProfiles').mockResolvedValue(PROFILES);
    const updateProfileSpy = vi.spyOn(settingsApi, 'updateProfile').mockResolvedValue({
      id: 'prof-normal',
      name: 'Normale',
      overlayCombo: 'Select+Start',
      excludedInputDevices: ['Fanatec Wheel', 'Pedals'],
    });
    const onStationsChanged = vi.fn().mockResolvedValue(undefined);
    const onFeedback = vi.fn();

    const fourteenStations = Array.from({ length: 14 }, (_, idx) =>
      makeStation({
        id: `st-${String(idx + 1)}`,
        number: idx + 1,
        displayName: `Postazione ${String(idx + 1).padStart(2, '0')}`,
      }),
    );

    render(
      <RatesAndProfilesSection
        stations={fourteenStations}
        isAdmin
        onStationsChanged={onStationsChanged}
        onFeedback={onFeedback}
      />,
    );

    expect(await screen.findByText('Postazione 14')).toBeInTheDocument();
    expect(screen.getAllByRole('button', { name: it.settings.rates.saveRate })).toHaveLength(14);

    // Nome profilo vuoto rifiutato lato client
    const nameInputs = screen.getAllByLabelText(new RegExp(it.settings.rates.profileNameLabel));
    const firstNameInput = nameInputs[0];
    expect(firstNameInput).toBeDefined();
    if (firstNameInput !== undefined) {
      fireEvent.change(firstNameInput, { target: { value: '   ' } });
    }

    const profileSubmitButtons = screen
      .getAllByRole('button', { name: it.settings.rates.profileSaveButton })
      .slice(-2);
    const firstProfileSubmit = profileSubmitButtons[0];
    expect(firstProfileSubmit).toBeDefined();
    if (firstProfileSubmit !== undefined) {
      fireEvent.click(firstProfileSubmit);
    }

    expect(onFeedback).toHaveBeenLastCalledWith('error', it.settings.rates.profileNameRequired);
    expect(updateProfileSpy).not.toHaveBeenCalled();

    // Ripristina nome e verifica deduplicazione case-insensitive su excludedInputDevices
    if (firstNameInput !== undefined) {
      fireEvent.change(firstNameInput, { target: { value: 'Normale' } });
    }
    const excludedInputs = screen.getAllByLabelText(it.settings.rates.profileExcludedLabel);
    const firstExcluded = excludedInputs[0];
    expect(firstExcluded).toBeDefined();
    if (firstExcluded !== undefined) {
      fireEvent.change(firstExcluded, {
        target: { value: 'Fanatec Wheel\nfanatec wheel, Pedals' },
      });
    }
    if (firstProfileSubmit !== undefined) {
      fireEvent.click(firstProfileSubmit);
    }

    await waitFor(() => {
      expect(updateProfileSpy).toHaveBeenCalledWith('prof-normal', {
        name: 'Normale',
        overlayCombo: 'Select+Start',
        excludedInputDevices: ['Fanatec Wheel', 'Pedals'],
      });
    });
  });
});

describe('QA Piano 027 – Criterio 2: GeneralSettingsSection (PN-12, NF-09, TR-02, SC-14, D-23)', () => {
  afterEach(() => {
    vi.restoreAllMocks();
  });

  test('valida tutti i range allineati a ConfigEndpoints.cs e non invia catalogVersion', async () => {
    vi.spyOn(settingsApi, 'getSettings').mockResolvedValue({
      billingMinimumMinutes: 30,
      accessRequestTimeoutSeconds: 180,
      panelInactivityMinutes: 15,
      alertsSessionHourly: true,
      wakeTimeoutSeconds: 120,
      catalogVersion: 9,
    });
    const updateSpy = vi.spyOn(settingsApi, 'updateSettings').mockResolvedValue({
      billingMinimumMinutes: 1,
      accessRequestTimeoutSeconds: 30,
      panelInactivityMinutes: 480,
      alertsSessionHourly: true,
      wakeTimeoutSeconds: 900,
      catalogVersion: 9,
    });
    const onFeedback = vi.fn();

    const { setInactivityMinutes } = renderWithAuth(
      <GeneralSettingsSection isAdmin onFeedback={onFeedback} />,
    );

    expect(await screen.findByText(it.settings.general.minimumNotice)).toBeInTheDocument();

    const minInput = screen.getByLabelText(
      new RegExp(it.settings.general.billingMinimumLabel.replace(/[()]/g, '\\$&')),
    );
    const inactivityInput = screen.getByLabelText(
      new RegExp(it.settings.general.inactivityLabel.replace(/[()]/g, '\\$&')),
    );
    const accessInput = screen.getByLabelText(
      new RegExp(it.settings.general.accessTimeoutLabel.replace(/[()]/g, '\\$&')),
    );
    const wakeInput = screen.getByLabelText(
      new RegExp(it.settings.general.wakeTimeoutLabel.replace(/[()]/g, '\\$&')),
    );
    const saveButton = screen.getByRole('button', { name: it.settings.general.saveButton });

    // Tutti fuori range (superiore/inferiore/decimale)
    fireEvent.change(minInput, { target: { value: '481' } });
    fireEvent.change(inactivityInput, { target: { value: '0' } });
    fireEvent.change(accessInput, { target: { value: '29' } });
    fireEvent.change(wakeInput, { target: { value: '901' } });
    fireEvent.click(saveButton);

    expect(
      await screen.findByText(it.settings.general.validation.billingMinimum),
    ).toBeInTheDocument();
    expect(screen.getByText(it.settings.general.validation.inactivity)).toBeInTheDocument();
    expect(screen.getByText(it.settings.general.validation.accessTimeout)).toBeInTheDocument();
    expect(screen.getByText(it.settings.general.validation.wakeTimeout)).toBeInTheDocument();
    expect(updateSpy).not.toHaveBeenCalled();

    // Valori limite esatti ammessi da ConfigEndpoints.cs
    fireEvent.change(minInput, { target: { value: '1' } });
    fireEvent.change(inactivityInput, { target: { value: '480' } });
    fireEvent.change(accessInput, { target: { value: '30' } });
    fireEvent.change(wakeInput, { target: { value: '900' } });
    fireEvent.click(saveButton);

    await waitFor(() => {
      expect(updateSpy).toHaveBeenCalledTimes(1);
    });

    const sentPayload = updateSpy.mock.calls[0]?.[0];
    expect(sentPayload).toEqual({
      billingMinimumMinutes: 1,
      panelInactivityMinutes: 480,
      accessRequestTimeoutSeconds: 30,
      wakeTimeoutSeconds: 900,
      alertsSessionHourly: true,
    });
    expect(sentPayload).not.toHaveProperty('catalogVersion');
    expect(setInactivityMinutes).toHaveBeenCalledWith(480);
  });

  test('in caso di errore server su PUT /api/settings mostra errore e non aggiorna inactivityMinutes', async () => {
    vi.spyOn(settingsApi, 'getSettings').mockResolvedValue({
      billingMinimumMinutes: 30,
      accessRequestTimeoutSeconds: 180,
      panelInactivityMinutes: 15,
      alertsSessionHourly: true,
      wakeTimeoutSeconds: 120,
      catalogVersion: 1,
    });
    vi.spyOn(settingsApi, 'updateSettings').mockRejectedValue(
      new ApiError({ status: 403, message: 'Operazione riservata agli amministratori.' }),
    );
    const onFeedback = vi.fn();

    const { setInactivityMinutes } = renderWithAuth(
      <GeneralSettingsSection isAdmin onFeedback={onFeedback} />,
    );

    await screen.findByRole('button', { name: it.settings.general.saveButton });
    fireEvent.click(screen.getByRole('button', { name: it.settings.general.saveButton }));

    await waitFor(() => {
      expect(onFeedback).toHaveBeenCalledWith('error', 'Operazione riservata agli amministratori.');
    });
    expect(setInactivityMinutes).not.toHaveBeenCalled();
  });
});

describe('QA Piano 027 – Criterio 3: OperatorsSection sicurezza PIN e lockout (PN-14, SC-14)', () => {
  afterEach(() => {
    vi.restoreAllMocks();
  });

  test('verifica attributi sicurezza PIN, filtraggio cifre, edit senza newPin e unlock da modale', async () => {
    const lockedOperator: OperatorView = {
      id: 'op-luca',
      name: 'Luca',
      role: 'Operator',
      isEnabled: true,
      failedAttempts: 5,
      lockedUntil: '2099-12-31T23:59:00Z',
      createdAt: '2026-12-01T10:00:00Z',
    };

    vi.spyOn(settingsApi, 'getOperators').mockResolvedValue([lockedOperator]);
    const updateSpy = vi
      .spyOn(settingsApi, 'updateOperator')
      .mockResolvedValueOnce({
        ...lockedOperator,
        failedAttempts: 0,
        lockedUntil: null,
      })
      .mockResolvedValueOnce({
        ...lockedOperator,
        name: 'Luca Rossi',
        failedAttempts: 0,
        lockedUntil: null,
      });
    const onFeedback = vi.fn();

    render(<OperatorsSection onFeedback={onFeedback} />);

    expect(await screen.findByText('Luca')).toBeInTheDocument();
    fireEvent.click(screen.getByRole('button', { name: it.settings.operators.editButton }));

    const pinInput = screen.getByLabelText(
      new RegExp(it.settings.operators.modal.pinLabelEdit.replace(/[()]/g, '\\$&')),
    );
    expect(pinInput).toHaveAttribute('type', 'password');
    expect(pinInput).toHaveAttribute('inputMode', 'numeric');
    expect(pinInput).toHaveAttribute('autoComplete', 'new-password');
    expect(pinInput).toHaveAttribute('maxLength', '8');

    // Sblocco lockout dalla modale di modifica
    fireEvent.click(
      screen.getByRole('button', { name: it.settings.operators.modal.unlockNowButton }),
    );
    await waitFor(() => {
      expect(updateSpy).toHaveBeenCalledWith('op-luca', { unlock: true });
    });

    // Modifica nome senza cambiare PIN -> payload non deve contenere newPin
    const nameInput = screen.getByLabelText(new RegExp(it.settings.operators.modal.nameLabel));
    fireEvent.change(nameInput, { target: { value: 'Luca Rossi' } });
    fireEvent.click(screen.getByRole('button', { name: it.settings.operators.modal.saveEdit }));

    await waitFor(() => {
      expect(updateSpy).toHaveBeenLastCalledWith('op-luca', {
        name: 'Luca Rossi',
        role: 'Operator',
        isEnabled: true,
      });
    });

    // Riaprendo la modale il campo PIN è sempre vuoto
    fireEvent.click(screen.getByRole('button', { name: it.settings.operators.editButton }));
    const reopenedPin = screen.getByLabelText(
      new RegExp(it.settings.operators.modal.pinLabelEdit.replace(/[()]/g, '\\$&')),
    );
    expect(reopenedPin).toHaveValue('');
  });
});

describe('QA Piano 027 – Criterio 4: AgentsEnrollmentSection countdown, fallback copia e stato token (SC-13)', () => {
  afterEach(() => {
    vi.useRealTimers();
    vi.restoreAllMocks();
  });

  test('countdown scade con timer finti, Revoca disabilitato senza token e fallback copia errore', async () => {
    vi.useFakeTimers();
    vi.setSystemTime(new Date('2026-12-12T12:00:00Z'));

    vi.spyOn(settingsApi, 'createEnrollmentCode').mockResolvedValue({
      stationNumber: 2,
      code: 'ZXCV-BNMK',
      expiresAt: '2026-12-12T12:00:03Z',
    });

    const originalClipboard = navigator.clipboard;
    Object.defineProperty(navigator, 'clipboard', {
      configurable: true,
      value: {
        writeText: vi.fn().mockRejectedValue(new Error('Clipboard unavailable')),
      },
    });

    const stationWithoutToken = makeStation({
      id: 'st-2',
      number: 2,
      displayName: 'PC 02',
      hasAgentToken: false,
    });

    render(
      <AgentsEnrollmentSection
        stations={[stationWithoutToken]}
        onStationsChanged={vi.fn().mockResolvedValue(undefined)}
        onFeedback={vi.fn()}
      />,
    );

    expect(screen.getByText(it.settings.agents.tokenMissing)).toBeInTheDocument();
    expect(
      screen.getByRole('button', { name: it.settings.agents.revokeTokenButton }),
    ).toBeDisabled();

    await act(async () => {
      fireEvent.click(screen.getByRole('button', { name: it.settings.agents.generateCodeButton }));
      await Promise.resolve();
    });

    expect(screen.getByText('ZXCV-BNMK')).toBeInTheDocument();
    expect(
      screen.getByText(it.settings.agents.codeModal.countdownLabel('00:03')),
    ).toBeInTheDocument();

    // Copia fallita -> messaggio fallback in alert
    await act(async () => {
      fireEvent.click(
        screen.getByRole('button', { name: it.settings.agents.codeModal.copyButton }),
      );
      await Promise.resolve();
    });
    expect(screen.getByText(it.settings.agents.codeModal.copyFailed)).toBeInTheDocument();

    // Avanza 3 secondi -> codice scaduto
    act(() => {
      vi.advanceTimersByTime(3000);
    });
    expect(screen.getByText(it.settings.agents.codeModal.expiredLabel)).toBeInTheDocument();

    Object.defineProperty(navigator, 'clipboard', {
      configurable: true,
      value: originalClipboard,
    });
  });
});

describe('QA Piano 027 – Criterio 5: WakeSchedulesSection bitmask WakeDaysOfWeek, edit e toggle (WL-02)', () => {
  afterEach(() => {
    vi.restoreAllMocks();
  });

  test('bitmask Domenica=1, Sabato=64, validazione 0 giorni, postazioni specifiche e modifica/toggle', async () => {
    const existing: WakeScheduleView = {
      id: 'wake-existing',
      stationIds: ['st-2'],
      localTime: '08:30',
      daysOfWeek: 1 | 64, // Domenica (1) + Sabato (64) = 65
      isEnabled: true,
      thenMaintenance: false,
      lastFiredAt: null,
    };

    vi.spyOn(settingsApi, 'getWakeSchedules').mockResolvedValue([existing]);
    const createSpy = vi.spyOn(settingsApi, 'createWakeSchedule').mockResolvedValue({
      id: 'wake-new',
      stationIds: ['st-14'],
      localTime: '09:15',
      daysOfWeek: 65,
      isEnabled: true,
      thenMaintenance: false,
      lastFiredAt: null,
    });
    const updateSpy = vi.spyOn(settingsApi, 'updateWakeSchedule').mockResolvedValue({
      ...existing,
      isEnabled: false,
    });
    const onFeedback = vi.fn();

    const stations = [
      makeStation({ id: 'st-2', number: 2, displayName: 'PC 02' }),
      makeStation({ id: 'st-14', number: 14, displayName: 'Simulatore 14' }),
    ];

    render(<WakeSchedulesSection stations={stations} isAdmin onFeedback={onFeedback} />);

    expect(await screen.findByText('08:30')).toBeInTheDocument();
    expect(screen.getByText('02')).toBeInTheDocument();

    // Toggle attiva -> disattiva invia PUT con isEnabled: false
    fireEvent.click(
      screen.getByRole('button', { name: it.settings.wake.toggleEnabledAria('08:30') }),
    );
    await waitFor(() => {
      expect(updateSpy).toHaveBeenCalledWith('wake-existing', {
        stationIds: ['st-2'],
        localTime: '08:30',
        daysOfWeek: 65,
        isEnabled: false,
        thenMaintenance: false,
      });
    });

    // Creazione: 0 giorni rifiutato, poi Sab + Dom = 64 + 1 = 65 su postazione 14
    fireEvent.click(screen.getByRole('button', { name: it.settings.wake.addButton }));
    fireEvent.click(screen.getByRole('button', { name: it.settings.wake.modal.saveCreate }));
    expect(
      await screen.findByText(it.settings.wake.modal.validation.daysRequired),
    ).toBeInTheDocument();
    expect(createSpy).not.toHaveBeenCalled();

    const timeInput = screen.getByLabelText(
      new RegExp(it.settings.wake.modal.timeLabel.replace(/[()]/g, '\\$&')),
    );
    fireEvent.change(timeInput, { target: { value: '09:15' } });
    fireEvent.click(screen.getByRole('button', { name: it.settings.wake.daysShort.sat }));
    fireEvent.click(screen.getByRole('button', { name: it.settings.wake.daysShort.sun }));
    fireEvent.click(
      screen.getByRole('button', {
        name: it.settings.wake.modal.stationChipAria('14', 'Simulatore 14'),
      }),
    );

    fireEvent.click(screen.getByRole('button', { name: it.settings.wake.modal.saveCreate }));

    await waitFor(() => {
      expect(createSpy).toHaveBeenCalledWith({
        stationIds: ['st-14'],
        localTime: '09:15',
        daysOfWeek: 65,
        isEnabled: true,
        thenMaintenance: false,
      });
    });
  });
});

describe('QA Piano 027 – Criterio 6: SettingsPage isolamento Operator (PN-14)', () => {
  afterEach(() => {
    vi.restoreAllMocks();
  });

  test('Operator non invoca mai GET /api/operators e resta in sola lettura', async () => {
    vi.spyOn(stationsApi, 'listStations').mockResolvedValue([makeStation()]);
    vi.spyOn(settingsApi, 'getProfiles').mockResolvedValue(PROFILES);
    const getOperatorsSpy = vi.spyOn(settingsApi, 'getOperators');

    const authValue: AuthContextValue = {
      status: 'authenticated',
      operator: { id: 'op-2', name: 'Luca', role: 'Operator' },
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

    render(
      <AuthContext.Provider value={authValue}>
        <RealtimeContext.Provider value={realtimeValue}>
          <SettingsPage />
        </RealtimeContext.Provider>
      </AuthContext.Provider>,
    );

    expect(await screen.findByText(it.settings.readOnlyNotice)).toBeInTheDocument();
    expect(getOperatorsSpy).not.toHaveBeenCalled();
  });
});
