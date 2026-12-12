// Sezione Impostazioni generali della sala (piano 027; PN-12, NF-09, TR-02, SC-14, D-23, NF-10).

import { Button, Card, FormField, SectionHeading, TextInput } from '@underdome/design-system';
import { useCallback, useEffect, useState } from 'react';
import type { PanelSettingsView } from '../../api/types';
import { it } from '../../i18n/it';
import { ApiError } from '../../lib/errors';
import { useAuth } from '../../state/useAuth';
import { getSettings, updateSettings } from './settingsApi';

const MIN_BILLING_MINIMUM = 1;
const MAX_BILLING_MINIMUM = 480;
const MIN_INACTIVITY = 1;
const MAX_INACTIVITY = 480;
const MIN_ACCESS_TIMEOUT = 30;
const MAX_ACCESS_TIMEOUT = 1800;
const MIN_WAKE_TIMEOUT = 30;
const MAX_WAKE_TIMEOUT = 900;

export interface GeneralSettingsSectionProps {
  isAdmin: boolean;
  onFeedback: (tone: 'info' | 'error', message: string) => void;
}

interface GeneralFormState {
  billingMinimumMinutes: string;
  panelInactivityMinutes: string;
  accessRequestTimeoutSeconds: string;
  wakeTimeoutSeconds: string;
  alertsSessionHourly: boolean;
}

function toFormState(settings: PanelSettingsView): GeneralFormState {
  return {
    billingMinimumMinutes: String(settings.billingMinimumMinutes),
    panelInactivityMinutes: String(settings.panelInactivityMinutes),
    accessRequestTimeoutSeconds: String(settings.accessRequestTimeoutSeconds),
    wakeTimeoutSeconds: String(settings.wakeTimeoutSeconds),
    alertsSessionHourly: settings.alertsSessionHourly,
  };
}

function parseStrictIntInRange(raw: string, min: number, max: number): number | null {
  const trimmed = raw.trim();
  if (!/^\d+$/.test(trimmed)) {
    return null;
  }
  const value = Number.parseInt(trimmed, 10);
  if (!Number.isSafeInteger(value) || value < min || value > max) {
    return null;
  }
  return value;
}

