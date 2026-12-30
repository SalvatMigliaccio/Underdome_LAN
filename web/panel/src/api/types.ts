// Contratti TypeScript stretti allineati ai DTO reali di Underdome.Server (piani 016–017).

export type OperatorRole = 'Operator' | 'Admin';

export interface LoginOperatorSummary {
  id: string;
  name: string;
}

export interface AuthenticatedOperator {
  id: string;
  name: string;
  role: OperatorRole;
}

export interface AuthSessionResponse {
  operator: AuthenticatedOperator;
  inactivityMinutes: number;
  csrfToken: string;
}

export interface CsrfTokenResponse {
  token: string;
}

export interface LoginRequest {
  operatorId: string;
  pin: string;
}

export interface OperatorView {
  id: string;
  name: string;
  role: OperatorRole;
  isEnabled: boolean;
  failedAttempts: number;
  lockedUntil: string | null;
  createdAt: string;
}

export const StationState = {
  Off: 0,
  Booting: 1,
  Maintenance: 2,
  Ready: 3,
  AccessRequested: 4,
  SessionOpen: 5,
  InGame: 6,
  Closing: 7,
  Cleaning: 8,
  Blocked: 9,
} as const;
export type StationState = (typeof StationState)[keyof typeof StationState];

export const ConnectivityState = {
  Offline: 0,
  Online: 1,
  WakingUp: 2,
} as const;
export type ConnectivityState = (typeof ConnectivityState)[keyof typeof ConnectivityState];

export const AccessRequestStatus = {
  Pending: 0,
  Accepted: 1,
  Rejected: 2,
  Expired: 3,
  Cancelled: 4,
} as const;
export type AccessRequestStatus = (typeof AccessRequestStatus)[keyof typeof AccessRequestStatus];

export const CommandType = {
  GrantAccess: 0,
  DenyAccess: 1,
  OpenSession: 2,
  EndSession: 3,
  PauseSession: 4,
  ResumeSession: 5,
  Lock: 6,
  ShowMessage: 7,
  CloseApp: 8,
  Shutdown: 9,
  Restart: 10,
  EnterMaintenance: 11,
  ExitMaintenance: 12,
  RetryCleanup: 13,
  BeginCleanup: 14,
} as const;
export type CommandType = (typeof CommandType)[keyof typeof CommandType];

export const CommandStatus = {
  Pending: 0,
  Delivered: 1,
  Succeeded: 2,
  Failed: 3,
  Expired: 4,
  Rejected: 5,
} as const;
export type CommandStatus = (typeof CommandStatus)[keyof typeof CommandStatus];

export const AlertType = {
  StationOffline: 0,
  WakeFailed: 1,
  CleanupFailed: 2,
  StaffCall: 3,
  SessionGap: 4,
  SessionHourly: 5,
  ClockSkew: 6,
  EventAfterClose: 7,
  BackupFailed: 8,
  BackupDestinationMissing: 9,
  CertificateExpiring: 10,
  AgentError: 11,
} as const;
export type AlertType = (typeof AlertType)[keyof typeof AlertType];

export const SessionStatus = {
  Open: 0,
  Closed: 1,
} as const;
export type SessionStatus = (typeof SessionStatus)[keyof typeof SessionStatus];

export const PaymentStatus = {
  Unpaid: 0,
  Paid: 1,
} as const;
export type PaymentStatus = (typeof PaymentStatus)[keyof typeof PaymentStatus];

export interface PendingAccessRequestView {
  id: string;
  requestedAt: string;
  expiresAt: string;
}

export interface ActiveSessionView {
  sessionId: string;
  status: SessionStatus;
  openedAt: string;
  timeStartedAt: string | null;
  closedAt: string | null;
  isPaused: boolean;
  effectiveSeconds: number;
  billedSeconds: number;
  amountCents: number;
  rateCentsPerHour: number;
  minimumMinutes: number;
  minimumApplied: boolean;
  unresolvedGaps: number;
  paymentStatus: PaymentStatus;
}

