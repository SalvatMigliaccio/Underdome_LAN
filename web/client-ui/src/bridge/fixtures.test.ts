// Allineamento TS <-> C#: le fixture d'oro del piano 034 (tests/fixtures/shell-protocol) devono passare dai
// validatori e i messaggi costruiti dal ponte devono avere la stessa forma (piano 043, par. 5.6; criterio 8).
import { readdirSync, readFileSync } from 'node:fs';
import { join, resolve } from 'node:path';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { createFakeWebView } from '../test/fakeWebView';
import {
  AGENT_TO_FRONTEND_TYPES,
  FRONTEND_TO_AGENT_TYPES,
  type FrontendToAgentType,
} from './protocol';
import { createShellBridge, type ShellBridge } from './shellBridge';
import {
  isAgentLinkChangedMessage,
  isAgentToFrontendMessage,
  isIncomingMessage,
  isShellInfoMessage,
  parseIncomingMessage,
} from './validators';

// I test girano dalla cartella del workspace (web/client-ui): in jsdom import.meta.url non è un file://.
const fixturesDir = resolve(process.cwd(), '../../tests/fixtures/shell-protocol');

const fixtures = new Map<string, Record<string, unknown>>(
  readdirSync(fixturesDir)
    .filter((name) => name.endsWith('.json'))
    .map((name) => [
      name.replace(/\.json$/, ''),
      JSON.parse(readFileSync(join(fixturesDir, name), 'utf8')) as Record<string, unknown>,
    ]),
);

const fixture = (type: string): Record<string, unknown> => {
  const value = fixtures.get(type);
  if (value === undefined) {
    throw new Error(`Fixture mancante: ${type}`);
  }
  return value;
};

// Tipi che restano tra shell e agente (ShellMessageRouting.ShellOnlyTypes, tranne shellInfo che arriva al frontend).
const SHELL_ONLY_TYPES = ['shellHello', 'foregroundReport', 'closeWindows', 'closeWindowsDone'];

const FIXTURE_REQUEST_ID = '11111111-1111-1111-1111-111111111111';
const FIXTURE_ITEM_ID = '22222222-2222-2222-2222-222222222222';

describe('AG-07 tipi TypeScript allineati alle fixture d’oro del 034', () => {
  it('ogni fixture ha il nome del proprio tipo e gli elenchi coprono tutte le fixture', () => {
    for (const [name, value] of fixtures) {
      expect(value.type).toBe(name);
    }
    const known = [
      ...FRONTEND_TO_AGENT_TYPES,
      ...AGENT_TO_FRONTEND_TYPES,
      'shellInfo',
      'agentLinkChanged',
      ...SHELL_ONLY_TYPES,
    ].sort();
    expect([...fixtures.keys()].sort()).toEqual(known);
  });

  it.each(AGENT_TO_FRONTEND_TYPES)('accetta la fixture agente -> frontend "%s"', (type) => {
    expect(isAgentToFrontendMessage(fixture(type))).toBe(true);
  });

  it('accetta la fixture shellInfo', () => {
    expect(isShellInfoMessage(fixture('shellInfo'))).toBe(true);
    expect(isIncomingMessage(fixture('shellInfo'))).toBe(true);
  });

  it.each([...SHELL_ONLY_TYPES, ...FRONTEND_TO_AGENT_TYPES])(
    'scarta il messaggio "%s" che non va al frontend',
    (type) => {
      expect(isIncomingMessage(fixture(type))).toBe(false);
    },
  );

  it.each(AGENT_TO_FRONTEND_TYPES)('scarta "%s" se manca un campo obbligatorio', (type) => {
    const full = fixture(type);
    for (const key of Object.keys(full).filter((k) => k !== 'type')) {
      const partial: Record<string, unknown> = { ...full };
      Reflect.deleteProperty(partial, key);
      expect(isAgentToFrontendMessage(partial), `${type} senza ${key}`).toBe(false);
    }
  });

  it('scarta una fotografia con una voce di catalogo che contiene un campo di tipo sbagliato', () => {
    const snap = fixture('snapshot');
    const inner = snap.snapshot as { catalog: Record<string, unknown>[] };
    const broken = {
      ...snap,
      snapshot: { ...inner, catalog: [{ ...inner.catalog[0], kind: 'Script' }] },
    };
    expect(isAgentToFrontendMessage(broken)).toBe(false);
  });

  describe('i messaggi costruiti dal ponte hanno la forma delle fixture shell -> agente', () => {
    let bridge: ShellBridge;
    let webview: ReturnType<typeof createFakeWebView>;

    beforeEach(() => {
      vi.useFakeTimers();
      vi.spyOn(crypto, 'randomUUID').mockReturnValue(FIXTURE_REQUEST_ID);
      webview = createFakeWebView();
      bridge = createShellBridge(webview);
    });

    afterEach(() => {
      bridge.dispose();
      vi.useRealTimers();
      vi.restoreAllMocks();
    });

    const calls: Record<FrontendToAgentType, (b: ShellBridge) => Promise<unknown>> = {
      getSnapshot: (b) => b.getSnapshot(),
      requestAccess: (b) => b.requestAccess(),
      cancelAccessRequest: (b) => b.cancelAccessRequest(),
      launchItem: (b) => b.launchItem(FIXTURE_ITEM_ID),
      closeItem: (b) => b.closeItem(FIXTURE_ITEM_ID),
      endSession: (b) => b.endSession(),
      callStaff: (b) => b.callStaff(),
    };

    it.each(FRONTEND_TO_AGENT_TYPES)('%s', (type) => {
      void calls[type](bridge);
      expect(webview.lastSent()).toEqual(fixture(type));
    });
  });
});

