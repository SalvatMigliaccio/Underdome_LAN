// Parametri tecnici del frontend della postazione (non sono configurazione di sala: NF-09 riguarda server e agente).

/** Scadenza di una richiesta alla shell senza risposta (piano 043, par. 5.2). */
export const REQUEST_TIMEOUT_MS = 5_000;

/** Soglia dello stick sinistro oltre la quale vale come direzione (piano 059, par. 5.8). */
export const GAMEPAD_DEADZONE = 0.5;

/** Attesa prima che una direzione tenuta premuta si ripeta (piano 059, par. 5.2). */
export const REPEAT_DELAY_MS = 400;

/** Intervallo tra le ripetizioni di una direzione tenuta premuta (piano 059, par. 5.2). */
export const REPEAT_INTERVAL_MS = 120;

/** Volume dei suoni di navigazione sintetizzati (piano 059, par. 5.7; Q103). */
export const UI_SOUND_GAIN = 0.06;

/** Nuovo tentativo di fotografia dopo un fallimento, finché non riesce (piano 060, par. 5.1). */
export const SNAPSHOT_RETRY_MS = 3_000;

/** Durata di un avviso temporaneo (piano 060, par. 5.5). */
export const NOTICE_VISIBLE_MS = 6_000;

/** Quanto resta visibile "Richiesta rifiutata/scaduta" prima di tornare allo stato iniziale (piano 061, par. 5.2). */
export const ACCESS_OUTCOME_VISIBLE_MS = 10_000;

/**
 * Caduta della pipe verso l'agente più breve di così: nessun "Collegamento in corso", ma azioni del cliente bloccate
 * (piano 067, decisione dell'utente).
 */
export const AGENT_LINK_DOWN_GRACE_MS = 1_000;
