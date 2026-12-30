// Client REST tipizzato per la scheda POSTAZIONI (piani 017–018, 024).

import { apiClient } from '../../api/client';
import type { ApiClient } from '../../api/client';
import type {
  AccessRequestAcceptResponse,
  AccessRequestRejectResponse,
  AccessRequestView,
  AdjustSessionRequest,
  AlertAckResponse,
  AlertView,
  BillView,
  CommandIssuedResponse,
  DailyReportView,
  EndAndShutdownResponse,
  GroupCommandAction,
  GroupCommandResponse,
  PanelStationView,
  SessionCommandResponse,
  SessionDetailView,
  SingleCommandRequest,
  WakeStationResponse,
} from '../../api/types';

export function listStations(client: ApiClient = apiClient): Promise<PanelStationView[]> {
  return client.get<PanelStationView[]>('/api/stations');
}

export function getStation(
  stationId: string,
  client: ApiClient = apiClient,
): Promise<PanelStationView> {
  return client.get<PanelStationView>(`/api/stations/${encodeURIComponent(stationId)}`);
}

export function listPendingAccessRequests(
  client: ApiClient = apiClient,
): Promise<AccessRequestView[]> {
  return client.get<AccessRequestView[]>('/api/access-requests?status=Pending');
}

export function acceptAccessRequest(
  requestId: string,
  client: ApiClient = apiClient,
): Promise<AccessRequestAcceptResponse> {
  return client.post<AccessRequestAcceptResponse>(
    `/api/access-requests/${encodeURIComponent(requestId)}/accept`,
  );
}

export function rejectAccessRequest(
  requestId: string,
  client: ApiClient = apiClient,
): Promise<AccessRequestRejectResponse> {
  return client.post<AccessRequestRejectResponse>(
    `/api/access-requests/${encodeURIComponent(requestId)}/reject`,
  );
}

export function openStationSession(
  stationId: string,
  client: ApiClient = apiClient,
): Promise<SessionCommandResponse> {
  return client.post<SessionCommandResponse>(
    `/api/stations/${encodeURIComponent(stationId)}/sessions`,
  );
}

export function issueStationCommand(
  stationId: string,
  request: SingleCommandRequest,
  client: ApiClient = apiClient,
): Promise<CommandIssuedResponse> {
  return client.post<CommandIssuedResponse>(
    `/api/stations/${encodeURIComponent(stationId)}/commands`,
    request,
  );
}

export function sendStationMessage(
  stationId: string,
  text: string,
  client: ApiClient = apiClient,
): Promise<CommandIssuedResponse> {
  return issueStationCommand(
    stationId,
    { type: 'ShowMessage', payload: { kind: 'showMessage', text } },
    client,
  );
}

export function closeStationApp(
  stationId: string,
  catalogItemId: string,
  client: ApiClient = apiClient,
): Promise<CommandIssuedResponse> {
  return issueStationCommand(
    stationId,
    { type: 'CloseApp', payload: { kind: 'closeApp', catalogItemId } },
    client,
  );
}

/** RetryCleanup con salto del controllo cartelle (piano 081, SC-06, D-22): il server ricontrolla la condizione. */
export function retryCleanupSkippingRedirectionCheck(
  stationId: string,
  client: ApiClient = apiClient,
): Promise<CommandIssuedResponse> {
  return issueStationCommand(
    stationId,
    { type: 'RetryCleanup', payload: { skipRedirectionCheck: true } },
    client,
  );
}

export function wakeStation(
  stationId: string,
  client: ApiClient = apiClient,
): Promise<WakeStationResponse> {
  return client.post<WakeStationResponse>(`/api/stations/${encodeURIComponent(stationId)}/wake`);
}

export function endAndShutdownStation(
  stationId: string,
  paid: boolean,
  client: ApiClient = apiClient,
): Promise<EndAndShutdownResponse> {
  return client.post<EndAndShutdownResponse>(
    `/api/stations/${encodeURIComponent(stationId)}/end-and-shutdown`,
    { paid },
  );
}

export function issueGroupCommand(
  action: GroupCommandAction,
  client: ApiClient = apiClient,
): Promise<GroupCommandResponse> {
  return client.post<GroupCommandResponse>('/api/stations/commands', { action });
}

export function getSessionDetail(
  sessionId: string,
  client: ApiClient = apiClient,
): Promise<SessionDetailView> {
  return client.get<SessionDetailView>(`/api/sessions/${encodeURIComponent(sessionId)}`);
}

export function endSession(sessionId: string, client: ApiClient = apiClient): Promise<BillView> {
  return client.post<BillView>(`/api/sessions/${encodeURIComponent(sessionId)}/end`);
}

export function settleSessionBill(
  sessionId: string,
  paid: boolean,
  client: ApiClient = apiClient,
): Promise<BillView> {
  return client.post<BillView>(`/api/sessions/${encodeURIComponent(sessionId)}/settle`, { paid });
}

export function pauseSession(
  sessionId: string,
  client: ApiClient = apiClient,
): Promise<SessionCommandResponse> {
  return client.post<SessionCommandResponse>(
    `/api/sessions/${encodeURIComponent(sessionId)}/pause`,
  );
}

export function resumeSession(
  sessionId: string,
  client: ApiClient = apiClient,
): Promise<SessionCommandResponse> {
  return client.post<SessionCommandResponse>(
    `/api/sessions/${encodeURIComponent(sessionId)}/resume`,
  );
}

export function adjustSession(
  sessionId: string,
  request: AdjustSessionRequest,
  client: ApiClient = apiClient,
): Promise<BillView> {
  return client.post<BillView>(`/api/sessions/${encodeURIComponent(sessionId)}/adjust`, request);
}

export function resolveSessionGap(
  sessionId: string,
  gapEventId: string,
  billable: boolean,
  client: ApiClient = apiClient,
): Promise<BillView> {
  return client.post<BillView>(
    `/api/sessions/${encodeURIComponent(sessionId)}/gaps/${encodeURIComponent(gapEventId)}/resolve`,
    { billable },
  );
}

export function listOpenAlerts(client: ApiClient = apiClient): Promise<AlertView[]> {
  return client.get<AlertView[]>('/api/alerts?open=true');
}

export function acknowledgeAlert(
  alertId: string,
  client: ApiClient = apiClient,
): Promise<AlertAckResponse> {
  return client.post<AlertAckResponse>(`/api/alerts/${encodeURIComponent(alertId)}/ack`);
}

export function getDailyReport(client: ApiClient = apiClient): Promise<DailyReportView> {
  return client.get<DailyReportView>('/api/reports/daily');
}
