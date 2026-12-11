// Banner in evidenza per le richieste di accesso in attesa (PN-02, piano 024 par. 5.1).

import { Button, Card } from '@underdome/design-system';
import type { AccessRequestView } from '../../api/types';
import { it } from '../../i18n/it';
import { formatElapsedMinSec, formatStationNumber } from './liveEstimate';

export interface AccessRequestBannerProps {
  requests: readonly AccessRequestView[];
  nowMs: number;
  busyRequestId: string | null;
  onAccept: (request: AccessRequestView) => void;
  onReject: (request: AccessRequestView) => void;
}

export function AccessRequestBanner({
  requests,
  nowMs,
  busyRequestId,
  onAccept,
  onReject,
}: AccessRequestBannerProps) {
  if (requests.length === 0) {
    return null;
  }

  return (
    <section
      className="stations-requests"
      aria-label={it.stations.accessRequests.regionLabel}
      aria-live="assertive"
    >
      {requests.map((request) => {
        const num = formatStationNumber(request.stationNumber);
        const requestedMs = new Date(request.requestedAt).getTime();
        const elapsedSeconds = Number.isFinite(requestedMs)
          ? Math.max(0, Math.floor((nowMs - requestedMs) / 1000))
          : 0;
        const elapsedText = formatElapsedMinSec(elapsedSeconds);
        const isBusy = busyRequestId === request.id;

        return (
          <Card
            key={request.id}
            border="alert"
            pulseRing
            padded={false}
            className="stations-request-banner"
          >
            <div className="stations-request-banner__inner">
              <span className="stations-request-banner__text">
                {it.stations.accessRequests.bannerText(num, elapsedText)}
              </span>
              <div className="stations-request-banner__actions">
                <Button
                  variant="primary"
                  loading={isBusy}
                  disabled={busyRequestId !== null}
                  onClick={() => {
                    onAccept(request);
                  }}
                >
                  {it.stations.accessRequests.accept}
                </Button>
                <Button
                  variant="ghost"
                  disabled={busyRequestId !== null}
                  onClick={() => {
                    onReject(request);
                  }}
                >
                  {it.stations.accessRequests.reject}
                </Button>
              </div>
            </div>
          </Card>
        );
      })}
    </section>
  );
}
