// Sezione Sveglie programmate Wake-on-LAN (piano 027; WL-02, D-21, PN-14, NF-10).

import {
  Button,
  Card,
  FormField,
  IconEdit,
  IconPlus,
  IconTrash,
  IconWrench,
  Modal,
  SectionHeading,
  StatusBadge,
  TextInput,
} from '@underdome/design-system';
import { useCallback, useEffect, useMemo, useState } from 'react';
import type { PanelStationView, WakeScheduleView } from '../../api/types';
import { it } from '../../i18n/it';
import { ApiError } from '../../lib/errors';
import { formatDateTimeRome } from '../../lib/format';
import {
  createWakeSchedule,
  deleteWakeSchedule,
  getWakeSchedules,
  updateWakeSchedule,
} from './settingsApi';

// Bitmask allineata a Underdome.Server.Wake.WakeDaysOfWeek (1 << DayOfWeek.*: Sunday=1, Monday=2, ..., Saturday=64).
const WAKE_DAY_BITS = {
  sun: 1,
  mon: 2,
  tue: 4,
  wed: 8,
  thu: 16,
  fri: 32,
  sat: 64,
} as const;

const ORDERED_WEEK_DAYS: readonly { bit: number; label: string }[] = [
  { bit: WAKE_DAY_BITS.mon, label: it.settings.wake.daysShort.mon },
  { bit: WAKE_DAY_BITS.tue, label: it.settings.wake.daysShort.tue },
  { bit: WAKE_DAY_BITS.wed, label: it.settings.wake.daysShort.wed },
  { bit: WAKE_DAY_BITS.thu, label: it.settings.wake.daysShort.thu },
  { bit: WAKE_DAY_BITS.fri, label: it.settings.wake.daysShort.fri },
  { bit: WAKE_DAY_BITS.sat, label: it.settings.wake.daysShort.sat },
  { bit: WAKE_DAY_BITS.sun, label: it.settings.wake.daysShort.sun },
];

const LOCAL_TIME_PATTERN = /^([01]\d|2[0-3]):[0-5]\d$/;

export interface WakeSchedulesSectionProps {
  stations: PanelStationView[];
  isAdmin: boolean;
  onFeedback: (tone: 'info' | 'error', message: string) => void;
}

interface ScheduleModalState {
  mode: 'create' | 'edit';
  schedule: WakeScheduleView | null;
}

function padStation(num: number): string {
  return String(num).padStart(2, '0');
}

