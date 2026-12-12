// Sezione 1 della scheda CASSA: selettore data (Europe/Rome), 4 KPI giornalieri e tabella per postazione (PN-07).

import { Button, Card, DataTable, SectionHeading, TextInput } from '@underdome/design-system';
import type { DailyReportView } from '../../api/types';
import { it } from '../../i18n/it';
import { formatCents, formatDuration, shiftIsoDate } from '../../lib/format';
import { formatStationNumber } from '../stations/liveEstimate';

export interface DailySummarySectionProps {
  selectedDate: string;
  todayDate: string;
  report: DailyReportView | null;
  loading: boolean;
  error: string | null;
  onSelectDate: (nextDate: string) => void;
  onRetry: () => void;
}

export function DailySummarySection({
  selectedDate,
  todayDate,
  report,
  loading,
  error,
  onSelectDate,
  onRetry,
}: DailySummarySectionProps) {
  const yesterdayDate = shiftIsoDate(todayDate, -1);
  const isToday = selectedDate === todayDate;
  const isYesterday = selectedDate === yesterdayDate;

  return (
    <section className="cash-section" aria-labelledby="cash-daily-heading">
      <div className="cash-section__header">
        <SectionHeading id="cash-daily-heading" level="h1">
          {it.cash.daily.heading}
        </SectionHeading>

        <div className="cash-date-controls">
          <Button
            variant="secondary"
            size="sm"
            aria-label={it.cash.daily.prevDay}
            onClick={() => {
              onSelectDate(shiftIsoDate(selectedDate, -1));
            }}
          >
            <svg
              width="16"
              height="16"
              viewBox="0 0 24 24"
              fill="none"
              stroke="currentColor"
              strokeWidth="2"
              strokeLinecap="round"
              strokeLinejoin="round"
              aria-hidden="true"
            >
              <polyline points="15 18 9 12 15 6" />
            </svg>
          </Button>

          <label className="cash-date-input-wrap">
            <span className="ud-sr-only">{it.cash.daily.dateLabel}</span>
            <TextInput
              type="date"
              aria-label={it.cash.daily.dateLabel}
              value={selectedDate}
              className="cash-date-input"
              onChange={(event) => {
                if (event.target.value.length > 0) {
                  onSelectDate(event.target.value);
                }
              }}
            />
          </label>

          <Button
            variant="secondary"
            size="sm"
            aria-label={it.cash.daily.nextDay}
            onClick={() => {
              onSelectDate(shiftIsoDate(selectedDate, 1));
            }}
          >
            <svg
              width="16"
              height="16"
              viewBox="0 0 24 24"
              fill="none"
              stroke="currentColor"
              strokeWidth="2"
              strokeLinecap="round"
              strokeLinejoin="round"
              aria-hidden="true"
            >
              <polyline points="9 18 15 12 9 6" />
            </svg>
          </Button>

          <Button
            variant={isYesterday ? 'chip-active' : 'chip'}
            size="sm"
            onClick={() => {
              onSelectDate(yesterdayDate);
            }}
          >
            {it.cash.daily.yesterday}
          </Button>

          <Button
            variant={isToday ? 'chip-active' : 'chip'}
            size="sm"
            onClick={() => {
              onSelectDate(todayDate);
            }}
          >
            {it.cash.daily.today}
          </Button>
        </div>
      </div>

      {error !== null ? (
        <div className="cash-error-box" role="alert">
          <p>{error}</p>
          <Button variant="secondary" size="sm" onClick={onRetry}>
            {it.cash.retry}
          </Button>
        </div>
      ) : null}

      {loading && report === null ? (
        <p className="cash-state-message" role="status">
          {it.cash.loading}
        </p>
      ) : null}

      {report !== null ? (
        <>
          <div className="cash-kpi-grid">
            <Card border="standard" topBarTone="phosphor" padded className="cash-kpi-card">
              <span className="cash-kpi-card__label">{it.cash.daily.kpiPaid}</span>
              <span className="cash-kpi-card__value cash-kpi-card__value--phosphor">
                {formatCents(report.paidTotalCents)}
              </span>
              <span className="cash-kpi-card__sub">
                {it.cash.daily.sessionsCountSub(report.paidSessionsCount)}
              </span>
            </Card>

            <Card
              border={report.unpaidTotalCents > 0 ? 'hazard' : 'standard'}
              topBarTone={report.unpaidTotalCents > 0 ? 'hazard' : undefined}
              padded
              className="cash-kpi-card"
            >
              <span className="cash-kpi-card__label">{it.cash.daily.kpiUnpaid}</span>
              <span
                className={
                  report.unpaidTotalCents > 0
                    ? 'cash-kpi-card__value cash-kpi-card__value--hazard'
                    : 'cash-kpi-card__value'
                }
              >
                {formatCents(report.unpaidTotalCents)}
              </span>
              <span className="cash-kpi-card__sub">
                {it.cash.daily.sessionsCountSub(report.unpaidSessionsCount)}
              </span>
            </Card>

            <Card border="standard" topBarTone="yellow" padded className="cash-kpi-card">
              <span className="cash-kpi-card__label">{it.cash.daily.kpiGrandTotal}</span>
              <span className="cash-kpi-card__value cash-kpi-card__value--yellow">
                {formatCents(report.grandTotalCents)}
              </span>
              <span className="cash-kpi-card__sub">
                {it.cash.daily.sessionsCountSub(report.totalClosedSessions)}
              </span>
            </Card>

            <Card border="standard" topBarTone="accent" padded className="cash-kpi-card">
              <span className="cash-kpi-card__label">{it.cash.daily.kpiClosedSessions}</span>
              <span className="cash-kpi-card__value">{String(report.totalClosedSessions)}</span>
              <span className="cash-kpi-card__sub">
                {it.cash.daily.openSessionsSub(report.openSessionsCount)}
              </span>
            </Card>
          </div>

          <Card border="standard" topBarTone="accent" padded className="cash-bystation-card">
            <h2 className="cash-subsection-title">{it.cash.daily.byStationHeading}</h2>

            {report.byStation.length === 0 ? (
              <p className="cash-empty-copy">{it.cash.daily.byStationEmpty}</p>
            ) : (
              <DataTable caption={it.cash.daily.byStationCaption} captionHidden>
                <thead>
                  <tr>
                    <th scope="col">{it.cash.daily.colStation}</th>
                    <th scope="col" className="ud-table__num">
                      {it.cash.daily.colSessions}
                    </th>
                    <th scope="col" className="ud-table__num">
                      {it.cash.daily.colEffectiveHours}
                    </th>
                    <th scope="col" className="ud-table__num">
                      {it.cash.daily.colBilledHours}
                    </th>
                    <th scope="col" className="ud-table__num">
                      {it.cash.daily.colRevenue}
                    </th>
                  </tr>
                </thead>
                <tbody>
                  {report.byStation.map((row) => (
                    <tr key={row.stationId}>
                      <td className="cash-cell-mono">
                        {`${formatStationNumber(row.stationNumber)} · ${row.displayName}`}
                      </td>
                      <td className="ud-table__num">{String(row.sessionsCount)}</td>
                      <td className="ud-table__num">{formatDuration(row.effectiveSeconds)}</td>
                      <td className="ud-table__num">{formatDuration(row.billedSeconds)}</td>
                      <td className="ud-table__num cash-cell-amount">
                        {formatCents(row.totalCents)}
                      </td>
                    </tr>
                  ))}
                </tbody>
              </DataTable>
            )}
          </Card>
        </>
      ) : null}
    </section>
  );
}
