import type { SessionTick, StationSnapshot } from '../bridge/protocol';

export const ITEM_ID = '22222222-2222-2222-2222-222222222222';

export const sampleTick = (overrides: Partial<SessionTick> = {}): SessionTick => ({
  sessionId: '33333333-3333-3333-3333-333333333333',
  timeStarted: false,
  isPaused: false,
  effectiveSeconds: 0,
  estimatedAmountCents: 200,
  isEstimate: true,
  asOf: '2026-12-14T15:00:00+00:00',
  isFinal: false,
  ...overrides,
});

export const sampleSnapshot = (overrides: Partial<StationSnapshot> = {}): StationSnapshot => ({
  stationNumber: 3,
  displayName: 'PC 3',
  state: 'SessionOpen',
  serverOnline: true,
  session: sampleTick(),
  rateCentsPerHour: 400,
  minimumMinutes: 30,
  accessRequest: 'Accepted',
  catalogVersion: 7,
  catalog: [
    {
      id: ITEM_ID,
      name: 'Fortnite',
      kind: 'Game',
      launcher: 'Epic',
      description: 'Battle royale',
      coverFileName: 'abc.png',
      logoFileName: null,
      row: 'Giochi',
      sortOrder: 1,
    },
  ],
  pendingMessage: null,
  excludedInputDevices: [],
  ...overrides,
});
