// Sezione Postazioni e Agenti: codici di registrazione monouso e revoca token (solo Admin; piano 027; SC-13, NF-10).

import {
  Button,
  Card,
  DataTable,
  IconCheck,
  IconCopy,
  IconLock,
  IconTrash,
  Modal,
  SectionHeading,
  StatusBadge,
} from '@underdome/design-system';
import { useCallback, useEffect, useState } from 'react';
import type { EnrollmentCodeResponse, PanelStationView } from '../../api/types';
import { it } from '../../i18n/it';
import { ApiError } from '../../lib/errors';
import { createEnrollmentCode, revokeAgentToken } from './settingsApi';

export interface AgentsEnrollmentSectionProps {
  stations: PanelStationView[];
  onStationsChanged: () => Promise<void>;
  onFeedback: (tone: 'info' | 'error', message: string) => void;
}

function padStation(num: number): string {
  return String(num).padStart(2, '0');
}

function formatCountdown(remainingSeconds: number): string {
  const safe = Math.max(0, Math.floor(remainingSeconds));
  const minutes = Math.floor(safe / 60);
  const seconds = safe % 60;
  return `${String(minutes).padStart(2, '0')}:${String(seconds).padStart(2, '0')}`;
}

function computeRemainingSeconds(expiresAt: string, nowMs: number = Date.now()): number {
  const expMs = Date.parse(expiresAt);
  if (!Number.isFinite(expMs)) {
    return 0;
  }
  return Math.max(0, Math.ceil((expMs - nowMs) / 1000));
}

