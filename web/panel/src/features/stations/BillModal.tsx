// Modale conto fine sessione: dettaglio server, risoluzione buchi TR-06, rettifica PN-09, chiusura D-19.

import { Button, FormField, Modal, StatusBadge, TextInput } from '@underdome/design-system';
import { useCallback, useEffect, useState } from 'react';
import { apiClient, backgroundApiClient } from '../../api/client';
import type { BillView, SessionDetailView } from '../../api/types';
import { it } from '../../i18n/it';
import { ApiError } from '../../lib/errors';
import { formatCents, formatDuration, formatTimeRome } from '../../lib/format';
import { formatStationNumber } from './liveEstimate';
import {
  adjustSession,
  getSessionDetail,
  resolveSessionGap,
  settleSessionBill,
} from './stationsApi';

export interface BillModalProps {
  sessionId: string | null;
  initialBill?: BillView | null;
  onClose: () => void;
  onSettled: (bill: BillView, paid: boolean) => void;
  /** Aperta automaticamente da SessionClosed: il caricamento del dettaglio è di background (piano 032, SC-14). */
  openedAutomatically?: boolean;
}

function parseEuroToCents(raw: string): number | null {
  const normalized = raw.trim().replace(',', '.');
  if (normalized.length === 0) {
    return null;
  }
  const match = /^(\d+)(?:\.(\d{1,2}))?$/.exec(normalized);
  if (match === null) {
    return Number.NaN;
  }
  const euros = Number.parseInt(match[1] ?? '0', 10);
  const centsPart = (match[2] ?? '').padEnd(2, '0');
  const cents = Number.parseInt(centsPart, 10);
  return euros * 100 + cents;
}

export function BillModal({
  sessionId,
  initialBill = null,
  onClose,
  onSettled,
  openedAutomatically = false,
}: BillModalProps) {
  if (sessionId === null) {
    return null;
  }

  return (
    <BillModalContent
      key={sessionId}
      sessionId={sessionId}
      initialBill={initialBill}
      onClose={onClose}
      onSettled={onSettled}
      openedAutomatically={openedAutomatically}
    />
  );
}

interface BillModalContentProps {
  sessionId: string;
  initialBill: BillView | null;
  onClose: () => void;
  onSettled: (bill: BillView, paid: boolean) => void;
  openedAutomatically: boolean;
}

