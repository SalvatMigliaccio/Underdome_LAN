// Ponte verso la shell (piano 043, criteri 1, 2, 7).
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { REQUEST_TIMEOUT_MS } from '../config';
import { createFakeWebView, type FakeWebView } from '../test/fakeWebView';
import { FRONTEND_TO_AGENT_TYPES } from './protocol';
import { createShellBridge, createUnavailableBridge, type ShellBridge } from './shellBridge';

const ITEM = '22222222-2222-2222-2222-222222222222';

describe('AG-07 ponte tipizzato verso la shell', () => {
  let webview: FakeWebView;
  let bridge: ShellBridge;

  beforeEach(() => {
    vi.useFakeTimers();
    webview = createFakeWebView();
    bridge = createShellBridge(webview);
  });

  afterEach(() => {
    bridge.dispose();
    vi.useRealTimers();
    vi.restoreAllMocks();
  });

  it('launchItem invia type, requestId e catalogItemId e si risolve con il result dello stesso id', async () => {
    const promise = bridge.launchItem(ITEM);
    const sent = webview.lastSent();
    expect(sent).toEqual({
      type: 'launchItem',
      requestId: expect.any(String) as string,
      catalogItemId: ITEM,
    });
    webview.receive({
      type: 'result',
      requestId: 'altro-id',
      outcome: 'Accepted',
      errorCode: null,
    });
    webview.receive({
      type: 'result',
      requestId: sent.requestId,
      outcome: 'Rejected',
      errorCode: 'not-installed',
    });
    await expect(promise).resolves.toEqual({ outcome: 'Rejected', errorCode: 'not-installed' });
  });

  it('invia solo i 7 tipi ammessi, ognuno con un requestId diverso', () => {
    void bridge.getSnapshot();
    void bridge.requestAccess();
    void bridge.cancelAccessRequest();
    void bridge.launchItem(ITEM);
    void bridge.closeItem(ITEM);
    void bridge.endSession();
    void bridge.callStaff();
    expect(webview.sent.map((m) => m.type)).toEqual([...FRONTEND_TO_AGENT_TYPES]);
    expect(new Set(webview.sent.map((m) => m.requestId)).size).toBe(7);
  });

  it('ignora closeWindows, una fotografia senza campi e i messaggi non oggetto', () => {
    vi.spyOn(console, 'warn').mockImplementation(() => undefined);
    const listener = vi.fn();
    bridge.subscribe(listener);
    webview.receive({ type: 'closeWindows', operationId: 'x', processIds: [1] });
    webview.receive({ type: 'snapshot' });
    webview.receive('{"type":"connectivityChanged","serverOnline":true}');
    webview.receive(null);
    expect(listener).not.toHaveBeenCalled();
    webview.receive({ type: 'connectivityChanged', serverOnline: true });
    expect(listener).toHaveBeenCalledTimes(1);
  });

  it('una fotografia senza campi non risolve getSnapshot', async () => {
    vi.spyOn(console, 'warn').mockImplementation(() => undefined);
    const promise = bridge.getSnapshot();
    const { requestId } = webview.lastSent();
    webview.receive({ type: 'snapshot', requestId });
    vi.advanceTimersByTime(REQUEST_TIMEOUT_MS);
    await expect(promise).resolves.toEqual({ outcome: 'Failed', errorCode: 'timeout' });
  });

  it('scade dopo 5 s senza risposta con Failed/timeout', async () => {
    expect(REQUEST_TIMEOUT_MS).toBe(5_000);
    const promise = bridge.endSession();
    let settled = false;
    void promise.then(() => {
      settled = true;
    });
    vi.advanceTimersByTime(REQUEST_TIMEOUT_MS - 1);
    await Promise.resolve();
    expect(settled).toBe(false);
    vi.advanceTimersByTime(1);
    await expect(promise).resolves.toEqual({ outcome: 'Failed', errorCode: 'timeout' });
  });

  it('ripropone l’ultimo shellInfo a chi si iscrive dopo', () => {
    webview.receive({ type: 'shellInfo', mediaBaseUrl: 'https://m/', protocolVersion: 1 });
    const listener = vi.fn();
    bridge.subscribe(listener);
    expect(listener).toHaveBeenCalledWith({
      type: 'shellInfo',
      mediaBaseUrl: 'https://m/',
      protocolVersion: 1,
    });
  });

  it('senza WebView2 il ponte "non disponibile" risponde agent-unavailable', async () => {
    const unavailable = createUnavailableBridge();
    await expect(unavailable.launchItem(ITEM)).resolves.toEqual({
      outcome: 'Failed',
      errorCode: 'agent-unavailable',
    });
    await expect(unavailable.getSnapshot()).resolves.toEqual({
      outcome: 'Failed',
      errorCode: 'agent-unavailable',
    });
    expect(createShellBridge(undefined)).toBeDefined();
  });
});

describe('NF-04 il ponte ripropone l’ultimo agentLinkChanged (piano 067)', () => {
  it('chi si iscrive dopo riceve shellInfo e poi agentLinkChanged', () => {
    const webview = createFakeWebView();
    const bridge = createShellBridge(webview);
    webview.receive({ type: 'agentLinkChanged', connected: true });
    webview.receive({
      type: 'shellInfo',
      mediaBaseUrl: 'https://media.underdome.example/',
      protocolVersion: 1,
    });
    webview.receive({ type: 'agentLinkChanged', connected: false });
    const received: string[] = [];
    bridge.subscribe((m) => {
      received.push(m.type === 'agentLinkChanged' ? `link:${String(m.connected)}` : m.type);
    });
    expect(received).toEqual(['shellInfo', 'link:false']);
    bridge.dispose();
  });

  it('senza avvisi non ripropone nulla; il ponte "non disponibile" non manda avvisi', () => {
    const webview = createFakeWebView();
    const bridge = createShellBridge(webview);
    const received: unknown[] = [];
    bridge.subscribe((m) => received.push(m));
    createUnavailableBridge().subscribe((m) => received.push(m));
    expect(received).toEqual([]);
    bridge.dispose();
  });
});
