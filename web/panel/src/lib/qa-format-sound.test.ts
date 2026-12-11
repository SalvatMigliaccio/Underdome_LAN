import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { formatCents, formatDateRome, formatDuration, formatTimeRome } from './format';
import {
  installAudioUnlockListeners,
  playAccessRequest,
  playCriticalAlert,
  resetSoundStateForTests,
} from './sound';

describe('QA format.ts casi estesi (PN-16, TR-02, billing-rules)', () => {
  it.each([
    [150, '1,50 €'],
    [200, '2,00 €'],
    [500, '5,00 €'],
    [667, '6,67 €'],
    [333, '3,33 €'],
    [360, '3,60 €'],
    [625, '6,25 €'],
    [0, '0,00 €'],
    [-150, '-1,50 €'],
    [-5, '-0,05 €'],
    [12345, '123,45 €'],
  ])('formatCents(%i) -> %s', (cents, expected) => {
    expect(formatCents(cents)).toBe(expected);
  });

  it('formatDuration gestisce soglie di minuti, ore e doppie cifre', () => {
    expect(formatDuration(59)).toBe('0:00');
    expect(formatDuration(60)).toBe('0:01');
    expect(formatDuration(3600)).toBe('1:00');
    expect(formatDuration(36000)).toBe('10:00');
  });

  it('formatTimeRome e formatDateRome gestiscono Date, epoch ms e cambio giorno UTC -> Europe/Rome', () => {
    // Ora solare (CET, +1): 23:30 UTC -> 00:30 del giorno dopo a Roma
    const winterCrossMidnight = new Date('2026-01-15T23:30:00Z');
    expect(formatTimeRome(winterCrossMidnight)).toBe('00:30');
    expect(formatDateRome(winterCrossMidnight)).toBe('16/01/2026');

    // Ora legale (CEST, +2): 22:30 UTC -> 00:30 del giorno dopo a Roma
    const summerEpochMs = Date.parse('2026-07-15T22:30:00Z');
    expect(formatTimeRome(summerEpochMs)).toBe('00:30');
    expect(formatDateRome(summerEpochMs)).toBe('16/07/2026');
  });
});

describe('QA sound.ts sblocco gesture e resilienza errori (PN-02)', () => {
  const originalAudioContext = window.AudioContext;

  beforeEach(() => {
    resetSoundStateForTests();
    window.localStorage.clear();
  });

  afterEach(() => {
    resetSoundStateForTests();
    Object.defineProperty(window, 'AudioContext', {
      configurable: true,
      writable: true,
      value: originalAudioContext,
    });
  });

  it('installAudioUnlockListeners riprende AudioContext sospeso al primo pointerdown e si deregistra', () => {
    const resume = vi.fn(() => Promise.resolve());
    class SuspendedAudioContext {
      state: AudioContextState = 'suspended';
      resume = resume;
    }

    Object.defineProperty(window, 'AudioContext', {
      configurable: true,
      writable: true,
      value: SuspendedAudioContext,
    });

    const cleanup = installAudioUnlockListeners();
    window.dispatchEvent(new Event('pointerdown'));
    window.dispatchEvent(new Event('keydown'));
    cleanup();

    expect(resume).toHaveBeenCalledTimes(1);
  });

  it('non lancia eccezioni se il costruttore AudioContext o createOscillator fallisce', () => {
    function BrokenAudioContext() {
      throw new Error('NotAllowedError');
    }

    Object.defineProperty(window, 'AudioContext', {
      configurable: true,
      writable: true,
      value: BrokenAudioContext,
    });

    expect(() => {
      playAccessRequest();
      playCriticalAlert();
    }).not.toThrow();
  });
});
