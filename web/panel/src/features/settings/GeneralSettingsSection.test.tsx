import { fireEvent, render, screen, waitFor } from '@testing-library/react';
import { afterEach, describe, expect, it as test, vi } from 'vitest';
import { it } from '../../i18n/it';
import { AuthContext } from '../../state/useAuth';
import type { AuthContextValue } from '../../state/useAuth';
import { GeneralSettingsSection } from './GeneralSettingsSection';
import * as settingsApi from './settingsApi';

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

describe('GeneralSettingsSection (PN-12, NF-09, TR-02, SC-14)', () => {
  afterEach(() => {
    vi.restoreAllMocks();
  });

  test('carica GET /api/settings, salva le modifiche con PUT /api/settings e aggiorna inactivityMinutes', async () => {
    vi.spyOn(settingsApi, 'getSettings').mockResolvedValue({
      billingMinimumMinutes: 30,
      accessRequestTimeoutSeconds: 180,
      panelInactivityMinutes: 15,
      alertsSessionHourly: true,
      wakeTimeoutSeconds: 120,
      catalogVersion: 3,
    });
    const updateSpy = vi.spyOn(settingsApi, 'updateSettings').mockResolvedValue({
      billingMinimumMinutes: 45,
      accessRequestTimeoutSeconds: 180,
      panelInactivityMinutes: 25,
      alertsSessionHourly: false,
      wakeTimeoutSeconds: 120,
      catalogVersion: 3,
    });
    const onFeedback = vi.fn();

    const { setInactivityMinutes } = renderWithAuth(
      <GeneralSettingsSection isAdmin onFeedback={onFeedback} />,
    );

    const minInput = await screen.findByLabelText(
      new RegExp(it.settings.general.billingMinimumLabel.replace(/[()]/g, '\\$&')),
    );
    const inactivityInput = screen.getByLabelText(
      new RegExp(it.settings.general.inactivityLabel.replace(/[()]/g, '\\$&')),
    );
    const hourlyCheckbox = screen.getByRole('checkbox');

    fireEvent.change(minInput, { target: { value: '45' } });
    fireEvent.change(inactivityInput, { target: { value: '25' } });
    fireEvent.click(hourlyCheckbox);

    fireEvent.click(screen.getByRole('button', { name: it.settings.general.saveButton }));

    await waitFor(() => {
      expect(updateSpy).toHaveBeenCalledWith({
        billingMinimumMinutes: 45,
        panelInactivityMinutes: 25,
        accessRequestTimeoutSeconds: 180,
        wakeTimeoutSeconds: 120,
        alertsSessionHourly: false,
      });
    });

    expect(setInactivityMinutes).toHaveBeenCalledWith(25);
    expect(onFeedback).toHaveBeenCalledWith('info', it.settings.general.savedFeedback);
  });

  test('rifiuta valori fuori range senza chiamare il server', async () => {
    vi.spyOn(settingsApi, 'getSettings').mockResolvedValue({
      billingMinimumMinutes: 30,
      accessRequestTimeoutSeconds: 180,
      panelInactivityMinutes: 15,
      alertsSessionHourly: true,
      wakeTimeoutSeconds: 120,
      catalogVersion: 1,
    });
    const updateSpy = vi.spyOn(settingsApi, 'updateSettings');
    const onFeedback = vi.fn();

    renderWithAuth(<GeneralSettingsSection isAdmin onFeedback={onFeedback} />);

    const minInput = await screen.findByLabelText(
      new RegExp(it.settings.general.billingMinimumLabel.replace(/[()]/g, '\\$&')),
    );
    fireEvent.change(minInput, { target: { value: '0' } });
    fireEvent.click(screen.getByRole('button', { name: it.settings.general.saveButton }));

    expect(
      await screen.findByText(it.settings.general.validation.billingMinimum),
    ).toBeInTheDocument();
    expect(updateSpy).not.toHaveBeenCalled();
  });
});
