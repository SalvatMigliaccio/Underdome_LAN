// Striscia dei 4 KPI giornalieri in fondo alla scheda POSTAZIONI (Q41, piano 024 par. 5.1).

import { Card } from '@underdome/design-system';
import type { DailyReportView } from '../../api/types';
import { it } from '../../i18n/it';
import { formatCents } from '../../lib/format';

export interface DailyKpiStripProps {
  dailyReport: DailyReportView | null;
  openAlertsCount: number;
  onGoToCashier: () => void;
  onOpenAlerts: () => void;
}

export function DailyKpiStrip({
  dailyReport,
  openAlertsCount,
  onGoToCashier,
  onOpenAlerts,
}: DailyKpiStripProps) {
  const paidRevenueText =
    dailyReport !== null ? formatCents(dailyReport.paidTotalCents) : formatCents(0);
  const closedSessionsCount = dailyReport !== null ? dailyReport.totalClosedSessions : 0;
  const unpaidCount = dailyReport !== null ? dailyReport.unpaidSessions.length : 0;

  return (
    <section className="stations-kpi-strip" aria-label={it.stations.kpi.todayRevenue}>
      <Card border="standard" padded className="stations-kpi-card">
        <span className="stations-kpi-card__label">{it.stations.kpi.todayRevenue}</span>
        <span className="stations-kpi-card__value stations-kpi-card__value--yellow">
          {paidRevenueText}
        </span>
      </Card>

      <Card border="standard" padded className="stations-kpi-card">
        <span className="stations-kpi-card__label">{it.stations.kpi.closedSessions}</span>
        <span className="stations-kpi-card__value">{String(closedSessionsCount)}</span>
      </Card>

      <button
        type="button"
        className="stations-kpi-button"
        aria-label={it.stations.kpi.goToCashierAria}
        onClick={onGoToCashier}
      >
        <span className="stations-kpi-card__label">{it.stations.kpi.unpaidBills}</span>
        <span className="stations-kpi-card__value stations-kpi-card__value--hazard">
          {it.stations.kpi.unpaidCount(unpaidCount)}
        </span>
      </button>

      <button
        type="button"
        className="stations-kpi-button"
        aria-label={it.stations.kpi.openAlertsAria}
        onClick={onOpenAlerts}
      >
        <span className="stations-kpi-card__label">{it.stations.kpi.openAlerts}</span>
        <span
          className={
            openAlertsCount > 0
              ? 'stations-kpi-card__value stations-kpi-card__value--hazard'
              : 'stations-kpi-card__value stations-kpi-card__value--phosphor'
          }
        >
          {String(openAlertsCount)}
        </span>
      </button>
    </section>
  );
}
