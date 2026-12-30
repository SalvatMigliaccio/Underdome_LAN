// Messaggi del ponte shell <-> frontend: specchio di src/Underdome.Contracts/Shell (piano 034, piano 043 par. 5.1).
// Elenco chiuso e discriminato su `type`; il frontend chiede solo per id del catalogo, mai comandi (AG-07).
// Req: AG-07, TR-07, CV-03, FE-09, FE-11

export type Guid = string;

export type StationState =
  | 'Off'
  | 'Booting'
  | 'Maintenance'
  | 'Ready'
  | 'AccessRequested'
  | 'SessionOpen'
  | 'InGame'
  | 'Closing'
  | 'Cleaning'
  | 'Blocked';

export const STATION_STATES: readonly StationState[] = [
  'Off',
  'Booting',
  'Maintenance',
  'Ready',
  'AccessRequested',
  'SessionOpen',
  'InGame',
  'Closing',
  'Cleaning',
  'Blocked',
];

export type ShellRequestOutcome = 'Accepted' | 'Rejected' | 'Failed';
export const REQUEST_OUTCOMES: readonly ShellRequestOutcome[] = ['Accepted', 'Rejected', 'Failed'];

export type LaunchStep =
  'Requested' | 'ProcessStarted' | 'LauncherDetected' | 'GameDetected' | 'Failed' | 'TimedOut';
export const LAUNCH_STEPS: readonly LaunchStep[] = [
  'Requested',
  'ProcessStarted',
  'LauncherDetected',
  'GameDetected',
  'Failed',
  'TimedOut',
];

export type AccessRequestStatus =
  'None' | 'Pending' | 'Rejected' | 'Expired' | 'Cancelled' | 'Accepted';
export const ACCESS_REQUEST_STATUSES: readonly AccessRequestStatus[] = [
  'None',
  'Pending',
  'Rejected',
  'Expired',
  'Cancelled',
  'Accepted',
];

export type CatalogItemKind = 'Game' | 'Launcher' | 'App';
export const CATALOG_ITEM_KINDS: readonly CatalogItemKind[] = ['Game', 'Launcher', 'App'];

export type CatalogLauncher = 'None' | 'Steam' | 'Epic' | 'Riot' | 'BattleNet';
export const CATALOG_LAUNCHERS: readonly CatalogLauncher[] = [
  'None',
  'Steam',
  'Epic',
  'Riot',
  'BattleNet',
];

/** Codici d'errore di `result` e `launchProgress` (ShellProtocol.ErrorCodes); il frontend li traduce (NF-10). */
export const ERROR_CODES = {
  notAllowedInState: 'not-allowed-in-state',
  unknownItem: 'unknown-item',
  notInstalled: 'not-installed',
  serverOffline: 'server-offline',
  launchFailed: 'launch-failed',
  busy: 'busy',
  rateLimited: 'rate-limited',
  protocolMismatch: 'protocol-mismatch',
  agentUnavailable: 'agent-unavailable',
  /** Solo frontend: nessuna risposta entro REQUEST_TIMEOUT_MS (piano 043, par. 5.2). */
  timeout: 'timeout',
} as const;

// ---- dati ----

/** Tempo e importo stimati dall'agente: solo visualizzazione, il conto lo fa il server (TR-07, TR-02). */
export interface SessionTick {
  sessionId: Guid;
  timeStarted: boolean;
  isPaused: boolean;
  effectiveSeconds: number;
  estimatedAmountCents: number;
  isEstimate: boolean;
  asOf: string;
  /**
   * Piano 058: in `Closing` con `true` tempo e importo sono quelli definitivi del server; con `false` e
   * `isEstimate` sono una stima congelata. Assente da un agente M4: normalizzato a `false` dal validatore.
   */
  isFinal: boolean;
}

/** Voce del catalogo per la shell: nessun comando o percorso (AG-07); immagini come nomi di file (FE-11). */
export interface ShellCatalogItem {
  id: Guid;
  name: string;
  kind: CatalogItemKind;
  launcher: CatalogLauncher;
  description: string;
  coverFileName: string | null;
  logoFileName: string | null;
  row: string;
  sortOrder: number;
}

export interface PendingMessage {
  text: string;
  receivedAt: string;
}

export interface StationSnapshot {
  stationNumber: number;
  displayName: string;
  state: StationState;
  serverOnline: boolean;
  session: SessionTick | null;
  rateCentsPerHour: number;
  minimumMinutes: number;
  accessRequest: AccessRequestStatus;
  catalogVersion: number;
  catalog: ShellCatalogItem[];
  pendingMessage: PendingMessage | null;
  /**
   * Piano 058: parti del nome dei controller da ignorare (confronto senza maiuscole con l'`id` della Gamepad API).
   * Assente o `null` da un agente M4: normalizzato a `[]` dal validatore.
   */
  excludedInputDevices: readonly string[];
}

