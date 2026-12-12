// Client REST tipizzato per la scheda CASSA (piani 018, 025; PN-06..09, TR-06).

import { apiClient } from '../../api/client';
import type { ApiClient } from '../../api/client';
import type {
  AdjustSessionRequest,
  BillView,
  DailyReportView,
  PagedSessionsView,
  SessionDetailView,
} from '../../api/types';
import {
  adjustSession as adjustSessionShared,
  getSessionDetail as getSessionDetailShared,
  resolveSessionGap as resolveSessionGapShared,
} from '../stations/stationsApi';

export type PaymentStatusFilter = '' | 'Paid' | 'Unpaid';

export interface SessionHistoryFilters {
  from?: string;
  to?: string;
  stationId?: string;
  paymentStatus?: PaymentStatusFilter;
  page?: number;
  pageSize?: number;
}

export type SessionExportFilters = Omit<SessionHistoryFilters, 'page' | 'pageSize'>;

function buildFilterSearchParams(filters: SessionHistoryFilters): URLSearchParams {
  const params = new URLSearchParams();
  if (filters.from !== undefined && filters.from.trim().length > 0) {
    params.set('from', filters.from.trim());
  }
  if (filters.to !== undefined && filters.to.trim().length > 0) {
    params.set('to', filters.to.trim());
  }
  if (filters.stationId !== undefined && filters.stationId.trim().length > 0) {
    params.set('stationId', filters.stationId.trim());
  }
  if (filters.paymentStatus !== undefined && filters.paymentStatus.length > 0) {
    params.set('paymentStatus', filters.paymentStatus);
  }
  if (filters.page !== undefined) {
    params.set('page', String(filters.page));
  }
  if (filters.pageSize !== undefined) {
    params.set('pageSize', String(filters.pageSize));
  }
  return params;
}

export function getDailyReport(
  date?: string,
  client: ApiClient = apiClient,
): Promise<DailyReportView> {
  if (date !== undefined && date.trim().length > 0) {
    const params = new URLSearchParams({ date: date.trim() });
    return client.get<DailyReportView>(`/api/reports/daily?${params.toString()}`);
  }
  return client.get<DailyReportView>('/api/reports/daily');
}

export function querySessions(
  filters: SessionHistoryFilters = {},
  client: ApiClient = apiClient,
): Promise<PagedSessionsView> {
  const params = buildFilterSearchParams(filters);
  const query = params.toString();
  const url = query.length > 0 ? `/api/sessions?${query}` : '/api/sessions';
  return client.get<PagedSessionsView>(url);
}

export function getSessionDetail(
  sessionId: string,
  client: ApiClient = apiClient,
): Promise<SessionDetailView> {
  return getSessionDetailShared(sessionId, client);
}

export function markPaid(sessionId: string, client: ApiClient = apiClient): Promise<BillView> {
  return client.post<BillView>(`/api/sessions/${encodeURIComponent(sessionId)}/pay`);
}

export function adjustSession(
  sessionId: string,
  body: AdjustSessionRequest,
  client: ApiClient = apiClient,
): Promise<BillView> {
  return adjustSessionShared(sessionId, body, client);
}

export function resolveGap(
  sessionId: string,
  eventId: string,
  billable: boolean,
  client: ApiClient = apiClient,
): Promise<BillView> {
  return resolveSessionGapShared(sessionId, eventId, billable, client);
}

export function buildExportCsvUrl(filters: SessionExportFilters = {}): string {
  const params = buildFilterSearchParams(filters);
  const query = params.toString();
  return query.length > 0 ? `/api/sessions/export.csv?${query}` : '/api/sessions/export.csv';
}