export interface PanelStationView {
  id: string;
  number: number;
  displayName: string;
  profileId: string;
  profileName: string;
  isEnabled: boolean;
  rateCentsPerHour: number;
  minimumMinutes: number;
  hasAgentToken: boolean;
  macAddress: string | null;
  lastIp: string | null;
  agentVersion: string | null;
  state: StationState;
  connectivity: ConnectivityState;
  lastSeenAt: string | null;
  wakeExpiresAt: string | null;
  foregroundApp: string | null;
  runningCatalogItemId: string | null;
  runningCatalogItemName: string | null;
  pendingAccessRequest: PendingAccessRequestView | null;
  activeSession: ActiveSessionView | null;
  openAlertsCount: number;
}

export interface AccessRequestView {
  id: string;
  stationId: string;
  stationNumber: number;
  stationDisplayName: string;
  requestedAt: string;
  expiresAt: string;
  status: AccessRequestStatus;
  handledBy: string | null;
  handledAt: string | null;
  sessionId: string | null;
}

export interface AccessRequestResolutionView {
  id: string;
  stationId: string;
  stationNumber: number;
  status: AccessRequestStatus;
  handledBy: string | null;
  handledAt: string | null;
  sessionId: string | null;
}

export interface BillView {
  sessionId: string;
  stationNumber: number;
  openedAt: string;
  timeStartedAt: string | null;
  closedAt: string | null;
  effectiveSeconds: number;
  billedSeconds: number;
  minimumApplied: boolean;
  pausedSeconds: number;
  rateCentsPerHour: number;
  minimumMinutes: number;
  amountCents: number;
  paymentStatus: PaymentStatus;
  unresolvedGaps: number;
  isOverridden: boolean;
}

export interface AlertView {
  id: string;
  type: AlertType;
  stationId: string | null;
  stationNumber: number | null;
  sessionId: string | null;
  createdAt: string;
  acknowledgedBy: string | null;
  acknowledgedAt: string | null;
  detailsJson: string | null;
}

export interface CommandStatusView {
  commandId: string;
  stationId: string;
  type: CommandType;
  status: CommandStatus;
  issuedAt: string;
  expiresAt: string;
  completedAt: string | null;
  errorCode: string | null;
}

export interface AlertAcknowledgedEvent {
  alertId: string;
  acknowledgedBy: string;
  acknowledgedAt: string;
}

export interface PanelHubEventMap {
  StationChanged: PanelStationView;
  AccessRequestCreated: AccessRequestView;
  AccessRequestResolved: AccessRequestResolutionView;
  SessionClosed: BillView;
  AlertRaised: AlertView;
  AlertAcknowledged: AlertAcknowledgedEvent;
  CommandStatusChanged: CommandStatusView;
  CatalogUpdated: number;
}

export type PanelHubEventName = keyof PanelHubEventMap;

// Contratti REST per comandi postazione, sessioni, conto, avvisi e report (piani 017–018).

export type SingleCommandType =
  | 'Lock'
  | 'ShowMessage'
  | 'CloseApp'
  | 'Shutdown'
  | 'Restart'
  | 'EnterMaintenance'
  | 'ExitMaintenance'
  | 'RetryCleanup';

export interface ShowMessageCommandPayload {
  kind: 'showMessage';
  text: string;
}

export interface CloseAppCommandPayload {
  kind: 'closeApp';
  catalogItemId: string;
}

/**
 * Payload di RetryCleanup per saltare il controllo dei reindirizzamenti (piano 076 par. 5.2, piano 081).
 * Il server accetta `{ skipRedirectionCheck: boolean }` senza discriminatore; il pannello invia solo `true`.
 */
export interface RetryCleanupCommandPayload {
  skipRedirectionCheck: true;
}

export type SingleCommandPayload =
  | ShowMessageCommandPayload
  | CloseAppCommandPayload
  | RetryCleanupCommandPayload;

export interface SingleCommandRequest {
  type: SingleCommandType;
  payload?: SingleCommandPayload;
}

