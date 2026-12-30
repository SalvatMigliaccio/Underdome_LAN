// Schermata PROVVISORIA di diagnostica per le prove di M4 sul PC pilota (piano 043, par. 5.4; Q76).
// Non è il design di M5, che la sostituirà. Mouse e tastiera; il controller arriva in M5.
// Req: TR-07, CV-03, AG-07, FE-09, FE-11, NF-10, FE-01
import { Button, Card, HazardStripe, SectionHeading, StatusBadge } from '@underdome/design-system';
import { useState } from 'react';
import type { RequestOutcome } from '../bridge/shellBridge';
import type { ShellBridge } from '../bridge/shellBridge';
import { useShellState } from '../bridge/useShellState';
import { formatCents, formatDuration } from '../format';
import { diagnostics as t } from '../i18n/diagnostics';
import { it } from '../i18n/it';
import './DiagnosticsScreen.css';

interface LastOutcome {
  action: string;
  result: RequestOutcome;
}

const outcomeLabel = (result: RequestOutcome): string => {
  switch (result.outcome) {
    case 'Accepted':
      return t.outcomeAccepted;
    case 'Rejected':
      return t.outcomeRejected;
    case 'Failed':
      return t.outcomeFailed;
  }
};

export interface DiagnosticsScreenProps {
  bridge: ShellBridge;
}

export function DiagnosticsScreen({ bridge }: DiagnosticsScreenProps) {
  const { snapshot, snapshotError, tick, accessStatus, message, launch, mediaBaseUrl, actions } =
    useShellState(bridge);
  const [last, setLast] = useState<LastOutcome | null>(null);

  const run = (action: string, call: () => Promise<RequestOutcome>) => () => {
    void call().then((result) => {
      setLast({ action, result });
    });
  };

  const launchItemName =
    launch === null
      ? null
      : (snapshot?.catalog.find((item) => item.id === launch.catalogItemId)?.name ??
        launch.catalogItemId);

  return (
    <main className="diag">
      <header className="diag__header">
        <HazardStripe size="sm" />
        <h1 className="diag__title">{t.title}</h1>
        <p className="diag__subtitle">{t.subtitle}</p>
      </header>

      <div className="diag__grid">
        <Card>
          <SectionHeading level="h2" id="diag-station">
            {t.stationHeading}
          </SectionHeading>
          <dl className="diag__facts">
            <dt>{t.station}</dt>
            <dd>
              {snapshot === null
                ? '—'
                : `${String(snapshot.stationNumber)} · ${snapshot.displayName}`}
            </dd>
            <dt>{t.state}</dt>
            <dd>{snapshot === null ? '—' : it.stationStates[snapshot.state]}</dd>
            <dt>{t.server}</dt>
            <dd>
              {snapshot === null ? (
                '—'
              ) : (
                <StatusBadge
                  tone={snapshot.serverOnline ? 'phosphor' : 'hazard'}
                  label={snapshot.serverOnline ? t.serverOnline : t.serverOffline}
                />
              )}
            </dd>
          </dl>
          {snapshotError === null ? null : (
            <p className="diag__error" role="alert">
              {t.snapshotError} ({t.errorCode(snapshotError)})
            </p>
          )}
        </Card>

        <Card>
          <SectionHeading level="h2" id="diag-session">
            {t.sessionHeading}
          </SectionHeading>
          {tick === null ? (
            <p className="diag__muted">{t.noSession}</p>
          ) : (
            <>
              <dl className="diag__facts">
                <dt>{t.elapsed}</dt>
                <dd className="diag__mono" data-testid="elapsed">
                  {formatDuration(tick.effectiveSeconds)}
                </dd>
                <dt>{t.amount}</dt>
                <dd className="diag__mono" data-testid="amount">
                  {formatCents(tick.estimatedAmountCents)}
                </dd>
              </dl>
              {tick.timeStarted ? null : <p className="diag__notice">{t.timeNotStarted}</p>}
              {tick.isPaused ? <p className="diag__muted">{t.paused}</p> : null}
            </>
          )}
          <div className="diag__actions">
            <Button variant="danger" onClick={run(t.endSession, actions.endSession)}>
              {t.endSession}
            </Button>
            <Button variant="secondary" onClick={run(t.callStaff, actions.callStaff)}>
              {t.callStaff}
            </Button>
          </div>
        </Card>

        <Card>
          <SectionHeading level="h2" id="diag-access">
            {t.accessHeading}
          </SectionHeading>
          <dl className="diag__facts">
            <dt>{t.accessStatus}</dt>
            <dd>{it.accessStatuses[accessStatus]}</dd>
          </dl>
          <div className="diag__actions">
            <Button onClick={run(t.requestAccess, actions.requestAccess)}>{t.requestAccess}</Button>
            <Button
              variant="ghost"
              onClick={run(t.cancelAccessRequest, actions.cancelAccessRequest)}
            >
              {t.cancelAccessRequest}
            </Button>
          </div>
        </Card>

        <Card>
          <SectionHeading level="h2" id="diag-launch">
            {t.launchHeading}
          </SectionHeading>
          {launch === null ? (
            <p className="diag__muted">{t.noLaunch}</p>
          ) : (
            <p>
              {launchItemName}: {it.launchSteps[launch.step]}
              {launch.errorCode === null ? null : ` (${t.errorCode(launch.errorCode)})`}
            </p>
          )}
          {message === null ? null : (
            <div className="diag__message" role="status">
              <strong>{t.staffMessage}:</strong> {message.text}
            </div>
          )}
          {last === null ? null : (
            <p className="diag__outcome" role="status" data-testid="last-outcome">
              {t.lastOutcome}: {last.action} – {outcomeLabel(last.result)}
              {last.result.errorCode === null ? null : ` (${t.errorCode(last.result.errorCode)})`}
            </p>
          )}
        </Card>
      </div>

      <section className="diag__catalog" aria-labelledby="diag-catalog">
        <SectionHeading level="h2" id="diag-catalog">
          {t.catalogHeading}
        </SectionHeading>
        {snapshot === null || snapshot.catalog.length === 0 ? (
          <p className="diag__muted">{t.catalogEmpty}</p>
        ) : (
          <ul className="diag__items">
            {snapshot.catalog.map((item) => (
              <li key={item.id}>
                <Card className="diag__item">
                  {mediaBaseUrl !== null && item.coverFileName !== null ? (
                    <img
                      className="diag__cover"
                      src={mediaBaseUrl + item.coverFileName}
                      alt={t.coverAlt(item.name)}
                    />
                  ) : (
                    <div className="diag__cover diag__cover--empty" aria-hidden="true" />
                  )}
                  <h3 className="diag__item-name">{item.name}</h3>
                  <p className="diag__muted">{it.catalogKinds[item.kind]}</p>
                  <div className="diag__actions">
                    <Button
                      size="sm"
                      aria-label={`${t.launch} ${item.name}`}
                      onClick={run(`${t.launch} ${item.name}`, () => actions.launchItem(item.id))}
                    >
                      {t.launch}
                    </Button>
                    <Button
                      size="sm"
                      variant="ghost"
                      aria-label={`${t.close} ${item.name}`}
                      onClick={run(`${t.close} ${item.name}`, () => actions.closeItem(item.id))}
                    >
                      {t.close}
                    </Button>
                  </div>
                </Card>
              </li>
            ))}
          </ul>
        )}
      </section>
    </main>
  );
}