export function GeneralSettingsSection({ isAdmin, onFeedback }: GeneralSettingsSectionProps) {
  const { setInactivityMinutes } = useAuth();
  const [form, setForm] = useState<GeneralFormState | null>(null);
  const [loading, setLoading] = useState(true);
  const [loadError, setLoadError] = useState<string | null>(null);
  const [saving, setSaving] = useState(false);
  const [fieldErrors, setFieldErrors] = useState<Partial<Record<keyof GeneralFormState, string>>>(
    {},
  );

  const loadSettings = useCallback(async () => {
    setLoading(true);
    try {
      const data = await getSettings();
      setForm(toFormState(data));
      setLoadError(null);
    } catch (err: unknown) {
      setLoadError(err instanceof ApiError ? err.message : it.settings.general.loadError);
    } finally {
      setLoading(false);
    }
  }, []);

  useEffect(() => {
    let cancelled = false;
    void getSettings()
      .then((data) => {
        if (cancelled) {
          return;
        }
        setForm(toFormState(data));
        setLoadError(null);
        setLoading(false);
      })
      .catch((err: unknown) => {
        if (cancelled) {
          return;
        }
        setLoadError(err instanceof ApiError ? err.message : it.settings.general.loadError);
        setLoading(false);
      });
    return () => {
      cancelled = true;
    };
  }, []);

  const handleSubmit = useCallback(
    async (event: React.SyntheticEvent<HTMLFormElement>) => {
      event.preventDefault();
      if (!isAdmin || form === null) {
        return;
      }

      const nextErrors: Partial<Record<keyof GeneralFormState, string>> = {};
      const billingMinimumMinutes = parseStrictIntInRange(
        form.billingMinimumMinutes,
        MIN_BILLING_MINIMUM,
        MAX_BILLING_MINIMUM,
      );
      if (billingMinimumMinutes === null) {
        nextErrors.billingMinimumMinutes = it.settings.general.validation.billingMinimum;
      }

      const panelInactivityMinutes = parseStrictIntInRange(
        form.panelInactivityMinutes,
        MIN_INACTIVITY,
        MAX_INACTIVITY,
      );
      if (panelInactivityMinutes === null) {
        nextErrors.panelInactivityMinutes = it.settings.general.validation.inactivity;
      }

      const accessRequestTimeoutSeconds = parseStrictIntInRange(
        form.accessRequestTimeoutSeconds,
        MIN_ACCESS_TIMEOUT,
        MAX_ACCESS_TIMEOUT,
      );
      if (accessRequestTimeoutSeconds === null) {
        nextErrors.accessRequestTimeoutSeconds = it.settings.general.validation.accessTimeout;
      }

      const wakeTimeoutSeconds = parseStrictIntInRange(
        form.wakeTimeoutSeconds,
        MIN_WAKE_TIMEOUT,
        MAX_WAKE_TIMEOUT,
      );
      if (wakeTimeoutSeconds === null) {
        nextErrors.wakeTimeoutSeconds = it.settings.general.validation.wakeTimeout;
      }

      setFieldErrors(nextErrors);
      if (
        billingMinimumMinutes === null ||
        panelInactivityMinutes === null ||
        accessRequestTimeoutSeconds === null ||
        wakeTimeoutSeconds === null
      ) {
        return;
      }

      setSaving(true);
      try {
        const updated = await updateSettings({
          billingMinimumMinutes,
          panelInactivityMinutes,
          accessRequestTimeoutSeconds,
          wakeTimeoutSeconds,
          alertsSessionHourly: form.alertsSessionHourly,
        });
        setForm(toFormState(updated));
        setInactivityMinutes?.(updated.panelInactivityMinutes);
        onFeedback('info', it.settings.general.savedFeedback);
      } catch (err: unknown) {
        onFeedback('error', err instanceof ApiError ? err.message : it.errors.generic);
      } finally {
        setSaving(false);
      }
    },
    [form, isAdmin, onFeedback, setInactivityMinutes],
  );

  if (loading) {
    return (
      <Card border="standard" topBarTone="accent" padded>
        <p className="settings-state__text" role="status">
          {it.settings.general.loading}
        </p>
      </Card>
    );
  }

  if (loadError !== null || form === null) {
    return (
      <Card border="standard" topBarTone="hazard" padded>
        <div className="settings-state" role="alert">
          <p className="settings-state__error">{loadError ?? it.settings.general.loadError}</p>
          <Button
            type="button"
            variant="secondary"
            onClick={() => {
              void loadSettings();
            }}
          >
            {it.settings.retry}
          </Button>
        </div>
      </Card>
    );
  }

  return (
    <div className="settings-section">
      <div className="settings-notice" role="note">
        {it.settings.general.minimumNotice}
      </div>

      <Card border="standard" topBarTone="accent" padded>
        <div className="settings-card-header">
          <SectionHeading level="h2">{it.settings.general.heading}</SectionHeading>
        </div>

        <form
          className="settings-form settings-form--general"
          noValidate
          onSubmit={(event) => {
            void handleSubmit(event);
          }}
        >
          <div className="settings-general-grid">
            <FormField
              label={it.settings.general.billingMinimumLabel}
              helpText={it.settings.general.billingMinimumHelp}
              error={fieldErrors.billingMinimumMinutes}
              required
            >
              <TextInput
                inputMode="numeric"
                value={form.billingMinimumMinutes}
                readOnly={!isAdmin}
                disabled={!isAdmin}
                onChange={(event) => {
                  const value = event.target.value;
                  setForm((prev) =>
                    prev === null ? prev : { ...prev, billingMinimumMinutes: value },
                  );
                }}
              />
            </FormField>

            <FormField
              label={it.settings.general.inactivityLabel}
              helpText={it.settings.general.inactivityHelp}
              error={fieldErrors.panelInactivityMinutes}
              required
            >
              <TextInput
                inputMode="numeric"
                value={form.panelInactivityMinutes}
                readOnly={!isAdmin}
                disabled={!isAdmin}
                onChange={(event) => {
                  const value = event.target.value;
                  setForm((prev) =>
                    prev === null ? prev : { ...prev, panelInactivityMinutes: value },
                  );
                }}
              />
            </FormField>

            <FormField
              label={it.settings.general.accessTimeoutLabel}
              helpText={it.settings.general.accessTimeoutHelp}
              error={fieldErrors.accessRequestTimeoutSeconds}
              required
            >
              <TextInput
                inputMode="numeric"
                value={form.accessRequestTimeoutSeconds}
                readOnly={!isAdmin}
                disabled={!isAdmin}
                onChange={(event) => {
                  const value = event.target.value;
                  setForm((prev) =>
                    prev === null ? prev : { ...prev, accessRequestTimeoutSeconds: value },
                  );
                }}
              />
            </FormField>

            <FormField
              label={it.settings.general.wakeTimeoutLabel}
              helpText={it.settings.general.wakeTimeoutHelp}
              error={fieldErrors.wakeTimeoutSeconds}
              required
            >
              <TextInput
                inputMode="numeric"
                value={form.wakeTimeoutSeconds}
                readOnly={!isAdmin}
                disabled={!isAdmin}
                onChange={(event) => {
                  const value = event.target.value;
                  setForm((prev) =>
                    prev === null ? prev : { ...prev, wakeTimeoutSeconds: value },
                  );
                }}
              />
            </FormField>
          </div>

          <div className="settings-checkbox-row">
            <input
              id="settings-hourly-alerts"
              type="checkbox"
              className="settings-checkbox"
              checked={form.alertsSessionHourly}
              disabled={!isAdmin}
              onChange={(event) => {
                const checked = event.target.checked;
                setForm((prev) =>
                  prev === null ? prev : { ...prev, alertsSessionHourly: checked },
                );
              }}
            />
            <span className="settings-checkbox-row__text">
              <label className="settings-checkbox-row__label" htmlFor="settings-hourly-alerts">
                {it.settings.general.hourlyAlertsLabel}
              </label>
              <span className="settings-checkbox-row__help">
                {it.settings.general.hourlyAlertsHelp}
              </span>
            </span>
          </div>

          {isAdmin ? (
            <div className="settings-form__actions">
              <Button type="submit" variant="primary" loading={saving} disabled={saving}>
                {it.settings.general.saveButton}
              </Button>
            </div>
          ) : null}
        </form>
      </Card>
    </div>
  );
}
