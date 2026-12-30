// Validatori a mano dei messaggi in arrivo dalla shell (piano 043, par. 5.1): tipo ammesso e campi obbligatori
// con il tipo giusto; tutto il resto è scartato. Nessuna libreria esterna.
// Normalizzano i campi aggiunti dopo M4 (piano 060, par. 5.1), così il resto del codice non vede mai `undefined`.
// Req: AG-07, SC-01
import {
  ACCESS_REQUEST_STATUSES,
  AGENT_TO_FRONTEND_TYPES,
  CATALOG_ITEM_KINDS,
  CATALOG_LAUNCHERS,
  LAUNCH_STEPS,
  REQUEST_OUTCOMES,
  STATION_STATES,
  type AgentLinkChangedMessage,
  type AgentToFrontendMessage,
  type IncomingMessage,
  type PendingMessage,
  type SessionTick,
  type ShellCatalogItem,
  type ShellInfoMessage,
  type StationSnapshot,
} from './protocol';

type Obj = Record<string, unknown>;

const isObject = (x: unknown): x is Obj => typeof x === 'object' && x !== null && !Array.isArray(x);
const isString = (x: unknown): x is string => typeof x === 'string';
const isBool = (x: unknown): x is boolean => typeof x === 'boolean';
const isInt = (x: unknown): x is number => typeof x === 'number' && Number.isSafeInteger(x);
const isNullable =
  <T>(check: (x: unknown) => x is T) =>
  (x: unknown): x is T | null =>
    x === null || check(x);
const isOneOf =
  <T extends string>(values: readonly T[]) =>
  (x: unknown): x is T =>
    typeof x === 'string' && (values as readonly string[]).includes(x);

const isStationState = isOneOf(STATION_STATES);
const isOutcome = isOneOf(REQUEST_OUTCOMES);
const isLaunchStep = isOneOf(LAUNCH_STEPS);
const isAccessStatus = isOneOf(ACCESS_REQUEST_STATUSES);
const isKind = isOneOf(CATALOG_ITEM_KINDS);
const isLauncher = isOneOf(CATALOG_LAUNCHERS);
const isAgentType = isOneOf(AGENT_TO_FRONTEND_TYPES);
const isNullableString = isNullable(isString);

const isStringArray = (x: unknown): x is string[] => Array.isArray(x) && x.every(isString);

/**
 * Tick valido, normalizzato: `isFinal` assente (agente M4) vale `false` (piano 060, par. 5.1). `null` se non valido.
 */
export function parseSessionTick(x: unknown): SessionTick | null {
  if (
    !isObject(x) ||
    !isString(x.sessionId) ||
    !isBool(x.timeStarted) ||
    !isBool(x.isPaused) ||
    !isInt(x.effectiveSeconds) ||
    !isInt(x.estimatedAmountCents) ||
    !isBool(x.isEstimate) ||
    !isString(x.asOf) ||
    (x.isFinal !== undefined && !isBool(x.isFinal))
  ) {
    return null;
  }
  return {
    sessionId: x.sessionId,
    timeStarted: x.timeStarted,
    isPaused: x.isPaused,
    effectiveSeconds: x.effectiveSeconds,
    estimatedAmountCents: x.estimatedAmountCents,
    isEstimate: x.isEstimate,
    asOf: x.asOf,
    isFinal: x.isFinal ?? false,
  };
}

export function isSessionTick(x: unknown): boolean {
  return parseSessionTick(x) !== null;
}

export function isCatalogItem(x: unknown): x is ShellCatalogItem {
  return (
    isObject(x) &&
    isString(x.id) &&
    isString(x.name) &&
    isKind(x.kind) &&
    isLauncher(x.launcher) &&
    isString(x.description) &&
    isNullableString(x.coverFileName) &&
    isNullableString(x.logoFileName) &&
    isString(x.row) &&
    isInt(x.sortOrder)
  );
}

function isPendingMessage(x: unknown): x is PendingMessage {
  return isObject(x) && isString(x.text) && isString(x.receivedAt);
}

/**
 * Fotografia valida, normalizzata: `excludedInputDevices` assente o `null` (agente M4) vale `[]`, `session`
 * normalizzata come il tick (piano 060, par. 5.1). `null` se non valida.
 */
