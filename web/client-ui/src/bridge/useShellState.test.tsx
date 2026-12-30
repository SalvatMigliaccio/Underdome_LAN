// Stato della postazione dalle notifiche (piano 043, criterio 3).
import { act, renderHook, waitFor } from '@testing-library/react';
import { afterEach, describe, expect, it } from 'vitest';
import { createFakeWebView, type FakeWebView } from '../test/fakeWebView';
import { sampleSnapshot, sampleTick } from '../test/sampleSnapshot';
import { createShellBridge, type ShellBridge } from './shellBridge';
import { useShellState } from './useShellState';

let bridge: ShellBridge | undefined;

afterEach(() => {
  bridge?.dispose();
});

const answerLastSnapshot = (webview: FakeWebView, snapshot = sampleSnapshot()): void => {
  const last = webview.lastSent();
  expect(last.type).toBe('getSnapshot');
  act(() => {
    webview.receive({ type: 'snapshot', requestId: last.requestId, snapshot });
  });
};

const countSnapshots = (webview: FakeWebView): number =>
  webview.sent.filter((m) => m.type === 'getSnapshot').length;

describe('TR-07 / FE-09 stato aggiornato dalle notifiche dell’agente', () => {
  it('snapshot, poi sessionTick, poi catalogChanged -> nuovo getSnapshot', async () => {
    const webview = createFakeWebView();
    const current = createShellBridge(webview);
    bridge = current;
    const { result } = renderHook(() => useShellState(current));

    expect(countSnapshots(webview)).toBe(1);
    answerLastSnapshot(webview);
    await waitFor(() => {
      expect(result.current.snapshot?.displayName).toBe('PC 3');
    });
    expect(result.current.tick?.timeStarted).toBe(false);

    act(() => {
      webview.receive({
        type: 'sessionTick',
        tick: sampleTick({ timeStarted: true, effectiveSeconds: 61, estimatedAmountCents: 203 }),
      });
    });
    expect(result.current.tick).toMatchObject({
      timeStarted: true,
      effectiveSeconds: 61,
      estimatedAmountCents: 203,
    });

    act(() => {
      webview.receive({ type: 'catalogChanged', catalogVersion: 8 });
    });
    expect(countSnapshots(webview)).toBe(2);
    answerLastSnapshot(webview, sampleSnapshot({ catalogVersion: 8, catalog: [] }));
    await waitFor(() => {
      expect(result.current.snapshot?.catalogVersion).toBe(8);
    });
    expect(result.current.snapshot?.catalog).toEqual([]);
  });

  it('applica stato, richiesta di accesso, messaggio, avvio, primo piano, collegamento e shellInfo', async () => {
    const webview = createFakeWebView();
    const current = createShellBridge(webview);
    bridge = current;
    const { result } = renderHook(() => useShellState(current));
    answerLastSnapshot(
      webview,
      sampleSnapshot({ state: 'Ready', session: null, accessRequest: 'None' }),
    );
    await waitFor(() => {
      expect(result.current.snapshot?.state).toBe('Ready');
    });

    act(() => {
      webview.receive({ type: 'accessRequestChanged', status: 'Pending' });
      webview.receive({
        type: 'stateChanged',
        state: 'SessionOpen',
        sessionId: '33333333-3333-3333-3333-333333333333',
      });
      webview.receive({
        type: 'showMessage',
        text: 'Ciao',
        receivedAt: '2026-12-14T15:00:00+00:00',
      });
      webview.receive({
        type: 'launchProgress',
        catalogItemId: 'x',
        step: 'ProcessStarted',
        errorCode: null,
      });
      webview.receive({
        type: 'foregroundChanged',
        shellInForeground: false,
        gameInForeground: true,
        catalogItemId: 'x',
      });
      webview.receive({
        type: 'shellInfo',
        mediaBaseUrl: 'https://media.underdome.example/',
        protocolVersion: 1,
      });
    });
    expect(result.current.accessStatus).toBe('Pending');
    expect(result.current.snapshot?.state).toBe('SessionOpen');
    expect(result.current.message?.text).toBe('Ciao');
    expect(result.current.launch?.step).toBe('ProcessStarted');
    expect(result.current.foreground?.gameInForeground).toBe(true);
    expect(result.current.mediaBaseUrl).toBe('https://media.underdome.example/');

    const before = countSnapshots(webview);
    act(() => {
      webview.receive({ type: 'connectivityChanged', serverOnline: false });
    });
    expect(result.current.snapshot?.serverOnline).toBe(false);
    expect(countSnapshots(webview)).toBe(before + 1);
  });

  it('su stateChanged senza sessione toglie il tempo', async () => {
    const webview = createFakeWebView();
    const current = createShellBridge(webview);
    bridge = current;
    const { result } = renderHook(() => useShellState(current));
    answerLastSnapshot(webview);
    await waitFor(() => {
      expect(result.current.tick).not.toBeNull();
    });
    act(() => {
      webview.receive({ type: 'stateChanged', state: 'Cleaning', sessionId: null });
    });
    expect(result.current.tick).toBeNull();
  });
});

