import { fireEvent, render, screen, waitFor } from '@testing-library/react';
import { afterEach, describe, expect, it as test, vi } from 'vitest';
import { ConnectivityState, StationState } from '../../api/types';
import type { PanelStationView, WakeScheduleView } from '../../api/types';
import { it } from '../../i18n/it';
import * as settingsApi from './settingsApi';
import { WakeSchedulesSection } from './WakeSchedulesSection';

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
  state: StationState.Off,
  connectivity: ConnectivityState.Offline,
  lastSeenAt: null,
  wakeExpiresAt: null,
  foregroundApp: null,
  runningCatalogItemId: null,
  runningCatalogItemName: null,
  pendingAccessRequest: null,
  activeSession: null,
  openAlertsCount: 0,
};

// Underdome.Server.Wake.WakeDaysOfWeek: Lun=2, Mar=4, Mer=8, Gio=16, Ven=32 -> 62.
const MON_TO_FRI_MASK = 2 | 4 | 8 | 16 | 32;

describe('WakeSchedulesSection (WL-02, D-21)', () => {
  afterEach(() => {
    vi.restoreAllMocks();
  });

  test('crea sveglia 14:00 Lun-Ven con thenMaintenance=true ed elimina dopo conferma', async () => {
    const createdSchedule: WakeScheduleView = {
      id: 'wake-1',
      stationIds: [],
      localTime: '14:00',
      daysOfWeek: MON_TO_FRI_MASK,
      isEnabled: true,
      thenMaintenance: true,
      lastFiredAt: null,
    };

    vi.spyOn(settingsApi, 'getWakeSchedules').mockResolvedValue([]);
    const createSpy = vi
      .spyOn(settingsApi, 'createWakeSchedule')
      .mockResolvedValue(createdSchedule);
    const deleteSpy = vi.spyOn(settingsApi, 'deleteWakeSchedule').mockResolvedValue(undefined);
    const onFeedback = vi.fn();

    render(<WakeSchedulesSection stations={[STATION_1]} isAdmin onFeedback={onFeedback} />);

    expect(await screen.findByText(it.settings.wake.empty)).toBeInTheDocument();

    fireEvent.click(screen.getByRole('button', { name: it.settings.wake.addButton }));

    const timeInput = screen.getByLabelText(
      new RegExp(it.settings.wake.modal.timeLabel.replace(/[()]/g, '\\$&')),
    );
    fireEvent.change(timeInput, { target: { value: '14:00' } });

    fireEvent.click(screen.getByRole('button', { name: it.settings.wake.daysShort.mon }));
    fireEvent.click(screen.getByRole('button', { name: it.settings.wake.daysShort.tue }));
    fireEvent.click(screen.getByRole('button', { name: it.settings.wake.daysShort.wed }));
    fireEvent.click(screen.getByRole('button', { name: it.settings.wake.daysShort.thu }));
    fireEvent.click(screen.getByRole('button', { name: it.settings.wake.daysShort.fri }));

    const maintCheckbox = screen.getByLabelText(it.settings.wake.modal.maintenanceLabel);
    fireEvent.click(maintCheckbox);

    fireEvent.click(screen.getByRole('button', { name: it.settings.wake.modal.saveCreate }));

    await waitFor(() => {
      expect(createSpy).toHaveBeenCalledWith({
        stationIds: [],
        localTime: '14:00',
        daysOfWeek: MON_TO_FRI_MASK,
        isEnabled: true,
        thenMaintenance: true,
      });
    });

    expect(await screen.findByText('14:00')).toBeInTheDocument();

    // Eliminazione con conferma
    fireEvent.click(screen.getByRole('button', { name: it.settings.wake.deleteButton }));
    expect(deleteSpy).not.toHaveBeenCalled();

    const confirmButton = screen
      .getAllByRole('button', {
        name: it.settings.wake.deleteModal.confirm,
      })
      .at(-1);
    expect(confirmButton).toBeDefined();
    if (confirmButton !== undefined) {
      fireEvent.click(confirmButton);
    }

    await waitFor(() => {
      expect(deleteSpy).toHaveBeenCalledWith('wake-1');
    });
    expect(screen.queryByText('14:00')).not.toBeInTheDocument();
  });
});
