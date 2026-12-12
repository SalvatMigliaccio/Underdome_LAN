// Modale dettaglio sessione in CASSA: riepilogo conto, pagamento, buchi TR-06, storico e aggiunta rettifiche PN-09.

import {
  Button,
  FormField,
  IconCheck,
  Modal,
  StatusBadge,
  TextInput,
} from '@underdome/design-system';
import { useCallback, useEffect, useState } from 'react';
import { PaymentStatus, SessionStatus } from '../../api/types';
import type { AdjustSessionRequest, SessionDetailView } from '../../api/types';
import { it } from '../../i18n/it';
import { ApiError } from '../../lib/errors';
import { formatCents, formatDateTimeRome, formatDuration, formatTimeRome } from '../../lib/format';
import { formatStationNumber } from '../stations/liveEstimate';
import { adjustSession, getSessionDetail, markPaid, resolveGap } from './cashApi';
import { parseEuroToCents } from './parseEuroToCents';

export interface SessionDetailModalProps {
  sessionId: string | null;
  onClose: () => void;
  onSessionUpdated: () => void;
}

export function SessionDetailModal({
  sessionId,
  onClose,
  onSessionUpdated,
}: SessionDetailModalProps) {
  if (sessionId === null) {
    return null;
  }

  return (
    <SessionDetailModalContent
      key={sessionId}
      sessionId={sessionId}
      onClose={onClose}
      onSessionUpdated={onSessionUpdated}
    />
  );
}

interface SessionDetailModalContentProps {
  sessionId: string;
  onClose: () => void;
  onSessionUpdated: () => void;
}

function toIsoFromLocalDateTime(value: string): string | null {
  const trimmed = value.trim();
  if (trimmed.length === 0) {
    return null;
  }
  const parsed = new Date(trimmed);
  if (Number.isNaN(parsed.getTime())) {
    return null;
  }
  return parsed.toISOString();
}