export interface CommandIssuedResponse {
  commandId: string;
}

export type GroupCommandAction = 'WakeAll' | 'ShutdownIdle' | 'MaintenanceIdle';

export interface GroupCommandStationResult {
  stationId: string;
  stationNumber: number;
  outcome: string;
  commandId: string | null;
  reason: string | null;
}

export interface GroupCommandResponse {
  action: GroupCommandAction;
  results: GroupCommandStationResult[];
}

export interface WakeStationResponse {
  stationId: string;
  targets: string[];
}

export interface EndAndShutdownResponse {
  bill: BillView;
  cleanupCommandId: string;
}

export interface AccessRequestAcceptResponse {
  sessionId: string;
  commandId: string;
}

export interface AccessRequestRejectResponse {
  accessRequestId: string;
  commandId: string;
}

export interface SessionCommandResponse {
  sessionId: string;
  commandId: string;
}

export interface SessionGapView {
  gapEventId: string;
  from: string;
  to: string;
  resolved: boolean;
  billable: boolean;
}

export interface SessionAdjustmentView {
  eventId: string;
  occurredAt: string;
  actorId: string | null;
  actorName: string | null;
  reason: string;
  newStart: string | null;
  newEnd: string | null;
  amountOverrideCents: number | null;
}

export interface SessionEventSummaryView {
  id: string;
  type: number;
  occurredAt: string;
  source: number;
  actorId: string | null;
  actorName: string | null;
}

export interface SessionDetailView {
  bill: BillView;
  stationId: string;
  stationDisplayName: string;
  status: SessionStatus;
  openedVia: number;
  openedBy: string | null;
  openedByName: string | null;
  paidAt: string | null;
  paidBy: string | null;
  paidByName: string | null;
  gaps: SessionGapView[];
  adjustments: SessionAdjustmentView[];
  events: SessionEventSummaryView[];
}

export interface AdjustSessionRequest {
  reason: string;
  newStart?: string | null;
  newEnd?: string | null;
  amountOverrideCents?: number | null;
  clearAmountOverride?: boolean;
}

export interface StationDailySummaryView {
  stationId: string;
  stationNumber: number;
  displayName: string;
  sessionsCount: number;
  effectiveSeconds: number;
  billedSeconds: number;
  totalCents: number;
}

export interface DailyReportView {
  date: string;
  timeZone: string;
  totalClosedSessions: number;
  paidSessionsCount: number;
  unpaidSessionsCount: number;
  openSessionsCount: number;
  paidTotalCents: number;
  unpaidTotalCents: number;
  grandTotalCents: number;
  byStation: StationDailySummaryView[];
  unpaidSessions: BillView[];
}

export interface SessionSummaryView {
  sessionId: string;
  stationId: string;
  stationNumber: number;
  stationDisplayName: string;
  status: SessionStatus;
  openedAt: string;
  timeStartedAt: string | null;
  closedAt: string | null;
  effectiveSeconds: number;
  billedSeconds: number;
  minimumApplied: boolean;
  pausedSeconds: number;
  rateCentsPerHour: number;
  minimumMinutes: number;
  amountCents: number;
  paymentStatus: PaymentStatus;
  paidAt: string | null;
  unresolvedGaps: number;
  isOverridden: boolean;
  hasAdjustments: boolean;
}

export interface PagedSessionsView {
  items: SessionSummaryView[];
  totalCount: number;
  page: number;
  pageSize: number;
}

export interface AlertAckResponse {
  id: string;
  acknowledgedBy: string | null;
  acknowledgedAt: string;
}

// Contratti REST per catalogo applicazioni e media (piano 019; PN-10, FE-11).

export const CatalogItemKind = {
  Game: 0,
  Launcher: 1,
  App: 2,
} as const;
export type CatalogItemKind = (typeof CatalogItemKind)[keyof typeof CatalogItemKind];
export type CatalogItemKindName = 'Game' | 'Launcher' | 'App';