export function parseStationSnapshot(x: unknown): StationSnapshot | null {
  if (
    !isObject(x) ||
    !isInt(x.stationNumber) ||
    !isString(x.displayName) ||
    !isStationState(x.state) ||
    !isBool(x.serverOnline) ||
    !isInt(x.rateCentsPerHour) ||
    !isInt(x.minimumMinutes) ||
    !isAccessStatus(x.accessRequest) ||
    !isInt(x.catalogVersion) ||
    !Array.isArray(x.catalog) ||
    !x.catalog.every(isCatalogItem) ||
    !isNullable(isPendingMessage)(x.pendingMessage) ||
    (x.excludedInputDevices !== undefined &&
      x.excludedInputDevices !== null &&
      !isStringArray(x.excludedInputDevices))
  ) {
    return null;
  }
  const session = x.session === null ? null : parseSessionTick(x.session);
  if (x.session !== null && session === null) {
    return null;
  }
  return {
    stationNumber: x.stationNumber,
    displayName: x.displayName,
    state: x.state,
    serverOnline: x.serverOnline,
    session,
    rateCentsPerHour: x.rateCentsPerHour,
    minimumMinutes: x.minimumMinutes,
    accessRequest: x.accessRequest,
    catalogVersion: x.catalogVersion,
    catalog: x.catalog,
    pendingMessage: x.pendingMessage,
    excludedInputDevices: isStringArray(x.excludedInputDevices) ? x.excludedInputDevices : [],
  };
}

export function isStationSnapshot(x: unknown): boolean {
  return parseStationSnapshot(x) !== null;
}

/** Messaggio agente -> frontend valido e normalizzato (10 tipi con i campi obbligatori), altrimenti `null`. */
export function parseAgentToFrontendMessage(x: unknown): AgentToFrontendMessage | null {
  if (!isObject(x) || !isAgentType(x.type)) {
    return null;
  }
  switch (x.type) {
    case 'result':
      return isString(x.requestId) && isOutcome(x.outcome) && isNullableString(x.errorCode)
        ? { type: 'result', requestId: x.requestId, outcome: x.outcome, errorCode: x.errorCode }
        : null;
    case 'snapshot': {
      const snapshot = parseStationSnapshot(x.snapshot);
      return isString(x.requestId) && snapshot !== null
        ? { type: 'snapshot', requestId: x.requestId, snapshot }
        : null;
    }
    case 'stateChanged':
      return isStationState(x.state) && isNullableString(x.sessionId)
        ? { type: 'stateChanged', state: x.state, sessionId: x.sessionId }
        : null;
    case 'sessionTick': {
      const tick = parseSessionTick(x.tick);
      return tick === null ? null : { type: 'sessionTick', tick };
    }
    case 'catalogChanged':
      return isInt(x.catalogVersion)
        ? { type: 'catalogChanged', catalogVersion: x.catalogVersion }
        : null;
    case 'launchProgress':
      return isString(x.catalogItemId) && isLaunchStep(x.step) && isNullableString(x.errorCode)
        ? {
            type: 'launchProgress',
            catalogItemId: x.catalogItemId,
            step: x.step,
            errorCode: x.errorCode,
          }
        : null;
    case 'foregroundChanged':
      return isBool(x.shellInForeground) &&
        isBool(x.gameInForeground) &&
        isNullableString(x.catalogItemId)
        ? {
            type: 'foregroundChanged',
            shellInForeground: x.shellInForeground,
            gameInForeground: x.gameInForeground,
            catalogItemId: x.catalogItemId,
          }
        : null;
    case 'showMessage':
      return isString(x.text) && isString(x.receivedAt)
        ? { type: 'showMessage', text: x.text, receivedAt: x.receivedAt }
        : null;
    case 'accessRequestChanged':
      return isAccessStatus(x.status) ? { type: 'accessRequestChanged', status: x.status } : null;
    case 'connectivityChanged':
      return isBool(x.serverOnline)
        ? { type: 'connectivityChanged', serverOnline: x.serverOnline }
        : null;
  }
}

/** Vero solo per i 10 tipi agente -> frontend con i campi obbligatori validi. */
export function isAgentToFrontendMessage(x: unknown): boolean {
  return parseAgentToFrontendMessage(x) !== null;
}

export function isShellInfoMessage(x: unknown): x is ShellInfoMessage {
  return (
    isObject(x) && x.type === 'shellInfo' && isString(x.mediaBaseUrl) && isInt(x.protocolVersion)
  );
}

/** `agentLinkChanged` della shell: `connected` obbligatorio e booleano, nessuna normalizzazione (piano 067). */
export function isAgentLinkChangedMessage(x: unknown): x is AgentLinkChangedMessage {
  return isObject(x) && x.type === 'agentLinkChanged' && isBool(x.connected);
}

/** Messaggi accettati dal frontend (agente -> frontend, `shellInfo`, `agentLinkChanged`), normalizzati; `null` se scartati. */
export function parseIncomingMessage(x: unknown): IncomingMessage | null {
  if (isShellInfoMessage(x)) {
    return { type: 'shellInfo', mediaBaseUrl: x.mediaBaseUrl, protocolVersion: x.protocolVersion };
  }
  if (isAgentLinkChangedMessage(x)) {
    return { type: 'agentLinkChanged', connected: x.connected };
  }
  return parseAgentToFrontendMessage(x);
}

export function isIncomingMessage(x: unknown): boolean {
  return parseIncomingMessage(x) !== null;
}