function SessionDetailModalContent({
  sessionId,
  onClose,
  onSessionUpdated,
}: SessionDetailModalContentProps) {
  const [detail, setDetail] = useState<SessionDetailView | null>(null);
  const [loading, setLoading] = useState<boolean>(true);
  const [submitting, setSubmitting] = useState<boolean>(false);
  const [error, setError] = useState<string | null>(null);
  const [feedback, setFeedback] = useState<string | null>(null);

  const [showAdjust, setShowAdjust] = useState<boolean>(false);
  const [adjustReason, setAdjustReason] = useState<string>('');
  const [adjustAmount, setAdjustAmount] = useState<string>('');
  const [adjustNewStart, setAdjustNewStart] = useState<string>('');
  const [adjustNewEnd, setAdjustNewEnd] = useState<string>('');
  const [adjustError, setAdjustError] = useState<string | null>(null);

  const reloadDetail = useCallback(async (id: string) => {
    setLoading(true);
    setError(null);
    try {
      const loaded = await getSessionDetail(id);
      setDetail(loaded);
    } catch (err: unknown) {
      setError(err instanceof ApiError ? err.message : it.errors.generic);
    } finally {
      setLoading(false);
    }
  }, []);

  useEffect(() => {
    let cancelled = false;
    void getSessionDetail(sessionId)
      .then((loaded) => {
        if (cancelled) {
          return;
        }
        setDetail(loaded);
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
  }, [sessionId]);

  const bill = detail?.bill ?? null;
  const stationNum = bill !== null ? formatStationNumber(bill.stationNumber) : '--';
  const isClosed = detail?.status === SessionStatus.Closed;
  const isPaid = bill?.paymentStatus === PaymentStatus.Paid;
  const canMarkPaid = isClosed && !isPaid;

  const handleMarkPaid = async () => {
    setSubmitting(true);
    setError(null);
    setFeedback(null);
    try {
      await markPaid(sessionId);
      await reloadDetail(sessionId);
      setFeedback(it.cash.detailModal.markPaidSuccess);
      onSessionUpdated();
    } catch (err: unknown) {
      setError(err instanceof ApiError ? err.message : it.errors.generic);
    } finally {
      setSubmitting(false);
    }
  };

  const handleResolveGap = async (gapEventId: string, billable: boolean) => {
    setSubmitting(true);
    setError(null);
    setFeedback(null);
    try {
      await resolveGap(sessionId, gapEventId, billable);
      await reloadDetail(sessionId);
      setFeedback(it.cash.detailModal.gapResolvedSuccess);
      onSessionUpdated();
    } catch (err: unknown) {
      setError(err instanceof ApiError ? err.message : it.errors.generic);
    } finally {
      setSubmitting(false);
    }
  };

  const handleApplyAdjust = async () => {
    const trimmedReason = adjustReason.trim();
    if (trimmedReason.length < 3) {
      setAdjustError(it.cash.detailModal.adjustReasonTooShort);
      return;
    }

    const trimmedAmount = adjustAmount.trim();
    let parsedCents: number | null = null;
    if (trimmedAmount.length > 0) {
      parsedCents = parseEuroToCents(trimmedAmount);
      if (parsedCents === null) {
        setAdjustError(it.cash.detailModal.adjustAmountInvalid);
        return;
      }
    }

    const parsedStart = toIsoFromLocalDateTime(adjustNewStart);
    const parsedEnd = toIsoFromLocalDateTime(adjustNewEnd);

    if (parsedCents === null && parsedStart === null && parsedEnd === null) {
      setAdjustError(it.cash.detailModal.adjustNothingChanged);
      return;
    }

    const requestBody: AdjustSessionRequest = {
      reason: trimmedReason,
      ...(parsedCents !== null ? { amountOverrideCents: parsedCents } : {}),
      ...(parsedStart !== null ? { newStart: parsedStart } : {}),
      ...(parsedEnd !== null ? { newEnd: parsedEnd } : {}),
    };

    setAdjustError(null);
    setSubmitting(true);
    setError(null);
    setFeedback(null);
    try {
      await adjustSession(sessionId, requestBody);
      setAdjustReason('');
      setAdjustAmount('');
      setAdjustNewStart('');
      setAdjustNewEnd('');
      setShowAdjust(false);
      await reloadDetail(sessionId);
      setFeedback(it.cash.detailModal.adjustSuccess);
      onSessionUpdated();
    } catch (err: unknown) {
      setError(err instanceof ApiError ? err.message : it.errors.generic);
    } finally {
      setSubmitting(false);
    }
  };

  return (
    <Modal
      open
      title={it.cash.detailModal.title(stationNum)}
      closeLabel={it.cash.detailModal.close}
      onClose={onClose}
      size="lg"
      footer={
        <>
          {canMarkPaid ? (
            <Button
              variant="primary"
              loading={submitting}
              disabled={loading}
              onClick={() => {
                void handleMarkPaid();
              }}
            >
              <IconCheck size={16} />
              {it.cash.detailModal.markPaid}
            </Button>
          ) : null}
          <Button variant="secondary" disabled={submitting} onClick={onClose}>
            {it.cash.detailModal.close}
          </Button>
        </>
      }
    >
      <div className="cash-modal-stack">
        {loading && detail === null ? (
          <p className="cash-modal-copy" role="status">
            {it.cash.detailModal.loading}
          </p>
        ) : null}

        {error !== null ? (
          <p className="cash-inline-error" role="alert">
            {error}
          </p>
        ) : null}

        {feedback !== null ? (
          <p className="cash-inline-feedback" role="status">
            {feedback}
          </p>
        ) : null}

        {detail !== null && bill !== null ? (
          <>
            <div className="cash-detail-amount-box">
              <span className="cash-detail-amount-box__label">
                {it.stations.billModal.totalAmount}
              </span>
              <span className="cash-detail-amount-box__value">{formatCents(bill.amountCents)}</span>
              <div className="cash-detail-amount-box__badges">
                {!isClosed ? (
                  <StatusBadge tone="accent" label={it.cash.detailModal.paymentOpen} />
                ) : isPaid ? (
                  <StatusBadge tone="phosphor" label={it.cash.detailModal.paymentPaid} />
                ) : (
                  <StatusBadge tone="hazard" label={it.cash.detailModal.paymentUnpaid} />
                )}
                {bill.minimumApplied ? (
                  <StatusBadge tone="yellow" label={it.stations.billModal.minimumAppliedBadge} />
                ) : null}
                {bill.isOverridden ? (
                  <StatusBadge tone="hazard" label={it.stations.billModal.overriddenBadge} />
                ) : null}
              </div>
              {isPaid && detail.paidAt !== null ? (
                <p className="cash-detail-paid-info">
                  {detail.paidByName !== null
                    ? it.cash.detailModal.paidByInfo(
                        detail.paidByName,
                        formatDateTimeRome(detail.paidAt),
                      )
                    : it.cash.detailModal.paidAtInfo(formatDateTimeRome(detail.paidAt))}
                </p>
              ) : null}
            </div>

            <dl className="cash-detail-grid">
              <div>
                <dt>{it.stations.billModal.openedAt}</dt>
                <dd>{formatDateTimeRome(bill.openedAt)}</dd>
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
                <dd>
                  {bill.closedAt !== null
                    ? formatDateTimeRome(bill.closedAt)
                    : it.cash.detailModal.notAvailable}
                </dd>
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
              <div>
                <dt>{it.cash.detailModal.openedBy}</dt>
                <dd>{detail.openedByName ?? it.cash.detailModal.notAvailable}</dd>
              </div>
            </dl>

            {detail.gaps.length > 0 ? (
              <section className="cash-detail-section">
                <h3 className="cash-detail-section__title">{it.cash.detailModal.gapsHeading}</h3>
                <ul className="cash-gaps-list">
                  {detail.gaps.map((gap) => {
                    const statusLabel = !gap.resolved
                      ? it.stations.billModal.gapStatusUnresolved
                      : gap.billable
                        ? it.stations.billModal.gapStatusBillable
                        : it.stations.billModal.gapStatusNotBillable;

                    return (
                      <li key={gap.gapEventId} className="cash-gaps-item">
                        <div className="cash-gaps-item__info">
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
                        <div className="cash-gaps-item__actions">
                          <Button
                            variant={gap.resolved && gap.billable ? 'chip-active' : 'chip'}
                            size="sm"
                            disabled={submitting}
                            onClick={() => {
                              void handleResolveGap(gap.gapEventId, true);
                            }}
                          >
                            {it.cash.detailModal.gapIncludeBtn}
                          </Button>
                          <Button
                            variant={gap.resolved && !gap.billable ? 'chip-active' : 'chip'}
                            size="sm"
                            disabled={submitting}
                            onClick={() => {
                              void handleResolveGap(gap.gapEventId, false);
                            }}
                          >
                            {it.cash.detailModal.gapExcludeBtn}
                          </Button>
                        </div>
                      </li>
                    );
                  })}
                </ul>
              </section>
            ) : null}

            <section className="cash-detail-section">
              <h3 className="cash-detail-section__title">
                {it.cash.detailModal.adjustmentsHeading}
              </h3>

              {detail.adjustments.length === 0 ? (
                <p className="cash-empty-copy">{it.cash.detailModal.adjustmentsEmpty}</p>
              ) : (
                <ul className="cash-adjustments-list">
                  {detail.adjustments.map((adj) => (
                    <li key={adj.eventId} className="cash-adjustment-item">
                      <div className="cash-adjustment-item__meta">
                        <span>{adj.actorName ?? it.cash.detailModal.adjustmentActorUnknown}</span>
                        <span>{formatDateTimeRome(adj.occurredAt)}</span>
                      </div>
                      <p className="cash-adjustment-item__reason">{adj.reason}</p>
                      <div className="cash-adjustment-item__details">
                        {adj.amountOverrideCents !== null ? (
                          <span>
                            {it.cash.detailModal.adjustmentOverrideLabel(
                              formatCents(adj.amountOverrideCents),
                            )}
                          </span>
                        ) : null}
                        {adj.newStart !== null ? (
                          <span>
                            {it.cash.detailModal.adjustmentNewStartLabel(
                              formatDateTimeRome(adj.newStart),
                            )}
                          </span>
                        ) : null}
                        {adj.newEnd !== null ? (
                          <span>
                            {it.cash.detailModal.adjustmentNewEndLabel(
                              formatDateTimeRome(adj.newEnd),
                            )}
                          </span>
                        ) : null}
                      </div>
                    </li>
                  ))}
                </ul>
              )}
            </section>

            <div className="cash-adjust-section">
              <Button
                variant="secondary"
                size="sm"
                onClick={() => {
                  setShowAdjust((prev) => !prev);
                  setAdjustError(null);
                }}
              >
                {showAdjust ? it.cash.detailModal.adjustClose : it.cash.detailModal.adjustToggle}
              </Button>

              {showAdjust ? (
                <div className="cash-adjust-form">
                  <FormField
                    label={it.cash.detailModal.adjustReasonLabel}
                    error={adjustError ?? undefined}
                    required
                  >
                    <TextInput
                      value={adjustReason}
                      placeholder={it.cash.detailModal.adjustReasonPlaceholder}
                      onChange={(event) => {
                        setAdjustReason(event.target.value);
                        if (adjustError !== null) {
                          setAdjustError(null);
                        }
                      }}
                    />
                  </FormField>

                  <FormField label={it.cash.detailModal.adjustAmountLabel}>
                    <TextInput
                      inputMode="decimal"
                      value={adjustAmount}
                      placeholder={it.cash.detailModal.adjustAmountPlaceholder}
                      onChange={(event) => {
                        setAdjustAmount(event.target.value);
                        if (adjustError !== null) {
                          setAdjustError(null);
                        }
                      }}
                    />
                  </FormField>

                  <div className="cash-adjust-form__dates">
                    <FormField label={it.cash.detailModal.adjustNewStartLabel}>
                      <TextInput
                        type="datetime-local"
                        value={adjustNewStart}
                        onChange={(event) => {
                          setAdjustNewStart(event.target.value);
                          if (adjustError !== null) {
                            setAdjustError(null);
                          }
                        }}
                      />
                    </FormField>

                    <FormField label={it.cash.detailModal.adjustNewEndLabel}>
                      <TextInput
                        type="datetime-local"
                        value={adjustNewEnd}
                        onChange={(event) => {
                          setAdjustNewEnd(event.target.value);
                          if (adjustError !== null) {
                            setAdjustError(null);
                          }
                        }}
                      />
                    </FormField>
                  </div>

                  <div className="cash-adjust-form__actions">
                    <Button
                      variant="primary"
                      size="sm"
                      loading={submitting}
                      onClick={() => {
                        void handleApplyAdjust();
                      }}
                    >
                      {it.cash.detailModal.adjustSubmit}
                    </Button>
                  </div>
                </div>
              ) : null}
            </div>
          </>
        ) : null}
      </div>
    </Modal>
  );
}
