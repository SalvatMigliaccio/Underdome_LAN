// Suoni di navigazione sintetizzati con Web Audio: nessun file, nessuna rete (piano 059, par. 5.7; Q103).
// Req: FE-05
import { UI_SOUND_GAIN } from '../config';

export type UiSound = 'focus' | 'confirm' | 'back';

export interface UiSounds {
  /** Suona, se possibile. Contesto sospeso o assente: muto, senza errori. */
  play(sound: UiSound): void;
  /** Da chiamare a ogni gesto dell'utente (tasto, puntatore, controller): prova a riattivare il contesto sospeso. */
  unlock(): void;
}

interface Tone {
  /** Frequenza in Hz. */
  frequency: number;
  /** Inizio rispetto all'istante di riproduzione, in secondi. */
  offset: number;
  /** Durata in secondi. */
  duration: number;
}

const TONES: Readonly<Record<UiSound, readonly Tone[]>> = {
  focus: [{ frequency: 880, offset: 0, duration: 0.04 }],
  confirm: [
    { frequency: 660, offset: 0, duration: 0.06 },
    { frequency: 990, offset: 0.06, duration: 0.07 },
  ],
  back: [{ frequency: 330, offset: 0, duration: 0.09 }],
};

/** Livello quasi nullo per la rampa esponenziale (che non accetta 0). */
const SILENCE = 0.0001;

export type AudioContextFactory = () => AudioContext | null;

function defaultFactory(): AudioContext | null {
  return typeof AudioContext === 'undefined' ? null : new AudioContext();
}

/** Il contesto si crea al primo uso; ogni errore di Web Audio rende i suoni muti, mai un'eccezione. */
export function createUiSounds(factory: AudioContextFactory = defaultFactory): UiSounds {
  let context: AudioContext | null | undefined;

  function getContext(): AudioContext | null {
    if (context === undefined) {
      try {
        context = factory();
      } catch {
        context = null;
      }
    }
    return context;
  }

  function tryResume(ctx: AudioContext): void {
    try {
      ctx.resume().catch(() => undefined);
    } catch {
      // Politica di autoplay: resta muto.
    }
  }

  return {
    play(sound) {
      const ctx = getContext();
      if (ctx === null) {
        return;
      }
      if (ctx.state !== 'running') {
        tryResume(ctx);
        return;
      }
      try {
        const start = ctx.currentTime;
        for (const tone of TONES[sound]) {
          const oscillator = ctx.createOscillator();
          const gain = ctx.createGain();
          const begin = start + tone.offset;
          const end = begin + tone.duration;
          oscillator.type = 'sine';
          oscillator.frequency.setValueAtTime(tone.frequency, begin);
          gain.gain.setValueAtTime(UI_SOUND_GAIN, begin);
          gain.gain.exponentialRampToValueAtTime(SILENCE, end);
          oscillator.connect(gain);
          gain.connect(ctx.destination);
          oscillator.start(begin);
          oscillator.stop(end);
        }
      } catch {
        // Web Audio non disponibile: muto.
      }
    },
    unlock() {
      const ctx = getContext();
      if (ctx !== null && ctx.state === 'suspended') {
        tryResume(ctx);
      }
    },
  };
}

/** Suoni muti, per i test e per chi non vuole audio. */
export const silentSounds: UiSounds = {
  play: () => undefined,
  unlock: () => undefined,
};
