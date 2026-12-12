// Sezione 2 della scheda CASSA: sessioni chiuse non ancora pagate (inclusi insoluti precedenti; PN-06, PN-07, D-19).

import { Button, Card, IconCheck, StatusBadge } from '@underdome/design-system';
import type { BillView } from '../../api/types';
import { it } from '../../i18n/it';
import { formatCents, formatDateTimeRome, formatDuration } from '../../lib/format';
import { formatStationNumber } from '../stations/liveEstimate';

export interface UnpaidSessionsCardProps {
  unpaidSessions: readonly BillView[];
  payingSessionId: string | null;
  onMarkPaid: (sessionId: string, stationNumber: number) => void;
  onOpenDetail: (sessionId: string) => void;
}

export function UnpaidSessionsCard({
  unpaidSessions,
  payingSessionId,
  onMarkPaid,
  onOpenDetail,
}: UnpaidSessionsCardProps) {
  if (unpaidSessions.length === 0) {
    return null;
  }

  return (
    <section className="cash-section" aria-labelledby="cash-unpaid-heading">
      <Card border="hazard" topBarTone="hazard" padded className="cash-unpaid-card">
        <div className="cash-unpaid-card__header">
          <div>
            <h2 id="cash-unpaid-heading" className="cash-unpaid-card__title">
              {it.cash.unpaid.heading(unpaidSessions.length)}
            </h2>
            <p className="cash-unpaid-card__subtitle">{it.cash.unpaid.subtitle}</p>
          </div>
        </div>

        <ul className="cash-unpaid-list">
          {unpaidSessions.map((bill) => {
            const stationNum = formatStationNumber(bill.stationNumber);
            const isPaying = payingSessionId === bill.sessionId;
            const closedTimestamp = bill.closedAt ?? bill.openedAt;

            return (
              <li key={bill.sessionId} className="cash-unpaid-item">
                <div className="cash-unpaid-item__info">
                  <div className="cash-unpaid-item__primary">
                    <span className="cash-unpaid-item__station">
                      {it.cash.unpaid.stationLabel(stationNum)}
                    </span>
                    <span className="cash-unpaid-item__amount">
                      {formatCents(bill.amountCents)}
                    </span>
                  </div>

                  <div className="cash-unpaid-item__meta">
                    <span>{it.cash.unpaid.closedAtLabel(formatDateTimeRome(closedTimestamp))}</span>
                    <span>{it.cash.unpaid.durationLabel(formatDuration(bill.billedSeconds))}</span>
                    {bill.minimumApplied ? (
                      <StatusBadge tone="yellow" label={it.cash.history.badgeMinimum} />
                    ) : null}
                    {bill.isOverridden ? (
                      <StatusBadge tone="hazard" label={it.cash.history.badgeAdjusted} />
                    ) : null}
                    {bill.unresolvedGaps > 0 ? (
                      <StatusBadge
                        tone="hazard"
                        label={it.cash.history.badgeGaps(bill.unresolvedGaps)}
                      />
                    ) : null}
                  </div>
                </div>

                <div className="cash-unpaid-item__actions">
                  <Button
                    variant="secondary"
                    size="sm"
                    disabled={isPaying}
                    onClick={() => {
                      onOpenDetail(bill.sessionId);
                    }}
                  >
                    {it.cash.unpaid.details}
                  </Button>
                  <Button
                    variant="primary"
                    size="sm"
                    loading={isPaying}
                    disabled={payingSessionId !== null && !isPaying}
                    onClick={() => {
                      onMarkPaid(bill.sessionId, bill.stationNumber);
                    }}
                  >
                    <IconCheck size={16} />
                    {it.cash.unpaid.markPaid}
                  </Button>
                </div>
              </li>
            );
          })}
        </ul>
      </Card>
    </section>
  );
}