export const CatalogLauncher = {
  None: 0,
  Steam: 1,
  Epic: 2,
  Riot: 3,
  BattleNet: 4,
} as const;
export type CatalogLauncher = (typeof CatalogLauncher)[keyof typeof CatalogLauncher];
export type CatalogLauncherName = 'None' | 'Steam' | 'Epic' | 'Riot' | 'BattleNet';

export interface PanelCatalogItemView {
  id: string;
  name: string;
  kind: CatalogItemKind | CatalogItemKindName;
  launcher: CatalogLauncher | CatalogLauncherName;
  launchCommand: string;
  launchArguments: string | null;
  executableMatchers: string[];
  description: string;
  coverMediaId: string | null;
  coverSha256: string | null;
  logoMediaId: string | null;
  logoSha256: string | null;
  row: string;
  sortOrder: number;
  version: number;
  stationIds: string[];
  installedCount: number;
}

export interface PanelCatalogResponse {
  catalogVersion: number;
  items: PanelCatalogItemView[];
}

export interface CatalogItemMutationRequest {
  name: string;
  kind: CatalogItemKindName;
  launcher: CatalogLauncherName;
  launchCommand: string;
  launchArguments?: string | null;
  executableMatchers: string[];
  description: string;
  coverMediaId: string | null;
  logoMediaId: string | null;
  row?: string | null;
  sortOrder?: number | null;
  stationIds?: string[] | null;
}

export interface CatalogOrderResponse {
  catalogVersion: number;
}

export interface MediaUploadResponse {
  id: string;
  sha256: string;
  contentType: string;
  width: number;
  height: number;
  url: string;
}

// Contratti REST per configurazione sala, tariffe, profili, operatori, agenti e sveglie WoL (piani 016, 017, 020, 027).

export interface StationRateEntryView {
  id: string;
  centsPerHour: number;
  effectiveFrom: string;
  createdBy: string | null;
}

export interface StationRateResponse {
  stationId: string;
  centsPerHour: number;
  effectiveFrom: string;
  history: StationRateEntryView[];
}

export interface StationRateUpdatedView {
  id: string;
  stationId: string;
  centsPerHour: number;
  effectiveFrom: string;
  createdBy: string | null;
}

export interface UpdateStationRateRequest {
  centsPerHour: number;
}

export interface AssignStationProfileRequest {
  profileId: string;
  displayName?: string | null;
}

export interface StationProfileAssignmentView {
  id: string;
  number: number;
  displayName: string;
  profileId: string;
  profileName: string;
}

export interface StationProfileView {
  id: string;
  name: string;
  overlayCombo: string;
  excludedInputDevices: string[];
}

export interface UpdateProfileRequest {
  name: string;
  overlayCombo: string;
  excludedInputDevices: string[];
}

export interface PanelSettingsView {
  billingMinimumMinutes: number;
  accessRequestTimeoutSeconds: number;
  panelInactivityMinutes: number;
  alertsSessionHourly: boolean;
  wakeTimeoutSeconds: number;
  catalogVersion: number;
}

export interface UpdatePanelSettingsRequest {
  billingMinimumMinutes?: number;
  accessRequestTimeoutSeconds?: number;
  panelInactivityMinutes?: number;
  alertsSessionHourly?: boolean;
  wakeTimeoutSeconds?: number;
}

export interface CreateOperatorRequest {
  name: string;
  pin: string;
  role: OperatorRole;
}

export interface UpdateOperatorRequest {
  name?: string;
  role?: OperatorRole;
  isEnabled?: boolean;
  newPin?: string;
  unlock?: boolean;
}

export interface EnrollmentCodeResponse {
  stationNumber: number;
  code: string;
  expiresAt: string;
}

export interface WakeScheduleView {
  id: string;
  stationIds: string[];
  localTime: string;
  daysOfWeek: number;
  isEnabled: boolean;
  thenMaintenance: boolean;
  lastFiredAt: string | null;
}

export interface WakeScheduleRequest {
  stationIds: string[];
  localTime: string;
  daysOfWeek: number;
  isEnabled: boolean;
  thenMaintenance: boolean;
}
