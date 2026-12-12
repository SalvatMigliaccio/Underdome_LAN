// Sezione 3 della scheda CASSA: storico sessioni filtrabile, paginato ed export CSV (PN-08).

import {
  Button,
  Card,
  DataTable,
  FormField,
  IconDownload,
  SectionHeading,
  Select,
  StatusBadge,
  TextInput,
} from '@underdome/design-system';
import { PaymentStatus, SessionStatus } from '../../api/types';
import type { PagedSessionsView, PanelStationView } from '../../api/types';
import { it } from '../../i18n/it';
import { formatCents, formatDateTimeRome, formatDuration } from '../../lib/format';
import { formatStationNumber } from '../stations/liveEstimate';
import { buildExportCsvUrl } from './cashApi';
import type { PaymentStatusFilter } from './cashApi';

export interface HistoryFilterState {
  from: string;
  to: string;
  stationId: string;
  paymentStatus: PaymentStatusFilter;
  page: number;
  pageSize: number;
}

export interface SessionHistorySectionProps {
  filters: HistoryFilterState;
  stations: readonly PanelStationView[];
  data: PagedSessionsView | null;
  loading: boolean;
  error: string | null;
  payingSessionId: string | null;
  onFiltersChange: (next: HistoryFilterState) => void;
  onOpenDetail: (sessionId: string) => void;
  onMarkPaid: (sessionId: string, stationNumber: number) => void;
  onRetry: () => void;
}

