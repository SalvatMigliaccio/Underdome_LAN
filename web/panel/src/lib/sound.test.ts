import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import {
  SOUND_MUTED_STORAGE_KEY,
  isSoundMuted,
  playAccessRequest,
  playCriticalAlert,
  resetSoundStateForTests,
  setSoundMuted,
} from './sound';

function createMockAudioContext() {
  const start = vi.fn();
  const stop = vi.fn();
  const connectOsc = vi.fn();
  const connectGain = vi.fn();
  const setFreq = vi.fn();
  const setGain = vi.fn();
  const rampGain = vi.fn();
  const resume = vi.fn(() => Promise.resolve());

  const createOscillator = vi.fn(() => ({
    type: 'sine',
    frequency: { setValueAtTime: setFreq },
    connect: connectOsc,
    start,
    stop,
  }));

  const createGain = vi.fn(() => ({
    gain: {
      setValueAtTime: setGain,
      exponentialRampToValueAtTime: rampGain,
    },
    connect: connectGain,
  }));

  class MockAudioContext {
    currentTime = 1;
    state: AudioContextState = 'running';
    destination = {};
    resume = resume;
    createOscillator = createOscillator;
    createGain = createGain;
  }

  return {
    MockAudioContext,
    createOscillator,
    createGain,
    start,
    stop,
    resume,
  };
}

describe('sound.ts Web Audio API (PN-02)', () => {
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

  it('crea oscillatori per playAccessRequest e playCriticalAlert quando non muto', () => {
    const mock = createMockAudioContext();
    Object.defineProperty(window, 'AudioContext', {
      configurable: true,
      writable: true,
      value: mock.MockAudioContext,
    });

    playAccessRequest();
    expect(mock.createOscillator).toHaveBeenCalledTimes(2);
    expect(mock.start).toHaveBeenCalledTimes(2);
    expect(mock.stop).toHaveBeenCalledTimes(2);

    playCriticalAlert();
    expect(mock.createOscillator).toHaveBeenCalledTimes(3);
  });

  it('resta silenzioso quando muted=true e salva la preferenza in localStorage', () => {
    const mock = createMockAudioContext();
    Object.defineProperty(window, 'AudioContext', {
      configurable: true,
      writable: true,
      value: mock.MockAudioContext,
    });

    setSoundMuted(true);
    expect(isSoundMuted()).toBe(true);
    expect(window.localStorage.getItem(SOUND_MUTED_STORAGE_KEY)).toBe('true');

    playAccessRequest();
    playCriticalAlert();
    expect(mock.createOscillator).not.toHaveBeenCalled();
  });

  it('non lancia eccezioni se AudioContext è assente', () => {
    Object.defineProperty(window, 'AudioContext', {
      configurable: true,
      writable: true,
      value: undefined,
    });

    expect(() => {
      playAccessRequest();
      playCriticalAlert();
    }).not.toThrow();
  });
});