describe('NF-03 / NF-04 avvisi agentLinkChanged (piano 067)', () => {
  it('true come primo avviso chiede una fotografia; true ripetuto no', () => {
    const webview = createFakeWebView();
    const current = createShellBridge(webview);
    bridge = current;
    const { result } = renderHook(() => useShellState(current));
    expect(countSnapshots(webview)).toBe(1);
    act(() => {
      webview.receive({ type: 'agentLinkChanged', connected: true });
    });
    expect(result.current.agentLink).toBe('up');
    expect(countSnapshots(webview)).toBe(2);
    act(() => {
      webview.receive({ type: 'agentLinkChanged', connected: true });
    });
    expect(countSnapshots(webview)).toBe(2);
  });

  it('false toglie pausa e avvio e segna il riallineamento; true dopo false chiede una fotografia', async () => {
    const webview = createFakeWebView();
    const current = createShellBridge(webview);
    bridge = current;
    const { result } = renderHook(() => useShellState(current));
    answerLastSnapshot(webview);
    await waitFor(() => {
      expect(result.current.snapshot).not.toBeNull();
    });
    act(() => {
      webview.receive({
        type: 'foregroundChanged',
        shellInForeground: false,
        gameInForeground: true,
        catalogItemId: null,
      });
      webview.receive({
        type: 'launchProgress',
        catalogItemId: '22222222-2222-2222-2222-222222222222',
        step: 'Requested',
        errorCode: null,
      });
    });
    expect(result.current.foreground).not.toBeNull();
    act(() => {
      webview.receive({ type: 'agentLinkChanged', connected: false });
    });
    expect(result.current).toMatchObject({
      agentLink: 'down',
      resyncPending: true,
      foreground: null,
      launch: null,
    });
    expect(result.current.snapshot).not.toBeNull();
    const before = countSnapshots(webview);
    act(() => {
      webview.receive({ type: 'agentLinkChanged', connected: true });
    });
    expect(countSnapshots(webview)).toBe(before + 1);
    expect(result.current.resyncPending).toBe(true);
    answerLastSnapshot(webview, sampleSnapshot({ state: 'Ready' }));
    await waitFor(() => {
      expect(result.current.resyncPending).toBe(false);
    });
    expect(result.current.snapshot?.state).toBe('Ready');
  });

  it('una fotografia chiesta prima della caduta e arrivata dopo non si applica', async () => {
    const webview = createFakeWebView();
    const current = createShellBridge(webview);
    bridge = current;
    const { result } = renderHook(() => useShellState(current));
    answerLastSnapshot(webview);
    await waitFor(() => {
      expect(result.current.snapshot).not.toBeNull();
    });
    act(() => {
      webview.receive({ type: 'catalogChanged', catalogVersion: 9 });
    });
    const pending = webview.lastSent();
    act(() => {
      webview.receive({ type: 'agentLinkChanged', connected: false });
    });
    act(() => {
      webview.receive({
        type: 'snapshot',
        requestId: pending.requestId,
        snapshot: sampleSnapshot({ catalogVersion: 9 }),
      });
    });
    await act(async () => {
      await Promise.resolve();
      await Promise.resolve();
    });
    expect(result.current.resyncPending).toBe(true);
    expect(result.current.snapshot?.catalogVersion).toBe(7);
  });
});
