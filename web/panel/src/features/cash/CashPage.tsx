// Scheda CASSA: resoconto del giorno, conti da incassare, storico filtrabile ed export CSV (piano 025; PN-06..09, TR-06, D-19).

import { Button } from '@underdome/design-system';
import { useCallback, useEffect, useState } from 'react';
import { apiClient, backgroundApiClient } from '../../api/client';
import type { DailyReportView, PagedSessionsView, PanelStationView } from '../../api/types';
import { it } from '../../i18n/it';
import { ApiError } from '../../lib/errors';
import { getTodayDateRome } from '../../lib/format';
import { useRealtime } from '../../state/useRealtime';
import { formatStationNumber } from '../stations/liveEstimate';
import { listStations } from '../stations/stationsApi';
import { getDailyReport, markPaid, querySessions } from './cashApi';
import './CashPage.css';
import { DailySummarySection } from './DailySummarySection';
import { SessionDetailModal } from './SessionDetailModal';
import { SessionHistorySection } from './SessionHistorySection';
import type { HistoryFilterState } from './SessionHistorySection';
import { UnpaidSessionsCard } from './UnpaidSessionsCard';

const DEFAULT_PAGE_SIZE = 20;

/** background: true per i refetch automatici (eventi SignalR, riconnessione; piano 032, SC-14). */
interface LoadOptions {
  background?: boolean;
}

function pickClient(options: LoadOptions) {
  return options.background === true ? backgroundApiClient : apiClient;
}

interface ToastState {
  tone: 'info' | 'error';
  message: string;
}

