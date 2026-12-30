// Test piano 075 criteri 1 e 2: lettura del codice da detailsJson e testi dei motivi dalle risorse (PN-05, NF-10, SC-10).
// Piano 081 criteri 1 e 5: codice dell'ultimo CleanupFailed (anche riconosciuto) e due codici nuovi della revisione M6.

import { describe, expect, it as test } from 'vitest';
import { AlertType } from '../../api/types';
import type { AlertView } from '../../api/types';
import { it } from '../../i18n/it';
import {
  describeAlertCode,
  getAlertCode,
  getAlertReason,
  getLatestCleanupFailedCode,
  getLatestCleanupFailedReason,
} from './alertDetails';

function makeAlert(overrides: Partial<AlertView> = {}): AlertView {
  return {
    id: 'al-1',
    type: AlertType.CleanupFailed,
    stationId: 'st-9',
    stationNumber: 9,
    sessionId: null,
    createdAt: '2026-12-30T10:00:00Z',
    acknowledgedBy: null,
    acknowledgedAt: null,
    detailsJson: null,
    ...overrides,
  };
}

// Codici e testi del piano 075 par. 5.2 (approvati dall'utente il 2026-12-30).
const EXPECTED_REASONS: readonly (readonly [string, string])[] = [
  ['cleanup-incomplete', 'Pulizia incompleta: passi del profilo e dei launcher non configurati'],
  ['apps-still-running', 'Alcune applicazioni del cliente non si sono chiuse'],
  ['step-timeout', 'Un passo della pulizia non è terminato in tempo'],
  ['step-failed', 'Un passo della pulizia non è riuscito'],
  [
    'profile-redirected',
    'Cartelle del cliente spostate fuori dal profilo: controllare la postazione',
  ],
  ['logoff-failed', 'Disconnessione del cliente non riuscita'],
  ['profile-delete-failed', 'Profilo del cliente non eliminato'],
  ['profile-remnants', 'Restano file del profilo del cliente'],
  ['launcher-clean-failed', 'Pulizia dei file di un launcher non riuscita'],
  ['fresh-session-timeout', 'Nuovo accesso automatico non avvenuto in tempo'],
  ['temporary-profile', 'Windows ha usato un profilo temporaneo'],
  ['shell-crash-loop', 'La shell si chiude di continuo'],
  ['shell-start-failed', 'La shell non riesce a partire'],
  ['foreign-shell', "Chiusa una shell non avviata dall'agente (possibile manomissione)"],
  ['shell-adopted', "Shell ripresa dopo un riavvio dell'agente"],
  ['shell-unrestricted', 'Protezione del processo della shell disattivata in configurazione'],
  ['pipe-client-rejected', "Rifiutato un programma che cercava di parlare con l'agente"],
  ['profile-unavailable', 'Profilo del cliente non valido: shell e giochi non avviabili'],
  ['unsafe-cache-directory', 'Cartella delle immagini non sicura: copertine disattivate'],
  // Piano 081 par. 5.4 (revisione M6, I-2 e I-1).
  [
    'client-account-rejected',
    'Utente cliente non valido (amministratore o fuori dal gruppo dei clienti): pulizia non eseguita',
  ],
  [
    'shell-default-dacl-unrestricted',
    'Protezione dei thread della shell disattivata in configurazione',
  ],
];

describe('getAlertCode (piano 075 criterio 1, PN-05)', () => {
  test('legge errorCode degli avvisi CleanupFailed', () => {
    expect(getAlertCode(makeAlert({ detailsJson: '{"errorCode":"profile-remnants"}' }))).toBe(
      'profile-remnants',
    );
  });

  test('legge code degli avvisi dell\u2019agente', () => {
    expect(
      getAlertCode(
        makeAlert({
          type: AlertType.AgentError,
          detailsJson: '{"code":"foreign-shell","message":"testo agente"}',
        }),
      ),
    ).toBe('foreign-shell');
  });

  test.each([
    ['detailsJson null', null],
    ['JSON non valido', '{'],
    ['valore non stringa', '{"code":5}'],
    ['fuori formato', '{"code":"X Y"}'],
    ['65 caratteri', JSON.stringify({ code: 'a'.repeat(65) })],
    ['JSON non oggetto', '"profile-remnants"'],
    ['array', '["profile-remnants"]'],
    ['JSON null', 'null'],
  ])('%s -> null', (_label, detailsJson) => {
    expect(getAlertCode(makeAlert({ detailsJson }))).toBeNull();
  });

  test('64 caratteri validi sono accettati', () => {
    const code = 'a'.repeat(64);
    expect(getAlertCode(makeAlert({ detailsJson: JSON.stringify({ code }) }))).toBe(code);
  });

  test('errorCode non valido ricade su code valido', () => {
    expect(
      getAlertCode(makeAlert({ detailsJson: '{"errorCode":"BAD!","code":"step-failed"}' })),
    ).toBe('step-failed');
  });
});