// ---- frontend -> agente (tramite la shell) ----

export interface GetSnapshotMessage {
  type: 'getSnapshot';
  requestId: Guid;
}
export interface RequestAccessMessage {
  type: 'requestAccess';
  requestId: Guid;
}
export interface CancelAccessRequestMessage {
  type: 'cancelAccessRequest';
  requestId: Guid;
}
export interface LaunchItemMessage {
  type: 'launchItem';
  requestId: Guid;
  catalogItemId: Guid;
}
export interface CloseItemMessage {
  type: 'closeItem';
  requestId: Guid;
  catalogItemId: Guid;
}
export interface EndSessionMessage {
  type: 'endSession';
  requestId: Guid;
}
export interface CallStaffMessage {
  type: 'callStaff';
  requestId: Guid;
}

export type FrontendToAgentMessage =
  | GetSnapshotMessage
  | RequestAccessMessage
  | CancelAccessRequestMessage
  | LaunchItemMessage
  | CloseItemMessage
  | EndSessionMessage
  | CallStaffMessage;

export type FrontendToAgentType = FrontendToAgentMessage['type'];

/** Stesso elenco di ShellMessageRouting.FrontendToAgentTypes. */
export const FRONTEND_TO_AGENT_TYPES: readonly FrontendToAgentType[] = [
  'getSnapshot',
  'requestAccess',
  'cancelAccessRequest',
  'launchItem',
  'closeItem',
  'endSession',
  'callStaff',
];

// ---- agente -> frontend (tramite la shell) ----

export interface ResultMessage {
  type: 'result';
  requestId: Guid;
  outcome: ShellRequestOutcome;
  errorCode: string | null;
}
export interface SnapshotMessage {
  type: 'snapshot';
  requestId: Guid;
  snapshot: StationSnapshot;
}
export interface StateChangedMessage {
  type: 'stateChanged';
  state: StationState;
  sessionId: Guid | null;
}
export interface SessionTickMessage {
  type: 'sessionTick';
  tick: SessionTick;
}
export interface CatalogChangedMessage {
  type: 'catalogChanged';
  catalogVersion: number;
}
export interface LaunchProgressMessage {
  type: 'launchProgress';
  catalogItemId: Guid;
  step: LaunchStep;
  errorCode: string | null;
}
export interface ForegroundChangedMessage {
  type: 'foregroundChanged';
  shellInForeground: boolean;
  gameInForeground: boolean;
  catalogItemId: Guid | null;
}
export interface ShowMessageMessage {
  type: 'showMessage';
  text: string;
  receivedAt: string;
}
export interface AccessRequestChangedMessage {
  type: 'accessRequestChanged';
  status: AccessRequestStatus;
}
export interface ConnectivityChangedMessage {
  type: 'connectivityChanged';
  serverOnline: boolean;
}

export type AgentToFrontendMessage =
  | ResultMessage
  | SnapshotMessage
  | StateChangedMessage
  | SessionTickMessage
  | CatalogChangedMessage
  | LaunchProgressMessage
  | ForegroundChangedMessage
  | ShowMessageMessage
  | AccessRequestChangedMessage
  | ConnectivityChangedMessage;

export type AgentToFrontendType = AgentToFrontendMessage['type'];

/** Stesso elenco di ShellMessageRouting.AgentToFrontendTypes. */
export const AGENT_TO_FRONTEND_TYPES: readonly AgentToFrontendType[] = [
  'result',
  'snapshot',
  'stateChanged',
  'sessionTick',
  'catalogChanged',
  'launchProgress',
  'foregroundChanged',
  'showMessage',
  'accessRequestChanged',
  'connectivityChanged',
];

// ---- shell -> frontend ----

/** Base delle immagini locali e versione del protocollo (FE-11). */
export interface ShellInfoMessage {
  type: 'shellInfo';
  mediaBaseUrl: string;
  protocolVersion: number;
}

/** Stato della pipe shell↔agente, generato dalla shell (piano 066; piano 067, par. 5.1). */
export interface AgentLinkChangedMessage {
  type: 'agentLinkChanged';
  connected: boolean;
}

/** Tutto ciò che il frontend accetta dalla shell. */
export type IncomingMessage = AgentToFrontendMessage | ShellInfoMessage | AgentLinkChangedMessage;
