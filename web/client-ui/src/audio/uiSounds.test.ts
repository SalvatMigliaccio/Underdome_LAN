import { describe, expect, it, vi } from 'vitest';
import { createUiSounds } from './uiSounds';

function fakeContext(
  state: AudioContextState,
  resume: () => Promise<void> = () => Promise.resolve(),
) {
  const param = () => ({ setValueAtTime: vi.fn(), exponentialRampToValueAtTime: vi.fn() });
  const oscillators: { start: ReturnType<typeof vi.fn> }[] = [];
  const ctx = {
    state,
    currentTime: 0,
    destination: {},
    resume: vi.fn(resume),
    createOscillator: vi.fn(() => {
      const osc = {
        type: 'sine',
        frequency: param(),
        connect: vi.fn(),
        start: vi.fn(),
        stop: vi.fn(),
      };
      oscillators.push(osc);
      return osc;
    }),
    createGain: vi.fn(() => ({ gain: param(), connect: vi.fn() })),
  };
  return { ctx, oscillators, asContext: ctx as unknown as AudioContext };
}

describe('FE-05 suoni sintetizzati (Q103)', () => {
  it('focus, confirm (due toni) e back suonano con il contesto attivo', () => {
    const { asContext, oscillators } = fakeContext('running');
    const sounds = createUiSounds(() => asContext);
    sounds.play('focus');
    sounds.play('confirm');
    sounds.play('back');
    expect(oscillators).toHaveLength(4);
    for (const osc of oscillators) {
      expect(osc.start).toHaveBeenCalledTimes(1);
    }
  });

  it('il contesto si crea al primo uso', () => {
    const factory = vi.fn(() => fakeContext('running').asContext);
    const sounds = createUiSounds(factory);
    expect(factory).not.toHaveBeenCalled();
    sounds.play('focus');
    sounds.play('focus');
    expect(factory).toHaveBeenCalledTimes(1);
  });

  it('contesto sospeso con resume() rifiutato: muto, nessuna eccezione', async () => {
    const { ctx, asContext, oscillators } = fakeContext('suspended', () =>
      Promise.reject(new Error('autoplay')),
    );
    const sounds = createUiSounds(() => asContext);
    expect(() => {
      sounds.unlock();
      sounds.play('confirm');
    }).not.toThrow();
    await Promise.resolve();
    expect(ctx.resume).toHaveBeenCalled();
    expect(oscillators).toHaveLength(0);
  });

  it('Web Audio assente o in errore: muto, nessuna eccezione', () => {
    expect(() => {
      createUiSounds(() => null).play('focus');
      createUiSounds(() => {
        throw new Error('no audio');
      }).play('back');
    }).not.toThrow();
  });
});