describe('testi dei motivi (piano 075 criterio 2, NF-10)', () => {
  test.each(EXPECTED_REASONS)('%s ha il testo approvato', (code, text) => {
    expect(it.stations.alerts.reasons[code]).toBe(text);
    expect(describeAlertCode(code, AlertType.CleanupFailed)).toBe(text);
  });

  test('le risorse contengono esattamente i codici del piano', () => {
    expect(Object.keys(it.stations.alerts.reasons).sort()).toEqual(
      EXPECTED_REASONS.map(([code]) => code).sort(),
    );
  });

  test('codice sconosciuto: testo generico del tipo + (codice: …)', () => {
    expect(describeAlertCode('nuovo-codice', AlertType.CleanupFailed)).toBe(
      `${it.stations.alerts.types.cleanupFailed} (codice: nuovo-codice)`,
    );
    expect(describeAlertCode('nuovo-codice', AlertType.AgentError)).toBe(
      `${it.stations.alerts.types.agentError} (codice: nuovo-codice)`,
    );
  });

  test('nomi di proprietà ereditate non sono trattati come codici noti', () => {
    expect(describeAlertCode('constructor', AlertType.AgentError)).toBe(
      `${it.stations.alerts.types.agentError} (codice: constructor)`,
    );
  });

  test('il message dell\u2019agente non entra mai nel motivo (criterio 5)', () => {
    const reason = getAlertReason(
      makeAlert({
        type: AlertType.AgentError,
        detailsJson: '{"code":"shell-adopted","message":"testo agente"}',
      }),
    );
    expect(reason).toBe("Shell ripresa dopo un riavvio dell'agente");
    expect(getAlertReason(makeAlert({ detailsJson: '{"message":"testo agente"}' }))).toBeNull();
  });
});

describe('getLatestCleanupFailedReason (piano 075 par. 5.3, SC-10)', () => {
  const older = makeAlert({
    id: 'al-old',
    createdAt: '2026-12-30T10:00:00Z',
    detailsJson: '{"errorCode":"step-timeout"}',
  });
  const newer = makeAlert({
    id: 'al-new',
    createdAt: '2026-12-30T10:05:00Z',
    detailsJson: '{"errorCode":"profile-redirected"}',
  });

  test('usa il più recente avviso aperto della postazione, indipendentemente dall\u2019ordine', () => {
    expect(getLatestCleanupFailedReason([older, newer], 'st-9')).toBe(
      it.stations.alerts.reasons['profile-redirected'],
    );
    expect(getLatestCleanupFailedReason([newer, older], 'st-9')).toBe(
      it.stations.alerts.reasons['profile-redirected'],
    );
  });

  test('ignora avvisi riconosciuti, di altre postazioni o di altro tipo', () => {
    const acknowledged = { ...newer, acknowledgedAt: '2026-12-30T10:06:00Z' };
    const otherStation = makeAlert({
      id: 'al-other',
      stationId: 'st-3',
      createdAt: '2026-12-30T11:00:00Z',
      detailsJson: '{"errorCode":"logoff-failed"}',
    });
    const agentError = makeAlert({
      id: 'al-agent',
      type: AlertType.AgentError,
      createdAt: '2026-12-30T11:00:00Z',
      detailsJson: '{"code":"foreign-shell"}',
    });
    expect(
      getLatestCleanupFailedReason([older, acknowledged, otherStation, agentError], 'st-9'),
    ).toBe(it.stations.alerts.reasons['step-timeout']);
  });

  test('nessun avviso aperto -> null', () => {
    expect(getLatestCleanupFailedReason([], 'st-9')).toBeNull();
  });
});

describe('getLatestCleanupFailedCode (piano 081 criterio 1, PN-05)', () => {
  const oldRedirectedOpen = makeAlert({
    id: 'al-old-redirected',
    createdAt: '2026-12-30T10:00:00Z',
    detailsJson: '{"errorCode":"profile-redirected"}',
  });
  const newRemnantsAcknowledged = makeAlert({
    id: 'al-new-remnants',
    createdAt: '2026-12-30T10:05:00Z',
    acknowledgedBy: 'gestore',
    acknowledgedAt: '2026-12-30T10:06:00Z',
    detailsJson: '{"errorCode":"profile-remnants"}',
  });
  const newRedirectedAcknowledged = makeAlert({
    id: 'al-new-redirected',
    createdAt: '2026-12-30T10:05:00Z',
    acknowledgedBy: 'gestore',
    acknowledgedAt: '2026-12-30T10:06:00Z',
    detailsJson: '{"errorCode":"profile-redirected"}',
  });

  test('il più recente vince anche se riconosciuto, indipendentemente dall\u2019ordine', () => {
    expect(getLatestCleanupFailedCode([oldRedirectedOpen, newRemnantsAcknowledged], 'st-9')).toBe(
      'profile-remnants',
    );
    expect(getLatestCleanupFailedCode([newRemnantsAcknowledged, oldRedirectedOpen], 'st-9')).toBe(
      'profile-remnants',
    );
  });

  test('solo un recente profile-redirected riconosciuto -> profile-redirected', () => {
    expect(getLatestCleanupFailedCode([newRedirectedAcknowledged], 'st-9')).toBe(
      'profile-redirected',
    );
  });

  test('nessun avviso -> null', () => {
    expect(getLatestCleanupFailedCode([], 'st-9')).toBeNull();
  });

  test('avvisi di un\u2019altra postazione o di altro tipo -> null', () => {
    const otherStation = makeAlert({
      id: 'al-other',
      stationId: 'st-3',
      detailsJson: '{"errorCode":"profile-redirected"}',
    });
    const agentError = makeAlert({
      id: 'al-agent',
      type: AlertType.AgentError,
      createdAt: '2026-12-30T11:00:00Z',
      detailsJson: '{"code":"profile-redirected"}',
    });
    expect(getLatestCleanupFailedCode([otherStation, agentError], 'st-9')).toBeNull();
  });

  test('codice non valido nel più recente -> null', () => {
    const invalid = makeAlert({
      id: 'al-invalid',
      createdAt: '2026-12-30T11:00:00Z',
      detailsJson: '{"errorCode":"BAD CODE"}',
    });
    expect(getLatestCleanupFailedCode([oldRedirectedOpen, invalid], 'st-9')).toBeNull();
  });
});