export function WakeSchedulesSection({ stations, isAdmin, onFeedback }: WakeSchedulesSectionProps) {
  const [schedules, setSchedules] = useState<WakeScheduleView[]>([]);
  const [loading, setLoading] = useState(true);
  const [loadError, setLoadError] = useState<string | null>(null);
  const [togglingId, setTogglingId] = useState<string | null>(null);

  const [modal, setModal] = useState<ScheduleModalState | null>(null);
  const [localTime, setLocalTime] = useState('09:00');
  const [daysOfWeek, setDaysOfWeek] = useState<number>(0);
  const [selectedStationIds, setSelectedStationIds] = useState<Set<string>>(() => new Set());
  const [thenMaintenance, setThenMaintenance] = useState(false);
  const [isEnabled, setIsEnabled] = useState(true);
  const [modalError, setModalError] = useState<string | null>(null);
  const [saving, setSaving] = useState(false);

  const [deletingSchedule, setDeletingSchedule] = useState<WakeScheduleView | null>(null);
  const [deletingBusy, setDeletingBusy] = useState(false);

  const stationById = useMemo(() => {
    const map = new Map<string, PanelStationView>();
    for (const station of stations) {
      map.set(station.id, station);
    }
    return map;
  }, [stations]);

  const loadSchedules = useCallback(async () => {
    setLoading(true);
    try {
      const list = await getWakeSchedules();
      setSchedules(list);
      setLoadError(null);
    } catch (err: unknown) {
      setLoadError(err instanceof ApiError ? err.message : it.settings.wake.loadError);
    } finally {
      setLoading(false);
    }
  }, []);

  useEffect(() => {
    let cancelled = false;
    void getWakeSchedules()
      .then((list) => {
        if (cancelled) {
          return;
        }
        setSchedules(list);
        setLoadError(null);
        setLoading(false);
      })
      .catch((err: unknown) => {
        if (cancelled) {
          return;
        }
        setLoadError(err instanceof ApiError ? err.message : it.settings.wake.loadError);
        setLoading(false);
      });
    return () => {
      cancelled = true;
    };
  }, []);

  const openCreateModal = useCallback(() => {
    setLocalTime('14:00');
    setDaysOfWeek(0);
    setSelectedStationIds(new Set());
    setThenMaintenance(false);
    setIsEnabled(true);
    setModalError(null);
    setModal({ mode: 'create', schedule: null });
  }, []);

  const openEditModal = useCallback((schedule: WakeScheduleView) => {
    setLocalTime(schedule.localTime);
    setDaysOfWeek(schedule.daysOfWeek);
    setSelectedStationIds(new Set(schedule.stationIds));
    setThenMaintenance(schedule.thenMaintenance);
    setIsEnabled(schedule.isEnabled);
    setModalError(null);
    setModal({ mode: 'edit', schedule });
  }, []);

  const closeModal = useCallback(() => {
    setModal(null);
    setModalError(null);
  }, []);

  const handleToggleDay = useCallback((bit: number) => {
    setDaysOfWeek((prev) => prev ^ bit);
  }, []);

  const handleToggleStation = useCallback((stationId: string) => {
    setSelectedStationIds((prev) => {
      const next = new Set(prev);
      if (next.has(stationId)) {
        next.delete(stationId);
      } else {
        next.add(stationId);
      }
      return next;
    });
  }, []);

  const handleToggleEnabled = useCallback(
    async (schedule: WakeScheduleView) => {
      if (!isAdmin) {
        return;
      }
      setTogglingId(schedule.id);
      try {
        const updated = await updateWakeSchedule(schedule.id, {
          stationIds: schedule.stationIds,
          localTime: schedule.localTime,
          daysOfWeek: schedule.daysOfWeek,
          isEnabled: !schedule.isEnabled,
          thenMaintenance: schedule.thenMaintenance,
        });
        setSchedules((prev) => prev.map((item) => (item.id === updated.id ? updated : item)));
        onFeedback('info', it.settings.wake.updatedFeedback(updated.localTime));
      } catch (err: unknown) {
        onFeedback('error', err instanceof ApiError ? err.message : it.errors.generic);
      } finally {
        setTogglingId(null);
      }
    },
    [isAdmin, onFeedback],
  );

  const handleSubmit = useCallback(
    async (event: React.SyntheticEvent<HTMLFormElement>) => {
      event.preventDefault();
      if (!isAdmin || modal === null) {
        return;
      }

      const trimmedTime = localTime.trim();
      if (!LOCAL_TIME_PATTERN.test(trimmedTime)) {
        setModalError(it.settings.wake.modal.validation.timeInvalid);
        return;
      }

      if (daysOfWeek <= 0 || daysOfWeek > 127) {
        setModalError(it.settings.wake.modal.validation.daysRequired);
        return;
      }

      const payload = {
        stationIds: Array.from(selectedStationIds),
        localTime: trimmedTime,
        daysOfWeek,
        isEnabled,
        thenMaintenance,
      };

      setSaving(true);
      setModalError(null);
      try {
        if (modal.mode === 'create') {
          const created = await createWakeSchedule(payload);
          setSchedules((prev) =>
            [...prev, created].sort((a, b) => a.localTime.localeCompare(b.localTime)),
          );
          onFeedback('info', it.settings.wake.createdFeedback(created.localTime));
          closeModal();
        } else if (modal.schedule !== null) {
          const updated = await updateWakeSchedule(modal.schedule.id, payload);
          setSchedules((prev) =>
            prev
              .map((item) => (item.id === updated.id ? updated : item))
              .sort((a, b) => a.localTime.localeCompare(b.localTime)),
          );
          onFeedback('info', it.settings.wake.updatedFeedback(updated.localTime));
          closeModal();
        }
      } catch (err: unknown) {
        setModalError(err instanceof ApiError ? err.message : it.errors.generic);
      } finally {
        setSaving(false);
      }
    },
    [
      closeModal,
      daysOfWeek,
      isAdmin,
      isEnabled,
      localTime,
      modal,
      onFeedback,
      selectedStationIds,
      thenMaintenance,
    ],
  );

  const handleConfirmDelete = useCallback(async () => {
    if (deletingSchedule === null) {
      return;
    }
    setDeletingBusy(true);
    try {
      await deleteWakeSchedule(deletingSchedule.id);
      const removedTime = deletingSchedule.localTime;
      setSchedules((prev) => prev.filter((item) => item.id !== deletingSchedule.id));
      setDeletingSchedule(null);
      onFeedback('info', it.settings.wake.deletedFeedback(removedTime));
    } catch (err: unknown) {
      onFeedback('error', err instanceof ApiError ? err.message : it.errors.generic);
    } finally {
      setDeletingBusy(false);
    }
  }, [deletingSchedule, onFeedback]);

  const formatStationsSummary = useCallback(
    (stationIds: string[]): string => {
      if (stationIds.length === 0) {
        return it.settings.wake.allStations;
      }
      const labels = stationIds
        .map((id) => stationById.get(id))
        .filter((s): s is PanelStationView => s !== undefined)
        .sort((a, b) => a.number - b.number)
        .map((s) => padStation(s.number));
      if (labels.length === 0) {
        return it.settings.wake.selectedStationsCount(stationIds.length);
      }
      return labels.join(', ');
    },
    [stationById],
  );

  return (
    <div className="settings-section">
      <Card border="standard" topBarTone="accent" padded>
        <div className="settings-card-header">
          <SectionHeading level="h2">{it.settings.wake.heading}</SectionHeading>
          {isAdmin ? (
            <Button type="button" variant="primary" onClick={openCreateModal}>
              <IconPlus size={18} />
              {it.settings.wake.addButton}
            </Button>
          ) : null}
        </div>

        {loading ? (
          <p className="settings-state__text" role="status">
            {it.settings.wake.loading}
          </p>
        ) : loadError !== null ? (
          <div className="settings-state" role="alert">
            <p className="settings-state__error">{loadError}</p>
            <Button
              type="button"
              variant="secondary"
              onClick={() => {
                void loadSchedules();
              }}
            >
              {it.settings.retry}
            </Button>
          </div>
        ) : schedules.length === 0 ? (
          <p className="settings-empty">{it.settings.wake.empty}</p>
        ) : (
          <div className="settings-wake-list">
            {schedules.map((schedule) => (
              <div key={schedule.id} className="settings-wake-card">
                <div className="settings-wake-card__main">
                  <div className="settings-wake-card__time-row">
                    <span className="settings-wake-card__time">{schedule.localTime}</span>
                    {schedule.isEnabled ? (
                      <StatusBadge tone="phosphor" label={it.settings.wake.statusEnabled} />
                    ) : (
                      <StatusBadge tone="slate" label={it.settings.wake.statusDisabled} />
                    )}
                    {schedule.thenMaintenance ? (
                      <span className="settings-wake-card__maint-badge">
                        <IconWrench size={14} />
                        {it.settings.wake.maintenanceBadge}
                      </span>
                    ) : null}
                  </div>

                  <div className="settings-day-chips">
                    {ORDERED_WEEK_DAYS.map((day) => {
                      const active = (schedule.daysOfWeek & day.bit) !== 0;
                      return (
                        <span
                          key={day.bit}
                          className={
                            active
                              ? 'settings-day-chip settings-day-chip--active'
                              : 'settings-day-chip'
                          }
                        >
                          {day.label}
                        </span>
                      );
                    })}
                  </div>

                  <div className="settings-wake-card__meta">
                    <span>{formatStationsSummary(schedule.stationIds)}</span>
                    <span className="settings-subtext">
                      {schedule.lastFiredAt !== null
                        ? it.settings.wake.lastFiredLabel(formatDateTimeRome(schedule.lastFiredAt))
                        : it.settings.wake.neverFired}
                    </span>
                  </div>
                </div>

                {isAdmin ? (
                  <div className="settings-wake-card__actions">
                    <Button
                      type="button"
                      variant="secondary"
                      size="sm"
                      aria-label={it.settings.wake.toggleEnabledAria(schedule.localTime)}
                      loading={togglingId === schedule.id}
                      disabled={togglingId !== null}
                      onClick={() => {
                        void handleToggleEnabled(schedule);
                      }}
                    >
                      {schedule.isEnabled
                        ? it.settings.wake.statusDisabled
                        : it.settings.wake.statusEnabled}
                    </Button>
                    <Button
                      type="button"
                      variant="secondary"
                      size="sm"
                      onClick={() => {
                        openEditModal(schedule);
                      }}
                    >
                      <IconEdit size={16} />
                      {it.settings.wake.editButton}
                    </Button>
                    <Button
                      type="button"
                      variant="danger"
                      size="sm"
                      onClick={() => {
                        setDeletingSchedule(schedule);
                      }}
                    >
                      <IconTrash size={16} />
                      {it.settings.wake.deleteButton}
                    </Button>
                  </div>
                ) : null}
              </div>
            ))}
          </div>
        )}
      </Card>

      <Modal
        open={modal !== null}
        title={
          modal?.mode === 'edit'
            ? it.settings.wake.modal.editTitle
            : it.settings.wake.modal.addTitle
        }
        closeLabel={it.settings.wake.modal.close}
        onClose={closeModal}
        size="md"
        footer={
          <div className="settings-modal-footer">
            <Button type="button" variant="secondary" onClick={closeModal} disabled={saving}>
              {it.settings.cancel}
            </Button>
            <Button
              type="submit"
              form="settings-wake-form"
              variant="primary"
              loading={saving}
              disabled={saving}
            >
              {modal?.mode === 'edit'
                ? it.settings.wake.modal.saveEdit
                : it.settings.wake.modal.saveCreate}
            </Button>
          </div>
        }
      >
        <form
          id="settings-wake-form"
          className="settings-form"
          noValidate
          onSubmit={(event) => {
            void handleSubmit(event);
          }}
        >
          {modalError !== null ? (
            <div className="settings-form-error" role="alert">
              {modalError}
            </div>
          ) : null}

          <FormField label={it.settings.wake.modal.timeLabel} required>
            <TextInput
              type="time"
              value={localTime}
              onChange={(event) => {
                setLocalTime(event.target.value);
              }}
            />
          </FormField>

          <fieldset className="settings-fieldset">
            <legend className="settings-fieldset__legend">
              {it.settings.wake.modal.daysLabel}
            </legend>
            <div className="settings-day-picker">
              {ORDERED_WEEK_DAYS.map((day) => {
                const pressed = (daysOfWeek & day.bit) !== 0;
                return (
                  <button
                    key={day.bit}
                    type="button"
                    aria-pressed={pressed}
                    className={
                      pressed ? 'settings-day-btn settings-day-btn--active' : 'settings-day-btn'
                    }
                    onClick={() => {
                      handleToggleDay(day.bit);
                    }}
                  >
                    {day.label}
                  </button>
                );
              })}
            </div>
          </fieldset>

          <fieldset className="settings-fieldset">
            <legend className="settings-fieldset__legend">
              {it.settings.wake.modal.stationsLabel}
            </legend>
            <p className="settings-subtext">{it.settings.wake.modal.selectStationsHint}</p>
            <div className="settings-station-picker">
              <button
                type="button"
                aria-pressed={selectedStationIds.size === 0}
                className={
                  selectedStationIds.size === 0
                    ? 'settings-station-chip settings-station-chip--active'
                    : 'settings-station-chip'
                }
                onClick={() => {
                  setSelectedStationIds(new Set());
                }}
              >
                {it.settings.wake.modal.allStationsOption}
              </button>
              {stations.map((station) => {
                const padded = padStation(station.number);
                const selected = selectedStationIds.has(station.id);
                return (
                  <button
                    key={station.id}
                    type="button"
                    aria-pressed={selected}
                    aria-label={it.settings.wake.modal.stationChipAria(padded, station.displayName)}
                    className={
                      selected
                        ? 'settings-station-chip settings-station-chip--active'
                        : 'settings-station-chip'
                    }
                    onClick={() => {
                      handleToggleStation(station.id);
                    }}
                  >
                    {padded}
                  </button>
                );
              })}
            </div>
          </fieldset>

          <label className="settings-checkbox-row">
            <input
              type="checkbox"
              className="settings-checkbox"
              checked={thenMaintenance}
              onChange={(event) => {
                setThenMaintenance(event.target.checked);
              }}
            />
            <span className="settings-checkbox-row__label">
              {it.settings.wake.modal.maintenanceLabel}
            </span>
          </label>

          <label className="settings-checkbox-row">
            <input
              type="checkbox"
              className="settings-checkbox"
              checked={isEnabled}
              onChange={(event) => {
                setIsEnabled(event.target.checked);
              }}
            />
            <span className="settings-checkbox-row__label">
              {it.settings.wake.modal.enabledLabel}
            </span>
          </label>
        </form>
      </Modal>

      <Modal
        open={deletingSchedule !== null}
        title={it.settings.wake.deleteModal.title}
        closeLabel={it.settings.wake.modal.close}
        onClose={() => {
          if (!deletingBusy) {
            setDeletingSchedule(null);
          }
        }}
        size="sm"
        footer={
          <div className="settings-modal-footer">
            <Button
              type="button"
              variant="secondary"
              disabled={deletingBusy}
              onClick={() => {
                setDeletingSchedule(null);
              }}
            >
              {it.settings.cancel}
            </Button>
            <Button
              type="button"
              variant="danger"
              loading={deletingBusy}
              disabled={deletingBusy}
              onClick={() => {
                void handleConfirmDelete();
              }}
            >
              {deletingBusy
                ? it.settings.wake.deleteModal.deleting
                : it.settings.wake.deleteModal.confirm}
            </Button>
          </div>
        }
      >
        {deletingSchedule !== null ? (
          <p className="settings-confirm-body">
            {it.settings.wake.deleteModal.body(deletingSchedule.localTime)}
          </p>
        ) : null}
      </Modal>
    </div>
  );
}
