// Validatori a mano dei messaggi in arrivo dalla shell (piano 043, par. 5.1): tipo ammesso e campi obbligatori
// con il tipo giusto; tutto il resto è scartato. Nessuna libreria esterna.
// Req: AG-07, SC-01
import {
  ACCESS_REQUEST_STATUSES,
  AGENT_TO_FRONTEND_TYPES,
  CATALOG_ITEM_KINDS,
  CATALOG_LAUNCHERS,
  LAUNCH_STEPS,
  REQUEST_OUTCOMES,
  STATION_STATES,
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

export function isSessionTick(x: unknown): x is SessionTick {
  return (
    isObject(x) &&
    isString(x.sessionId) &&
    isBool(x.timeStarted) &&
    isBool(x.isPaused) &&
    isInt(x.effectiveSeconds) &&
    isInt(x.estimatedAmountCents) &&
    isBool(x.isEstimate) &&
    isString(x.asOf)
  );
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

export function isStationSnapshot(x: unknown): x is StationSnapshot {
  return (
    isObject(x) &&
    isInt(x.stationNumber) &&
    isString(x.displayName) &&
    isStationState(x.state) &&
    isBool(x.serverOnline) &&
    isNullable(isSessionTick)(x.session) &&
    isInt(x.rateCentsPerHour) &&
    isInt(x.minimumMinutes) &&
    isAccessStatus(x.accessRequest) &&
    isInt(x.catalogVersion) &&
    Array.isArray(x.catalog) &&
    x.catalog.every(isCatalogItem) &&
    isNullable(isPendingMessage)(x.pendingMessage)
  );
}

/** Vero solo per i 10 tipi agente -> frontend con i campi obbligatori validi. */
export function isAgentToFrontendMessage(x: unknown): x is AgentToFrontendMessage {
  if (!isObject(x) || !isAgentType(x.type)) {
    return false;
  }
  switch (x.type) {
    case 'result':
      return isString(x.requestId) && isOutcome(x.outcome) && isNullableString(x.errorCode);
    case 'snapshot':
      return isString(x.requestId) && isStationSnapshot(x.snapshot);
    case 'stateChanged':
      return isStationState(x.state) && isNullableString(x.sessionId);
    case 'sessionTick':
      return isSessionTick(x.tick);
    case 'catalogChanged':
      return isInt(x.catalogVersion);
    case 'launchProgress':
      return isString(x.catalogItemId) && isLaunchStep(x.step) && isNullableString(x.errorCode);
    case 'foregroundChanged':
      return (
        isBool(x.shellInForeground) &&
        isBool(x.gameInForeground) &&
        isNullableString(x.catalogItemId)
      );
    case 'showMessage':
      return isString(x.text) && isString(x.receivedAt);
    case 'accessRequestChanged':
      return isAccessStatus(x.status);
    case 'connectivityChanged':
      return isBool(x.serverOnline);
  }
}

export function isShellInfoMessage(x: unknown): x is ShellInfoMessage {
  return (
    isObject(x) && x.type === 'shellInfo' && isString(x.mediaBaseUrl) && isInt(x.protocolVersion)
  );
}

/** Messaggi accettati dal frontend: agente -> frontend più `shellInfo`. */
export function isIncomingMessage(x: unknown): x is IncomingMessage {
  return isAgentToFrontendMessage(x) || isShellInfoMessage(x);
}
