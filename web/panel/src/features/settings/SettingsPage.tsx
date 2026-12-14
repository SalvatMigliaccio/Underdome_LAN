// Scheda IMPOSTAZIONI: tariffe, profili, parametri generali, operatori, agenti e sveglie WoL (piano 027; PN-12, PN-13, PN-14, SC-13, SC-14, WL-02, TR-01, D-23, PN-15, PN-16, NF-09, NF-10).

import { Button, SectionHeading } from '@underdome/design-system';
import { useCallback, useEffect, useMemo, useState } from 'react';
import { apiClient, backgroundApiClient } from '../../api/client';
import type { PanelStationView } from '../../api/types';
import { it } from '../../i18n/it';
import { ApiError } from '../../lib/errors';
import { useAuth } from '../../state/useAuth';
import { useRealtime } from '../../state/useRealtime';
import { listStations } from '../stations/stationsApi';
import { AgentsEnrollmentSection } from './AgentsEnrollmentSection';
import { GeneralSettingsSection } from './GeneralSettingsSection';
import { OperatorsSection } from './OperatorsSection';
import { RatesAndProfilesSection } from './RatesAndProfilesSection';
import './SettingsPage.css';
import { WakeSchedulesSection } from './WakeSchedulesSection';

export type SettingsSectionId = 'rates' | 'general' | 'operators' | 'agents' | 'wake';

interface ToastState {
  tone: 'info' | 'error';
  message: string;
}

interface SubTabItem {
  id: SettingsSectionId;
  label: string;
  adminOnly: boolean;
}

const ALL_SUB_TABS: readonly SubTabItem[] = [
  { id: 'rates', label: it.settings.tabs.rates, adminOnly: false },
  { id: 'general', label: it.settings.tabs.general, adminOnly: false },
  { id: 'operators', label: it.settings.tabs.operators, adminOnly: true },
  { id: 'agents', label: it.settings.tabs.agents, adminOnly: true },
  { id: 'wake', label: it.settings.tabs.wake, adminOnly: false },
];

export function SettingsPage() {
  const { operator } = useAuth();
  const { subscribe, onReconnected } = useRealtime();
  const isAdmin = operator?.role === 'Admin';

  const visibleTabs = useMemo(
    () => ALL_SUB_TABS.filter((tab) => isAdmin || !tab.adminOnly),
    [isAdmin],
  );

  const [activeSection, setActiveSection] = useState<SettingsSectionId>('rates');
  const [stations, setStations] = useState<PanelStationView[]>([]);
  const [toast, setToast] = useState<ToastState | null>(null);

  const effectiveSection: SettingsSectionId = visibleTabs.some((t) => t.id === activeSection)
    ? activeSection
    : 'rates';

  // background: true per il refetch dopo la riconnessione dell'hub (piano 032, SC-14).
  const loadStationsData = useCallback(async (options: { background?: boolean } = {}) => {
    const client = options.background === true ? backgroundApiClient : apiClient;
    try {
      const list = await listStations(client);
      setStations(list);
    } catch (err: unknown) {
      setToast({
        tone: 'error',
        message: err instanceof ApiError ? err.message : it.settings.loadError,
      });
    }
  }, []);

  useEffect(() => {
    let cancelled = false;
    void listStations()
      .then((list) => {
        if (!cancelled) {
          setStations(list);
        }
      })
      .catch(() => {
        // Le singole sezioni gestiscono il proprio stato; evitare errori rumorosi in mount.
      });
    return () => {
      cancelled = true;
    };
  }, []);

  useEffect(() => {
    const unsubStation = subscribe('StationChanged', (updated) => {
      setStations((prev) => {
        const exists = prev.some((s) => s.id === updated.id);
        if (!exists) {
          return [...prev, updated].sort((a, b) => a.number - b.number);
        }
        return prev.map((s) => (s.id === updated.id ? updated : s));
      });
    });
    const unsubReconnect = onReconnected(() => {
      void loadStationsData({ background: true });
    });
    return () => {
      unsubStation();
      unsubReconnect();
    };
  }, [loadStationsData, onReconnected, subscribe]);

  const handleFeedback = useCallback((tone: 'info' | 'error', message: string) => {
    setToast({ tone, message });
  }, []);

  return (
    <div className="settings-page">
      <div className="settings-page__header">
        <SectionHeading level="h1">{it.settings.heading}</SectionHeading>
      </div>

      {!isAdmin ? (
        <div className="settings-readonly-notice" role="status">
          {it.settings.readOnlyNotice}
        </div>
      ) : null}

      {toast !== null ? (
        <div
          className={`settings-toast settings-toast--${toast.tone}`}
          role={toast.tone === 'error' ? 'alert' : 'status'}
        >
          <span>{toast.message}</span>
          <Button
            type="button"
            variant="secondary"
            size="sm"
            onClick={() => {
              setToast(null);
            }}
          >
            {it.settings.dismiss}
          </Button>
        </div>
      ) : null}

      <nav className="settings-subnav" aria-label={it.settings.subNavLabel}>
        <div className="settings-subnav__list" role="tablist" aria-label={it.settings.subNavLabel}>
          {visibleTabs.map((tab) => {
            const active = effectiveSection === tab.id;
            return (
              <button
                key={tab.id}
                type="button"
                role="tab"
                aria-selected={active}
                className={
                  active
                    ? 'settings-subnav__tab settings-subnav__tab--active'
                    : 'settings-subnav__tab'
                }
                onClick={() => {
                  setActiveSection(tab.id);
                }}
              >
                {tab.label}
              </button>
            );
          })}
        </div>
      </nav>

      {effectiveSection === 'rates' ? (
        <RatesAndProfilesSection
          stations={stations}
          isAdmin={isAdmin}
          onStationsChanged={loadStationsData}
          onFeedback={handleFeedback}
        />
      ) : effectiveSection === 'general' ? (
        <GeneralSettingsSection isAdmin={isAdmin} onFeedback={handleFeedback} />
      ) : effectiveSection === 'operators' && isAdmin ? (
        <OperatorsSection onFeedback={handleFeedback} />
      ) : effectiveSection === 'agents' && isAdmin ? (
        <AgentsEnrollmentSection
          stations={stations}
          onStationsChanged={loadStationsData}
          onFeedback={handleFeedback}
        />
      ) : (
        <WakeSchedulesSection stations={stations} isAdmin={isAdmin} onFeedback={handleFeedback} />
      )}
    </div>
  );
}