function BillModalContent({
  sessionId,
  initialBill,
  onClose,
  onSettled,
  openedAutomatically,
}: BillModalContentProps) {
  const [detail, setDetail] = useState<SessionDetailView | null>(null);
  const [billOverride, setBillOverride] = useState<BillView | null>(initialBill);
  const [loading, setLoading] = useState<boolean>(true);
  const [submitting, setSubmitting] = useState<boolean>(false);
  const [error, setError] = useState<string | null>(null);
  const [feedback, setFeedback] = useState<string | null>(null);

  const [showAdjust, setShowAdjust] = useState<boolean>(false);
  const [adjustReason, setAdjustReason] = useState<string>('');
  const [adjustAmount, setAdjustAmount] = useState<string>('');
  const [adjustError, setAdjustError] = useState<string | null>(null);
  // Solo il caricamento all'apertura dipende da come è stata aperta la modale (piano 032).
  const [openingClient] = useState(() => (openedAutomatically ? backgroundApiClient : apiClient));

  const loadDetail = useCallback(async (id: string) => {
    setLoading(true);
    setError(null);
    try {
      const loaded = await getSessionDetail(id);
      setDetail(loaded);
      setBillOverride(loaded.bill);
    } catch (err: unknown) {
      setError(err instanceof ApiError ? err.message : it.errors.generic);
    } finally {
      setLoading(false);
    }
  }, []);

  useEffect(() => {
    let cancelled = false;
    void getSessionDetail(sessionId, openingClient)
      .then((loaded) => {
        if (cancelled) {
          return;
        }
        setDetail(loaded);
        setBillOverride(loaded.bill);
        setError(null);
        setLoading(false);
      })
      .catch((err: unknown) => {
        if (cancelled) {
          return;
        }
        setError(err instanceof ApiError ? err.message : it.errors.generic);
        setLoading(false);
      });

    return () => {
      cancelled = true;
    };
  }, [sessionId, openingClient]);

  const bill = detail?.bill ?? billOverride;
  const stationNum = bill !== null ? formatStationNumber(bill.stationNumber) : '--';
  const gaps = detail?.gaps ?? [];

  const handleResolveGap = async (gapEventId: string, billable: boolean) => {
    setSubmitting(true);
    setError(null);
    setFeedback(null);
    try {
      const updatedBill = await resolveSessionGap(sessionId, gapEventId, billable);
      setBillOverride(updatedBill);
      await loadDetail(sessionId);
    } catch (err: unknown) {
      setError(err instanceof ApiError ? err.message : it.errors.generic);
    } finally {
      setSubmitting(false);
    }
  };

  const handleApplyAdjust = async () => {
    const trimmedReason = adjustReason.trim();
    if (trimmedReason.length === 0) {
      setAdjustError(it.stations.billModal.adjustReasonRequired);
      return;
    }

    const parsedCents = parseEuroToCents(adjustAmount);
    if (parsedCents !== null && Number.isNaN(parsedCents)) {
      setAdjustError(it.stations.billModal.adjustAmountInvalid);
      return;
    }

    setAdjustError(null);
    setSubmitting(true);
    setError(null);
    setFeedback(null);
    try {
      const updatedBill = await adjustSession(sessionId, {
        reason: trimmedReason,
        amountOverrideCents: parsedCents,
      });
      setBillOverride(updatedBill);
      setAdjustReason('');
      setAdjustAmount('');
      setShowAdjust(false);
      setFeedback(it.stations.billModal.adjustSuccess);
      await loadDetail(sessionId);
    } catch (err: unknown) {
      setError(err instanceof ApiError ? err.message : it.errors.generic);
    } finally {
      setSubmitting(false);
    }
  };

  const handleSettle = async (paid: boolean) => {
    setSubmitting(true);
    setError(null);
    try {
      const settledBill = await settleSessionBill(sessionId, paid);
      onSettled(settledBill, paid);
    } catch (err: unknown) {
      setError(err instanceof ApiError ? err.message : it.errors.generic);
    } finally {
      setSubmitting(false);
    }
  };

  return (
    <Modal
      open
      title={it.stations.billModal.title(stationNum)}
      closeLabel={it.stations.closeModal}
      onClose={onClose}
      size="md"
      footer={
        <>
          <Button
            variant="secondary"
            disabled={submitting || loading}
            onClick={() => {
              void handleSettle(false);
            }}
          >
            {it.stations.billModal.settleUnpaid}
          </Button>
          <Button
            variant="primary"
            loading={submitting}
            disabled={loading}
            onClick={() => {
              void handleSettle(true);
            }}
          >
            {it.stations.billModal.settlePaid}
          </Button>
        </>
      }
    >
      <div className="stations-modal-stack">
        {loading && bill === null ? (
          <p className="stations-modal-copy">{it.stations.billModal.loading}</p>
        ) : null}

        {error !== null ? (
          <p className="stations-inline-error" role="alert">
            {error}
          </p>
        ) : null}

        {feedback !== null ? (
          <p className="stations-inline-feedback" role="status">
            {feedback}
          </p>
        ) : null}

        {bill !== null ? (
          <>
            <div className="stations-bill-amount-box">
              <span className="stations-bill-amount-box__label">
                {it.stations.billModal.totalAmount}
              </span>
              <span className="stations-bill-amount-box__value">
                {formatCents(bill.amountCents)}
              </span>
              <div className="stations-bill-amount-box__badges">
                {bill.minimumApplied ? (
                  <StatusBadge tone="yellow" label={it.stations.billModal.minimumAppliedBadge} />
                ) : null}
                {bill.isOverridden ? (
                  <StatusBadge tone="hazard" label={it.stations.billModal.overriddenBadge} />
                ) : null}
              </div>
            </div>

            <dl className="stations-tech-grid">
              <div>
                <dt>{it.stations.billModal.openedAt}</dt>
                <dd>{formatTimeRome(bill.openedAt)}</dd>
              </div>
              <div>
                <dt>{it.stations.billModal.startedAt}</dt>
                <dd>
                  {bill.timeStartedAt !== null
                    ? formatTimeRome(bill.timeStartedAt)
                    : it.stations.billModal.notStarted}
                </dd>
              </div>
              <div>
                <dt>{it.stations.billModal.closedAt}</dt>
                <dd>{bill.closedAt !== null ? formatTimeRome(bill.closedAt) : '—'}</dd>
              </div>
              <div>
                <dt>{it.stations.billModal.effectiveDuration}</dt>
                <dd>{formatDuration(bill.effectiveSeconds)}</dd>
              </div>
              <div>
                <dt>{it.stations.billModal.billedDuration}</dt>
                <dd>{formatDuration(bill.billedSeconds)}</dd>
              </div>
              <div>
                <dt>{it.stations.billModal.pausedDuration}</dt>
                <dd>{formatDuration(bill.pausedSeconds)}</dd>
              </div>
              <div>
                <dt>{it.stations.billModal.rate}</dt>
                <dd>{it.stations.ratePerHour(formatCents(bill.rateCentsPerHour))}</dd>
              </div>
            </dl>
          </>
        ) : null}

        {gaps.length > 0 ? (
          <section className="stations-bill-gaps">
            <h3 className="stations-actions-section__title">{it.stations.billModal.gapsHeading}</h3>
            <ul className="stations-bill-gaps__list">
              {gaps.map((gap) => {
                const statusLabel = !gap.resolved
                  ? it.stations.billModal.gapStatusUnresolved
                  : gap.billable
                    ? it.stations.billModal.gapStatusBillable
                    : it.stations.billModal.gapStatusNotBillable;
                return (
                  <li key={gap.gapEventId} className="stations-bill-gaps__item">
                    <div className="stations-bill-gaps__info">
                      <span>
                        {it.stations.billModal.gapRange(
                          formatTimeRome(gap.from),
                          formatTimeRome(gap.to),
                        )}
                      </span>
                      <StatusBadge
                        tone={!gap.resolved ? 'hazard' : gap.billable ? 'yellow' : 'muted'}
                        label={statusLabel}
                      />
                    </div>
                    <div className="stations-bill-gaps__actions">
                      <Button
                        variant={gap.resolved && gap.billable ? 'chip-active' : 'chip'}
                        size="sm"
                        disabled={submitting}
                        onClick={() => {
                          void handleResolveGap(gap.gapEventId, true);
                        }}
                      >
                        {it.stations.billModal.gapBillableBtn}
                      </Button>
                      <Button
                        variant={gap.resolved && !gap.billable ? 'chip-active' : 'chip'}
                        size="sm"
                        disabled={submitting}
                        onClick={() => {
                          void handleResolveGap(gap.gapEventId, false);
                        }}
                      >
                        {it.stations.billModal.gapNotBillableBtn}
                      </Button>
                    </div>
                  </li>
                );
              })}
            </ul>
          </section>
        ) : null}

        <div className="stations-bill-adjust">
          <Button
            variant="ghost"
            size="sm"
            onClick={() => {
              setShowAdjust((prev) => !prev);
              setAdjustError(null);
            }}
          >
            {showAdjust ? it.stations.billModal.adjustClose : it.stations.billModal.adjustToggle}
          </Button>

          {showAdjust ? (
            <div className="stations-bill-adjust__form">
              <FormField
                label={it.stations.billModal.adjustReasonLabel}
                error={adjustError ?? undefined}
                required
              >
                <TextInput
                  value={adjustReason}
                  placeholder={it.stations.billModal.adjustReasonPlaceholder}
                  onChange={(event) => {
                    setAdjustReason(event.target.value);
                    if (adjustError !== null) {
                      setAdjustError(null);
                    }
                  }}
                />
              </FormField>

              <FormField label={it.stations.billModal.adjustAmountLabel}>
                <TextInput
                  inputMode="decimal"
                  value={adjustAmount}
                  placeholder={it.stations.billModal.adjustAmountPlaceholder}
                  onChange={(event) => {
                    setAdjustAmount(event.target.value);
                    if (adjustError !== null) {
                      setAdjustError(null);
                    }
                  }}
                />
              </FormField>

              <div className="stations-message-form__actions">
                <Button
                  variant="secondary"
                  size="sm"
                  loading={submitting}
                  onClick={() => {
                    void handleApplyAdjust();
                  }}
                >
                  {it.stations.billModal.adjustSubmit}
                </Button>
              </div>
            </div>
          ) : null}
        </div>
      </div>
    </Modal>
  );
}
