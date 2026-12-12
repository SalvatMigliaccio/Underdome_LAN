// Client API tipizzato per la scheda IMPOSTAZIONI (piano 027; PN-12, PN-13, PN-14, SC-13, SC-14, WL-02, NF-09).

import { apiClient } from '../../api/client';
import type {
  AssignStationProfileRequest,
  CreateOperatorRequest,
  EnrollmentCodeResponse,
  OperatorView,
  PanelSettingsView,
  StationProfileAssignmentView,
  StationProfileView,
  StationRateUpdatedView,
  UpdateOperatorRequest,
  UpdatePanelSettingsRequest,
  UpdateProfileRequest,
  WakeScheduleRequest,
  WakeScheduleView,
} from '../../api/types';

export function getSettings(signal?: AbortSignal): Promise<PanelSettingsView> {
  return apiClient.get<PanelSettingsView>('/api/settings', { signal });
}

export function updateSettings(
  payload: UpdatePanelSettingsRequest,
  signal?: AbortSignal,
): Promise<PanelSettingsView> {
  return apiClient.put<PanelSettingsView>('/api/settings', payload, { signal });
}

export function getProfiles(signal?: AbortSignal): Promise<StationProfileView[]> {
  return apiClient.get<StationProfileView[]>('/api/profiles', { signal });
}

export function updateProfile(
  profileId: string,
  payload: UpdateProfileRequest,
  signal?: AbortSignal,
): Promise<StationProfileView> {
  return apiClient.put<StationProfileView>(
    `/api/profiles/${encodeURIComponent(profileId)}`,
    payload,
    { signal },
  );
}

export function assignStationProfile(
  stationId: string,
  payload: AssignStationProfileRequest,
  signal?: AbortSignal,
): Promise<StationProfileAssignmentView> {
  return apiClient.put<StationProfileAssignmentView>(
    `/api/stations/${encodeURIComponent(stationId)}/profile`,
    payload,
    { signal },
  );
}

export function updateStationRate(
  stationId: string,
  centsPerHour: number,
  signal?: AbortSignal,
): Promise<StationRateUpdatedView> {
  return apiClient.put<StationRateUpdatedView>(
    `/api/stations/${encodeURIComponent(stationId)}/rate`,
    { centsPerHour },
    { signal },
  );
}

export function getOperators(signal?: AbortSignal): Promise<OperatorView[]> {
  return apiClient.get<OperatorView[]>('/api/operators', { signal });
}

export function createOperator(
  payload: CreateOperatorRequest,
  signal?: AbortSignal,
): Promise<OperatorView> {
  return apiClient.post<OperatorView>('/api/operators', payload, { signal });
}

export function updateOperator(
  operatorId: string,
  payload: UpdateOperatorRequest,
  signal?: AbortSignal,
): Promise<OperatorView> {
  return apiClient.put<OperatorView>(`/api/operators/${encodeURIComponent(operatorId)}`, payload, {
    signal,
  });
}

export function createEnrollmentCode(
  stationId: string,
  signal?: AbortSignal,
): Promise<EnrollmentCodeResponse> {
  return apiClient.post<EnrollmentCodeResponse>(
    `/api/stations/${encodeURIComponent(stationId)}/enrollment-code`,
    undefined,
    { signal },
  );
}

export async function revokeAgentToken(stationId: string, signal?: AbortSignal): Promise<void> {
  await apiClient.post<unknown>(
    `/api/stations/${encodeURIComponent(stationId)}/revoke-token`,
    undefined,
    { signal },
  );
}

export function getWakeSchedules(signal?: AbortSignal): Promise<WakeScheduleView[]> {
  return apiClient.get<WakeScheduleView[]>('/api/wake-schedules', { signal });
}

export function createWakeSchedule(
  payload: WakeScheduleRequest,
  signal?: AbortSignal,
): Promise<WakeScheduleView> {
  return apiClient.post<WakeScheduleView>('/api/wake-schedules', payload, { signal });
}

export function updateWakeSchedule(
  scheduleId: string,
  payload: WakeScheduleRequest,
  signal?: AbortSignal,
): Promise<WakeScheduleView> {
  return apiClient.put<WakeScheduleView>(
    `/api/wake-schedules/${encodeURIComponent(scheduleId)}`,
    payload,
    { signal },
  );
}

export async function deleteWakeSchedule(scheduleId: string, signal?: AbortSignal): Promise<void> {
  await apiClient.del<unknown>(`/api/wake-schedules/${encodeURIComponent(scheduleId)}`, { signal });
}