export function CashPage() {
  const { subscribe, onReconnected } = useRealtime();
  const [todayDate] = useState<string>(() => getTodayDateRome());
  const [selectedDate, setSelectedDate] = useState<string>(todayDate);

  const [report, setReport] = useState<DailyReportView | null>(null);
  const [reportLoading, setReportLoading] = useState<boolean>(true);
  const [reportError, setReportError] = useState<string | null>(null);

  const [stations, setStations] = useState<PanelStationView[]>([]);

  const [filters, setFilters] = useState<HistoryFilterState>({
    from: '',
    to: '',
    stationId: '',
    paymentStatus: '',
    page: 1,
    pageSize: DEFAULT_PAGE_SIZE,
  });
  const [historyData, setHistoryData] = useState<PagedSessionsView | null>(null);
  const [historyLoading, setHistoryLoading] = useState<boolean>(true);
  const [historyError, setHistoryError] = useState<string | null>(null);

  const [selectedSessionId, setSelectedSessionId] = useState<string | null>(null);
  const [payingSessionId, setPayingSessionId] = useState<string | null>(null);
  const [toast, setToast] = useState<ToastState | null>(null);

  const loadReport = useCallback(async (date: string, options: LoadOptions = {}) => {
    setReportLoading(true);
    setReportError(null);
    try {
      const loaded = await getDailyReport(date, pickClient(options));
      setReport(loaded);
    } catch (err: unknown) {
      setReportError(err instanceof ApiError ? err.message : it.cash.loadError);
    } finally {
      setReportLoading(false);
    }
  }, []);

  const loadStations = useCallback(async (options: LoadOptions = {}) => {
    try {
      const loaded = await listStations(pickClient(options));
      setStations(loaded);
    } catch {
      // Mantiene eventuale elenco precedente: il filtro postazione resta comunque usabile con "Tutte".
    }
  }, []);

  const loadHistory = useCallback(
    async (currentFilters: HistoryFilterState, options: LoadOptions = {}) => {
      if (
        currentFilters.from.length > 0 &&
        currentFilters.to.length > 0 &&
        currentFilters.from > currentFilters.to
      ) {
        setHistoryLoading(false);
        return;
      }

      setHistoryLoading(true);
      setHistoryError(null);
      try {
        const loaded = await querySessions(
          {
            from: currentFilters.from,
            to: currentFilters.to,
            stationId: currentFilters.stationId,
            paymentStatus: currentFilters.paymentStatus,
            page: currentFilters.page,
            pageSize: currentFilters.pageSize,
          },
          pickClient(options),
        );
        setHistoryData(loaded);
      } catch (err: unknown) {
        setHistoryError(err instanceof ApiError ? err.message : it.cash.history.loadError);
      } finally {
        setHistoryLoading(false);
      }
    },
    [],
  );

  useEffect(() => {
    let cancelled = false;
    void getDailyReport(selectedDate)
      .then((loaded) => {
        if (cancelled) {
          return;
        }
        setReport(loaded);
        setReportError(null);
        setReportLoading(false);
      })
      .catch((err: unknown) => {
        if (cancelled) {
          return;
        }
        setReportError(err instanceof ApiError ? err.message : it.cash.loadError);
        setReportLoading(false);
      });

    return () => {
      cancelled = true;
    };
  }, [selectedDate]);

  useEffect(() => {
    let cancelled = false;
    void listStations()
      .then((loaded) => {
        if (!cancelled) {
          setStations(loaded);
        }
      })
      .catch(() => {
        // Mantiene eventuale elenco precedente.
      });

    return () => {
      cancelled = true;
    };
  }, []);

  useEffect(() => {
    if (filters.from.length > 0 && filters.to.length > 0 && filters.from > filters.to) {
      return;
    }

    let cancelled = false;
    void querySessions({
      from: filters.from,
      to: filters.to,
      stationId: filters.stationId,
      paymentStatus: filters.paymentStatus,
      page: filters.page,
      pageSize: filters.pageSize,
    })
      .then((loaded) => {
        if (cancelled) {
          return;
        }
        setHistoryData(loaded);
        setHistoryError(null);
        setHistoryLoading(false);
      })
      .catch((err: unknown) => {
        if (cancelled) {
          return;
        }
        setHistoryError(err instanceof ApiError ? err.message : it.cash.history.loadError);
        setHistoryLoading(false);
      });

    return () => {
      cancelled = true;
    };
  }, [filters]);

  // Aggiornamento automatico su eventi real-time (SessionClosed, StationChanged) e riconnessione.
  useEffect(() => {
    const background: LoadOptions = { background: true };
    const unsubClosed = subscribe('SessionClosed', () => {
      void loadReport(selectedDate, background);
      void loadHistory(filters, background);
    });
    const unsubStation = subscribe('StationChanged', () => {
      void loadReport(selectedDate, background);
    });
    const unsubReconnected = onReconnected(() => {
      void loadReport(selectedDate, background);
      void loadHistory(filters, background);
      void loadStations(background);
    });

    return () => {
      unsubClosed();
      unsubStation();
      unsubReconnected();
    };
  }, [subscribe, onReconnected, selectedDate, filters, loadReport, loadHistory, loadStations]);

  const handleMarkPaid = useCallback(
    async (sessionId: string, stationNumber: number) => {
      setPayingSessionId(sessionId);
      setToast(null);
      try {
        await markPaid(sessionId);
        setToast({
          tone: 'info',
          message: it.cash.markPaidSuccess(formatStationNumber(stationNumber)),
        });
        await Promise.all([loadReport(selectedDate), loadHistory(filters)]);
      } catch (err: unknown) {
        setToast({
          tone: 'error',
          message: err instanceof ApiError ? err.message : it.errors.generic,
        });
      } finally {
        setPayingSessionId(null);
      }
    },
    [selectedDate, filters, loadReport, loadHistory],
  );

  const handleSessionUpdated = useCallback(() => {
    void loadReport(selectedDate);
    void loadHistory(filters);
  }, [selectedDate, filters, loadReport, loadHistory]);

  return (
    <div className="cash-page">
      {toast !== null ? (
        <div
          className={
            toast.tone === 'error' ? 'cash-toast cash-toast--error' : 'cash-toast cash-toast--info'
          }
          role={toast.tone === 'error' ? 'alert' : 'status'}
        >
          <span>{toast.message}</span>
          <Button
            variant="ghost"
            size="sm"
            onClick={() => {
              setToast(null);
            }}
          >
            {it.cash.dismiss}
          </Button>
        </div>
      ) : null}

      <DailySummarySection
        selectedDate={selectedDate}
        todayDate={todayDate}
        report={report}
        loading={reportLoading}
        error={reportError}
        onSelectDate={setSelectedDate}
        onRetry={() => {
          void loadReport(selectedDate);
        }}
      />

      <UnpaidSessionsCard
        unpaidSessions={report?.unpaidSessions ?? []}
        payingSessionId={payingSessionId}
        onMarkPaid={(sessionId, stationNumber) => {
          void handleMarkPaid(sessionId, stationNumber);
        }}
        onOpenDetail={setSelectedSessionId}
      />

      <SessionHistorySection
        filters={filters}
        stations={stations}
        data={historyData}
        loading={historyLoading}
        error={historyError}
        payingSessionId={payingSessionId}
        onFiltersChange={setFilters}
        onOpenDetail={setSelectedSessionId}
        onMarkPaid={(sessionId, stationNumber) => {
          void handleMarkPaid(sessionId, stationNumber);
        }}
        onRetry={() => {
          void loadHistory(filters);
        }}
      />

      <SessionDetailModal
        sessionId={selectedSessionId}
        onClose={() => {
          setSelectedSessionId(null);
        }}
        onSessionUpdated={handleSessionUpdated}
      />
    </div>
  );
}