const readSub = (folder: string, name: string): Record<string, unknown> =>
  JSON.parse(readFileSync(join(fixturesDir, folder, name), 'utf8')) as Record<string, unknown>;

describe('AG-07 campi del piano 058 normalizzati dal validatore (piano 060, criterio 8)', () => {
  it('fixture principali: isFinal e excludedInputDevices letti così come sono', () => {
    const tick = parseIncomingMessage(fixture('sessionTick'));
    expect(tick).toMatchObject({ type: 'sessionTick', tick: { isFinal: false } });
    const snap = parseIncomingMessage(fixture('snapshot'));
    expect(snap).toMatchObject({
      type: 'snapshot',
      snapshot: { excludedInputDevices: ['Fanatec'], session: { isFinal: false } },
    });
  });

  it('variante sessionTick-final: isFinal = true', () => {
    const message = readSub('variants', 'sessionTick-final.json');
    expect(isAgentToFrontendMessage(message)).toBe(true);
    expect(parseIncomingMessage(message)).toMatchObject({
      type: 'sessionTick',
      tick: { isFinal: true, isEstimate: false, effectiveSeconds: 6000, estimatedAmountCents: 500 },
    });
  });

  it('agente M4: tick senza isFinal -> false; fotografia senza excludedInputDevices -> []', () => {
    const tick = parseIncomingMessage(readSub('compat', 'sessionTick-m4.json'));
    expect(tick).toMatchObject({ type: 'sessionTick', tick: { isFinal: false } });
    const snap = parseIncomingMessage(readSub('compat', 'snapshot-m4.json'));
    expect(snap).toMatchObject({
      type: 'snapshot',
      snapshot: { excludedInputDevices: [], session: { isFinal: false } },
    });
  });

  it('excludedInputDevices null -> []; tipi sbagliati scartati', () => {
    const base = fixture('snapshot');
    const inner = base.snapshot as Record<string, unknown>;
    const withNull = { ...base, snapshot: { ...inner, excludedInputDevices: null } };
    expect(parseIncomingMessage(withNull)).toMatchObject({
      snapshot: { excludedInputDevices: [] },
    });
    expect(
      isAgentToFrontendMessage({ ...base, snapshot: { ...inner, excludedInputDevices: [1] } }),
    ).toBe(false);
    expect(
      isAgentToFrontendMessage({
        ...base,
        snapshot: { ...inner, excludedInputDevices: 'Fanatec' },
      }),
    ).toBe(false);
    const tick = fixture('sessionTick');
    expect(
      isAgentToFrontendMessage({ ...tick, tick: { ...(tick.tick as object), isFinal: 'yes' } }),
    ).toBe(false);
  });

  it('il ponte consegna i messaggi già normalizzati', () => {
    const webview = createFakeWebView();
    const bridge = createShellBridge(webview);
    const received: unknown[] = [];
    bridge.subscribe((m) => received.push(m));
    webview.receive(readSub('compat', 'sessionTick-m4.json'));
    expect(received).toHaveLength(1);
    expect(received[0]).toMatchObject({ tick: { isFinal: false } });
    bridge.dispose();
  });
});

describe('AG-07 agentLinkChanged della shell (piano 067)', () => {
  it('la fixture passa ed è normalizzata a { type, connected }', () => {
    const value = fixture('agentLinkChanged');
    expect(isAgentLinkChangedMessage(value)).toBe(true);
    expect(isIncomingMessage(value)).toBe(true);
    expect(parseIncomingMessage({ ...value, extra: 1 })).toEqual({
      type: 'agentLinkChanged',
      connected: value.connected,
    });
    // Non è un messaggio dell'agente.
    expect(isAgentToFrontendMessage(value)).toBe(false);
  });

  it('senza connected, con null o con una stringa si scarta', () => {
    expect(isIncomingMessage({ type: 'agentLinkChanged' })).toBe(false);
    expect(isIncomingMessage({ type: 'agentLinkChanged', connected: null })).toBe(false);
    expect(isIncomingMessage({ type: 'agentLinkChanged', connected: 'false' })).toBe(false);
    expect(isIncomingMessage({ type: 'agentLinkChanged', connected: true })).toBe(true);
  });
});
