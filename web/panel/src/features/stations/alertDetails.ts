// Motivo leggibile degli avvisi: codice da detailsJson tradotto con le risorse (piano 075, PN-05, SC-10, NF-10).
// Il pannello si fida solo dei codici a elenco: il campo `message` dell'agente non si mostra mai.

import { AlertType } from '../../api/types';
import type { AlertView } from '../../api/types';
import { it } from '../../i18n/it';

const CODE_PATTERN = /^[a-z0-9-]{1,64}$/;

function readCodeField(details: unknown, field: 'errorCode' | 'code'): string | null {
  if (typeof details !== 'object' || details === null || Array.isArray(details)) {
    return null;
  }
  const value: unknown = (details as Record<string, unknown>)[field];
  return typeof value === 'string' && CODE_PATTERN.test(value) ? value : null;
}

/**
 * Codice dell'avviso: `errorCode` (evento CleanupFailed) oppure `code` (avvisi dell'agente).
 * `null` se il JSON manca, non è valido o il valore non rispetta `^[a-z0-9-]{1,64}$`.
 */
export function getAlertCode(alert: Pick<AlertView, 'detailsJson'>): string | null {
  if (alert.detailsJson === null) {
    return null;
  }
  let details: unknown;
  try {
    details = JSON.parse(alert.detailsJson);
  } catch {
    return null;
  }
  return readCodeField(details, 'errorCode') ?? readCodeField(details, 'code');
}

/** Testo del tipo di avviso (descrizione generica). */
export function getAlertTypeDescription(type: AlertType): string {
  const types = it.stations.alerts.types;
  switch (type) {
    case AlertType.StationOffline:
      return types.stationOffline;
    case AlertType.WakeFailed:
      return types.wakeFailed;
    case AlertType.CleanupFailed:
      return types.cleanupFailed;
    case AlertType.StaffCall:
      return types.staffCall;
    case AlertType.SessionGap:
      return types.sessionGap;
    case AlertType.SessionHourly:
      return types.sessionHourly;
    case AlertType.ClockSkew:
      return types.clockSkew;
    case AlertType.EventAfterClose:
      return types.eventAfterClose;
    case AlertType.BackupFailed:
      return types.backupFailed;
    case AlertType.BackupDestinationMissing:
      return types.backupDestinationMissing;
    case AlertType.CertificateExpiring:
      return types.certificateExpiring;
    case AlertType.AgentError:
      return types.agentError;
    default:
      return types.agentError;
  }
}

/**
 * Testo del motivo per un codice: testo dalle risorse se noto, altrimenti testo generico del tipo
 * seguito da "(codice: …)".
 */
export function describeAlertCode(code: string, type: AlertType): string {
  const reasons = it.stations.alerts.reasons;
  if (Object.prototype.hasOwnProperty.call(reasons, code)) {
    const text = reasons[code];
    if (text !== undefined) {
      return text;
    }
  }
  return it.stations.alerts.unknownReason(getAlertTypeDescription(type), code);
}

/** Motivo dell'avviso, o `null` se l'avviso non ha un codice valido. */
export function getAlertReason(alert: Pick<AlertView, 'detailsJson' | 'type'>): string | null {
  const code = getAlertCode(alert);
  return code === null ? null : describeAlertCode(code, alert.type);
}

function createdAtMs(alert: AlertView): number {
  const ms = Date.parse(alert.createdAt);
  return Number.isNaN(ms) ? Number.NEGATIVE_INFINITY : ms;
}

/**
 * Motivo del più recente avviso CleanupFailed non riconosciuto della postazione (piano 075 par. 5.3),
 * o `null` se non ce n'è uno con un codice valido.
 */
export function getLatestCleanupFailedReason(
  alerts: readonly AlertView[],
  stationId: string,
): string | null {
  let latest: AlertView | null = null;
  for (const alert of alerts) {
    if (
      alert.type !== AlertType.CleanupFailed ||
      alert.stationId !== stationId ||
      alert.acknowledgedAt !== null
    ) {
      continue;
    }
    if (latest === null || createdAtMs(alert) > createdAtMs(latest)) {
      latest = alert;
    }
  }
  return latest === null ? null : getAlertReason(latest);
}

/**
 * Codice del più recente avviso CleanupFailed della postazione, riconosciuto o no (piano 081 par. 5.1,
 * stessa regola del server nel piano 076 par. 5.3), o `null` se non c'è o il codice non è valido.
 */
export function getLatestCleanupFailedCode(
  alerts: readonly AlertView[],
  stationId: string,
): string | null {
  let latest: AlertView | null = null;
  for (const alert of alerts) {
    if (alert.type !== AlertType.CleanupFailed || alert.stationId !== stationId) {
      continue;
    }
    if (latest === null || createdAtMs(alert) > createdAtMs(latest)) {
      latest = alert;
    }
  }
  return latest === null ? null : getAlertCode(latest);
}
