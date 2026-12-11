// Sintetizzatore Web Audio per notifiche del pannello (PN-02).
// Nessun file audio esterno; preferenza muto salvata in localStorage sotto 'underdome.panel.muted'.

export const SOUND_MUTED_STORAGE_KEY = 'underdome.panel.muted';

type AudioContextConstructor = new () => AudioContext;

interface WindowWithAudio {
  AudioContext?: AudioContextConstructor;
  webkitAudioContext?: AudioContextConstructor;
}

let cachedContext: AudioContext | null = null;
let fallbackMuted = false;

function getAudioContextConstructor(): AudioContextConstructor | null {
  if (typeof window === 'undefined') {
    return null;
  }
  const win = window as unknown as WindowWithAudio;
  if (typeof win.AudioContext === 'function') {
    return win.AudioContext;
  }
  if (typeof win.webkitAudioContext === 'function') {
    return win.webkitAudioContext;
  }
  return null;
}

function getOrCreateContext(): AudioContext | null {
  if (cachedContext !== null) {
    return cachedContext;
  }
  const Ctor = getAudioContextConstructor();
  if (Ctor === null) {
    return null;
  }
  try {
    cachedContext = new Ctor();
    return cachedContext;
  } catch {
    return null;
  }
}

function safeResume(ctx: AudioContext): void {
  if (ctx.state === 'suspended' && typeof ctx.resume === 'function') {
    try {
      void ctx.resume().catch(() => undefined);
    } catch {
      // Ignora errori di ripresa contesto audio.
    }
  }
}

function scheduleTone(
  ctx: AudioContext,
  startOffsetSeconds: number,
  durationSeconds: number,
  frequencyHz: number,
  type: OscillatorType,
  peakGain: number,
): void {
  const start = ctx.currentTime + startOffsetSeconds;
  const end = start + durationSeconds;

  const oscillator = ctx.createOscillator();
  const gain = ctx.createGain();

  oscillator.type = type;
  oscillator.frequency.setValueAtTime(frequencyHz, start);

  gain.gain.setValueAtTime(0.0001, start);
  gain.gain.exponentialRampToValueAtTime(peakGain, start + 0.015);
  gain.gain.exponentialRampToValueAtTime(0.0001, end);

  oscillator.connect(gain);
  gain.connect(ctx.destination);

  oscillator.start(start);
  oscillator.stop(end);
}

export function isSoundMuted(): boolean {
  try {
    if (typeof window === 'undefined' || !('localStorage' in window)) {
      return fallbackMuted;
    }
    return window.localStorage.getItem(SOUND_MUTED_STORAGE_KEY) === 'true';
  } catch {
    return fallbackMuted;
  }
}

export function setSoundMuted(muted: boolean): void {
  fallbackMuted = muted;
  try {
    if (typeof window !== 'undefined' && 'localStorage' in window) {
      window.localStorage.setItem(SOUND_MUTED_STORAGE_KEY, muted ? 'true' : 'false');
    }
  } catch {
    // Ignora errori di accesso a localStorage (es. modalità privata restrittiva).
  }
}

/**
 * Sblocca/riprende l'AudioContext sul primo gesto utente (tablet/mobile autoplay policy).
 */
export function unlockAudio(): void {
  const ctx = getOrCreateContext();
  if (ctx !== null) {
    safeResume(ctx);
  }
}

/**
 * Registra listener passivi per sbloccare l'AudioContext al primo gesto utente.
 */
export function installAudioUnlockListeners(): () => void {
  if (typeof window === 'undefined') {
    return () => undefined;
  }

  const events = ['pointerdown', 'keydown', 'touchstart'] as const;
  const handleGesture = () => {
    unlockAudio();
    for (const eventName of events) {
      window.removeEventListener(eventName, handleGesture);
    }
  };

  for (const eventName of events) {
    window.addEventListener(eventName, handleGesture, { passive: true });
  }

  return () => {
    for (const eventName of events) {
      window.removeEventListener(eventName, handleGesture);
    }
  };
}

/**
 * Doppio beep gradevole per una nuova richiesta di accesso (PN-02).
 */
export function playAccessRequest(): void {
  if (isSoundMuted()) {
    return;
  }
  const ctx = getOrCreateContext();
  if (ctx === null) {
    return;
  }
  try {
    safeResume(ctx);
    scheduleTone(ctx, 0, 0.13, 880, 'sine', 0.18);
    scheduleTone(ctx, 0.17, 0.16, 1174.66, 'sine', 0.18);
  } catch {
    // Mai propagare errori audio verso la UI.
  }
}

/**
 * Tono breve per un avviso critico del pannello.
 */
export function playCriticalAlert(): void {
  if (isSoundMuted()) {
    return;
  }
  const ctx = getOrCreateContext();
  if (ctx === null) {
    return;
  }
  try {
    safeResume(ctx);
    scheduleTone(ctx, 0, 0.22, 520, 'triangle', 0.2);
  } catch {
    // Mai propagare errori audio verso la UI.
  }
}

/** Solo per i test unitari: azzera l'istanza AudioContext in cache. */
export function resetSoundStateForTests(): void {
  cachedContext = null;
  fallbackMuted = false;
}