export function SessionHistorySection({
  filters,
  stations,
  data,
  loading,
  error,
  payingSessionId,
  onFiltersChange,
  onOpenDetail,
  onMarkPaid,
  onRetry,
}: SessionHistorySectionProps) {
  const hasInvalidDateRange =
    filters.from.length > 0 && filters.to.length > 0 && filters.from > filters.to;

  const hasActiveFilters =
    filters.from.length > 0 ||
    filters.to.length > 0 ||
    filters.stationId.length > 0 ||
    filters.paymentStatus.length > 0;

  const exportCsvUrl = buildExportCsvUrl({
    from: filters.from,
    to: filters.to,
    stationId: filters.stationId,
    paymentStatus: filters.paymentStatus,
  });

  const totalCount = data?.totalCount ?? 0;
  const pageSize = data?.pageSize ?? filters.pageSize;
  const totalPages = Math.max(1, Math.ceil(totalCount / pageSize));
  const currentPage = data?.page ?? filters.page;

  const updateFilter = (patch: Partial<HistoryFilterState>) => {
    onFiltersChange({
      ...filters,
      ...patch,
      page: patch.page ?? 1,
    });
  };

  return (
    <section className="cash-section" aria-labelledby="cash-history-heading">
      <div className="cash-section__header">
        <SectionHeading id="cash-history-heading" level="h2">
          {it.cash.history.heading}
        </SectionHeading>

        <a
          href={exportCsvUrl}
          download
          className="ud-btn ud-btn--secondary cash-export-link"
          aria-disabled={hasInvalidDateRange || undefined}
          onClick={(event) => {
            if (hasInvalidDateRange) {
              event.preventDefault();
            }
          }}
        >
          <IconDownload size={16} />
          {it.cash.history.exportCsv}
        </a>
      </div>

      <Card border="standard" topBarTone="accent" padded className="cash-history-card">
        <div className="cash-filters-grid">
          <FormField label={it.cash.history.filterFrom}>
            <TextInput
              type="date"
              value={filters.from}
              onChange={(event) => {
                updateFilter({ from: event.target.value });
              }}
            />
          </FormField>

          <FormField label={it.cash.history.filterTo}>
            <TextInput
              type="date"
              value={filters.to}
              onChange={(event) => {
                updateFilter({ to: event.target.value });
              }}
            />
          </FormField>

          <FormField label={it.cash.history.filterStation}>
            <Select
              value={filters.stationId}
              onChange={(event) => {
                updateFilter({ stationId: event.target.value });
              }}
            >
              <option value="">{it.cash.history.filterStationAll}</option>
              {stations.map((station) => (
                <option key={station.id} value={station.id}>
                  {`${formatStationNumber(station.number)} · ${station.displayName}`}
                </option>
              ))}
            </Select>
          </FormField>

          <FormField label={it.cash.history.filterPayment}>
            <Select
              value={filters.paymentStatus}
              onChange={(event) => {
                updateFilter({ paymentStatus: event.target.value as PaymentStatusFilter });
              }}
            >
              <option value="">{it.cash.history.filterPaymentAll}</option>
              <option value="Paid">{it.cash.history.filterPaymentPaid}</option>
              <option value="Unpaid">{it.cash.history.filterPaymentUnpaid}</option>
            </Select>
          </FormField>
        </div>

        {hasActiveFilters ? (
          <div className="cash-filters-actions">
            <Button
              variant="ghost"
              size="sm"
              onClick={() => {
                onFiltersChange({
                  ...filters,
                  from: '',
                  to: '',
                  stationId: '',
                  paymentStatus: '',
                  page: 1,
                });
              }}
            >
              {it.cash.history.resetFilters}
            </Button>
          </div>
        ) : null}

        {hasInvalidDateRange ? (
          <p className="cash-inline-error" role="alert">
            {it.cash.history.invalidDateRange}
          </p>
        ) : null}

        {error !== null ? (
          <div className="cash-error-box" role="alert">
            <p>{error}</p>
            <Button variant="secondary" size="sm" onClick={onRetry}>
              {it.cash.retry}
            </Button>
          </div>
        ) : null}

        {loading && data === null ? (
          <p className="cash-state-message" role="status">
            {it.cash.history.loading}
          </p>
        ) : null}

        {data !== null && data.items.length === 0 ? (
          <p className="cash-empty-copy">{it.cash.history.empty}</p>
        ) : null}

        {data !== null && data.items.length > 0 ? (
          <>
            <DataTable caption={it.cash.history.caption} captionHidden>
              <thead>
                <tr>
                  <th scope="col">{it.cash.history.colStation}</th>
                  <th scope="col">{it.cash.history.colOpened}</th>
                  <th scope="col">{it.cash.history.colClosed}</th>
                  <th scope="col" className="ud-table__num">
                    {it.cash.history.colDuration}
                  </th>
                  <th scope="col" className="ud-table__num">
                    {it.cash.history.colAmount}
                  </th>
                  <th scope="col">{it.cash.history.colPayment}</th>
                  <th scope="col">{it.cash.history.colNotes}</th>
                  <th scope="col">{it.cash.history.colActions}</th>
                </tr>
              </thead>
              <tbody>
                {data.items.map((item) => {
                  const isOpen = item.status === SessionStatus.Open;
                  const isPaid = item.paymentStatus === PaymentStatus.Paid;
                  const canMarkPaid = !isOpen && !isPaid;
                  const isPaying = payingSessionId === item.sessionId;

                  return (
                    <tr key={item.sessionId}>
                      <td className="cash-cell-mono">
                        {`${formatStationNumber(item.stationNumber)} · ${item.stationDisplayName}`}
                      </td>
                      <td className="cash-cell-nowrap">{formatDateTimeRome(item.openedAt)}</td>
                      <td className="cash-cell-nowrap">
                        {item.closedAt !== null ? formatDateTimeRome(item.closedAt) : '—'}
                      </td>
                      <td className="ud-table__num">{formatDuration(item.billedSeconds)}</td>
                      <td className="ud-table__num cash-cell-amount">
                        {formatCents(item.amountCents)}
                      </td>
                      <td>
                        {isOpen ? (
                          <StatusBadge tone="accent" label={it.cash.history.statusOpen} />
                        ) : isPaid ? (
                          <StatusBadge tone="phosphor" label={it.cash.history.statusPaid} />
                        ) : (
                          <StatusBadge tone="hazard" label={it.cash.history.statusUnpaid} />
                        )}
                      </td>
                      <td>
                        <div className="cash-table-badges">
                          {item.hasAdjustments || item.isOverridden ? (
                            <StatusBadge tone="hazard" label={it.cash.history.badgeAdjusted} />
                          ) : null}
                          {item.minimumApplied ? (
                            <StatusBadge tone="yellow" label={it.cash.history.badgeMinimum} />
                          ) : null}
                          {item.unresolvedGaps > 0 ? (
                            <StatusBadge
                              tone="hazard"
                              label={it.cash.history.badgeGaps(item.unresolvedGaps)}
                            />
                          ) : null}
                        </div>
                      </td>
                      <td>
                        <div className="cash-table-actions">
                          <Button
                            variant="secondary"
                            size="sm"
                            onClick={() => {
                              onOpenDetail(item.sessionId);
                            }}
                          >
                            {it.cash.history.detailsButton}
                          </Button>
                          {canMarkPaid ? (
                            <Button
                              variant="primary"
                              size="sm"
                              loading={isPaying}
                              disabled={payingSessionId !== null && !isPaying}
                              onClick={() => {
                                onMarkPaid(item.sessionId, item.stationNumber);
                              }}
                            >
                              {it.cash.history.markPaidButton}
                            </Button>
                          ) : null}
                        </div>
                      </td>
                    </tr>
                  );
                })}
              </tbody>
            </DataTable>

            <div className="cash-pagination">
              <span className="cash-pagination__info">
                {it.cash.history.paginationInfo(currentPage, totalPages, totalCount)}
              </span>
              <div className="cash-pagination__controls">
                <Button
                  variant="secondary"
                  size="sm"
                  disabled={loading || currentPage <= 1}
                  onClick={() => {
                    onFiltersChange({ ...filters, page: Math.max(1, currentPage - 1) });
                  }}
                >
                  {it.cash.history.prevPage}
                </Button>
                <Button
                  variant="secondary"
                  size="sm"
                  disabled={loading || currentPage >= totalPages}
                  onClick={() => {
                    onFiltersChange({ ...filters, page: currentPage + 1 });
                  }}
                >
                  {it.cash.history.nextPage}
                </Button>
              </div>
            </div>
          </>
        ) : null}
      </Card>
    </section>
  );
}