export function AgentsEnrollmentSection({
  stations,
  onStationsChanged,
  onFeedback,
}: AgentsEnrollmentSectionProps) {
  const [generatingId, setGeneratingId] = useState<string | null>(null);
  const [activeCode, setActiveCode] = useState<EnrollmentCodeResponse | null>(null);
  const [remainingSeconds, setRemainingSeconds] = useState<number>(0);
  const [copied, setCopied] = useState(false);
  const [copyError, setCopyError] = useState<string | null>(null);

  const [revokingStation, setRevokingStation] = useState<PanelStationView | null>(null);
  const [revokingBusy, setRevokingBusy] = useState(false);

  useEffect(() => {
    if (activeCode === null) {
      return;
    }

    const update = () => {
      setRemainingSeconds(computeRemainingSeconds(activeCode.expiresAt));
    };
    update();

    const timer = window.setInterval(update, 1000);
    return () => {
      window.clearInterval(timer);
    };
  }, [activeCode]);

  const handleCloseCodeModal = useCallback(() => {
    setActiveCode(null);
    setCopied(false);
    setCopyError(null);
  }, []);

  const handleGenerateCode = useCallback(
    async (station: PanelStationView) => {
      setGeneratingId(station.id);
      setCopied(false);
      setCopyError(null);
      try {
        const result = await createEnrollmentCode(station.id);
        setActiveCode(result);
        setRemainingSeconds(computeRemainingSeconds(result.expiresAt));
      } catch (err: unknown) {
        onFeedback('error', err instanceof ApiError ? err.message : it.errors.generic);
      } finally {
        setGeneratingId(null);
      }
    },
    [onFeedback],
  );

  const handleCopyCode = useCallback(async () => {
    if (activeCode === null) {
      return;
    }
    setCopyError(null);
    try {
      const clipboard: Clipboard | undefined =
        typeof navigator !== 'undefined' ? navigator.clipboard : undefined;
      if (clipboard !== undefined) {
        await clipboard.writeText(activeCode.code);
        setCopied(true);
        return;
      }
      setCopyError(it.settings.agents.codeModal.copyFailed);
    } catch {
      setCopyError(it.settings.agents.codeModal.copyFailed);
    }
  }, [activeCode]);

  const handleConfirmRevoke = useCallback(async () => {
    if (revokingStation === null) {
      return;
    }
    setRevokingBusy(true);
    try {
      await revokeAgentToken(revokingStation.id);
      const padded = padStation(revokingStation.number);
      setRevokingStation(null);
      onFeedback('info', it.settings.agents.revokedFeedback(padded));
      await onStationsChanged();
    } catch (err: unknown) {
      onFeedback('error', err instanceof ApiError ? err.message : it.errors.generic);
    } finally {
      setRevokingBusy(false);
    }
  }, [onFeedback, onStationsChanged, revokingStation]);

  return (
    <div className="settings-section">
      <div className="settings-notice" role="note">
        {it.settings.agents.description}
      </div>

      <Card border="standard" topBarTone="accent" padded>
        <div className="settings-card-header">
          <SectionHeading level="h2">{it.settings.agents.heading}</SectionHeading>
        </div>

        {stations.length === 0 ? (
          <p className="settings-empty">{it.settings.agents.empty}</p>
        ) : (
          <DataTable caption={it.settings.agents.tableCaption} captionHidden>
            <thead>
              <tr>
                <th scope="col">{it.settings.agents.colStation}</th>
                <th scope="col">{it.settings.agents.colToken}</th>
                <th scope="col">{it.settings.agents.colMac}</th>
                <th scope="col">{it.settings.agents.colIp}</th>
                <th scope="col">{it.settings.agents.colVersion}</th>
                <th scope="col">{it.settings.agents.colActions}</th>
              </tr>
            </thead>
            <tbody>
              {stations.map((station) => {
                const padded = padStation(station.number);
                return (
                  <tr key={station.id}>
                    <td className="settings-cell-strong">
                      <span className="settings-mono">{padded}</span> · {station.displayName}
                    </td>
                    <td>
                      {station.hasAgentToken ? (
                        <StatusBadge tone="phosphor" label={it.settings.agents.tokenRegistered} />
                      ) : (
                        <StatusBadge tone="slate" label={it.settings.agents.tokenMissing} />
                      )}
                    </td>
                    <td className="settings-mono">
                      {station.macAddress ?? it.settings.notAvailable}
                    </td>
                    <td className="settings-mono">{station.lastIp ?? it.settings.notAvailable}</td>
                    <td className="settings-mono">
                      {station.agentVersion ?? it.settings.notAvailable}
                    </td>
                    <td>
                      <div className="settings-row-actions">
                        <Button
                          type="button"
                          variant="secondary"
                          size="sm"
                          loading={generatingId === station.id}
                          disabled={generatingId !== null}
                          onClick={() => {
                            void handleGenerateCode(station);
                          }}
                        >
                          <IconLock size={16} />
                          {it.settings.agents.generateCodeButton}
                        </Button>
                        <Button
                          type="button"
                          variant="danger"
                          size="sm"
                          disabled={!station.hasAgentToken || generatingId !== null}
                          onClick={() => {
                            setRevokingStation(station);
                          }}
                        >
                          <IconTrash size={16} />
                          {it.settings.agents.revokeTokenButton}
                        </Button>
                      </div>
                    </td>
                  </tr>
                );
              })}
            </tbody>
          </DataTable>
        )}
      </Card>

      <Modal
        open={activeCode !== null}
        title={
          activeCode !== null
            ? it.settings.agents.codeModal.title(padStation(activeCode.stationNumber))
            : ''
        }
        closeLabel={it.settings.agents.codeModal.close}
        onClose={handleCloseCodeModal}
        size="sm"
        footer={
          <div className="settings-modal-footer">
            <Button
              type="button"
              variant="secondary"
              onClick={() => {
                void handleCopyCode();
              }}
            >
              {copied ? <IconCheck size={16} /> : <IconCopy size={16} />}
              {copied
                ? it.settings.agents.codeModal.copiedButton
                : it.settings.agents.codeModal.copyButton}
            </Button>
            <Button type="button" variant="primary" onClick={handleCloseCodeModal}>
              {it.settings.agents.codeModal.doneButton}
            </Button>
          </div>
        }
      >
        {activeCode !== null ? (
          <div className="settings-enrollment-modal">
            <p className="settings-enrollment-modal__warning">
              {it.settings.agents.codeModal.warning}
            </p>
            <div className="settings-enrollment-modal__code-box">
              <span className="settings-enrollment-modal__label">
                {it.settings.agents.codeModal.codeLabel}
              </span>
              <output className="settings-enrollment-modal__code">{activeCode.code}</output>
            </div>
            <p
              className={
                remainingSeconds > 0
                  ? 'settings-enrollment-modal__countdown'
                  : 'settings-enrollment-modal__expired'
              }
              role="status"
            >
              {remainingSeconds > 0
                ? it.settings.agents.codeModal.countdownLabel(formatCountdown(remainingSeconds))
                : it.settings.agents.codeModal.expiredLabel}
            </p>
            {copyError !== null ? (
              <p className="settings-form-error" role="alert">
                {copyError}
              </p>
            ) : null}
          </div>
        ) : null}
      </Modal>

      <Modal
        open={revokingStation !== null}
        title={
          revokingStation !== null
            ? it.settings.agents.revokeModal.title(padStation(revokingStation.number))
            : ''
        }
        closeLabel={it.settings.agents.codeModal.close}
        onClose={() => {
          if (!revokingBusy) {
            setRevokingStation(null);
          }
        }}
        size="sm"
        footer={
          <div className="settings-modal-footer">
            <Button
              type="button"
              variant="secondary"
              disabled={revokingBusy}
              onClick={() => {
                setRevokingStation(null);
              }}
            >
              {it.settings.cancel}
            </Button>
            <Button
              type="button"
              variant="danger"
              loading={revokingBusy}
              disabled={revokingBusy}
              onClick={() => {
                void handleConfirmRevoke();
              }}
            >
              {revokingBusy
                ? it.settings.agents.revokeModal.revoking
                : it.settings.agents.revokeModal.confirm}
            </Button>
          </div>
        }
      >
        {revokingStation !== null ? (
          <p className="settings-confirm-body">
            {it.settings.agents.revokeModal.body(padStation(revokingStation.number))}
          </p>
        ) : null}
      </Modal>
    </div>
  );
}
