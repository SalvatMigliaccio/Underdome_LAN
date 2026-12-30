// Testi visibili della postazione (NF-10).
import {
  ERROR_CODES,
  type AccessRequestStatus,
  type CatalogLauncher,
  type LaunchStep,
  type StationState,
} from '../bridge/protocol';

const stationStates: Record<StationState, string> = {
  Off: 'Spenta',
  Booting: 'Avvio',
  Maintenance: 'Manutenzione',
  Ready: 'Pronta',
  AccessRequested: 'Richiesta di accesso',
  SessionOpen: 'Sessione aperta',
  InGame: 'In gioco',
  Closing: 'Chiusura',
  Cleaning: 'Pulizia',
  Blocked: 'Bloccata',
};

const accessStatuses: Record<AccessRequestStatus, string> = {
  None: 'Nessuna richiesta',
  Pending: 'In attesa del gestore',
  Rejected: 'Rifiutata',
  Expired: 'Scaduta',
  Cancelled: 'Annullata',
  Accepted: 'Accettata',
};

const launchSteps: Record<LaunchStep, string> = {
  Requested: 'Avvio richiesto',
  ProcessStarted: 'Processo avviato',
  LauncherDetected: 'Launcher rilevato',
  GameDetected: 'Gioco avviato',
  Failed: 'Avvio non riuscito',
  TimedOut: 'Avvio scaduto',
};

/** Nome del launcher sulle card (piano 062, par. 5.3); `None` non mostra nulla. */
const launchers: Record<CatalogLauncher, string> = {
  None: '',
  Steam: 'STEAM',
  Epic: 'EPIC GAMES',
  Riot: 'RIOT CLIENT',
  BattleNet: 'BATTLE.NET',
};

/** Nome del launcher nei passaggi dell'avvio ("Apertura di Epic Games", piano 063, par. 5.2). */
const launcherNames: Record<Exclude<CatalogLauncher, 'None'>, string> = {
  Steam: 'Steam',
  Epic: 'Epic Games',
  Riot: 'Riot Client',
  BattleNet: 'Battle.net',
};

type ErrorCode = (typeof ERROR_CODES)[keyof typeof ERROR_CODES];

/** Testo per il cliente di ogni codice d'errore: il codice tecnico non si mostra (piano 060, par. 5.5). */
const errorTexts: Record<ErrorCode, string> = {
  'not-allowed-in-state': 'Operazione non disponibile in questo momento',
  'unknown-item': 'Questo elemento non è più nel catalogo',
  'not-installed': 'Gioco non installato su questa postazione: rivolgiti al banco',
  'server-offline': 'Server non raggiungibile: riprova tra poco',
  'launch-failed': 'Avvio non riuscito: riprova o rivolgiti al banco',
  busy: 'Operazione già in corso: attendi qualche secondo',
  'rate-limited': 'Troppe richieste: attendi qualche secondo',
  'protocol-mismatch': 'Postazione da aggiornare: rivolgiti al banco',
  'agent-unavailable': 'Postazione non collegata al servizio: rivolgiti al banco',
  timeout: 'Nessuna risposta: riprova',
};

const genericError = 'Qualcosa non ha funzionato: riprova o rivolgiti al banco';

const isErrorCode = (code: string): code is ErrorCode => Object.hasOwn(errorTexts, code);

/** Testo italiano per un codice d'errore; testo generico per codici sconosciuti o assenti. */
export function errorText(code: string | null | undefined): string {
  return code !== null && code !== undefined && isErrorCode(code) ? errorTexts[code] : genericError;
}

/** Nomi dei tasti del controller nella legenda (piano 060, par. 5.5). */
export type ControllerGlyph = 'A' | 'B' | 'LB RB' | 'START';

export const it = {
  /** "POSTAZIONE 04" (mockup Blocco e Main). */
  stationLabel: (stationNumber: number) => `POSTAZIONE ${String(stationNumber).padStart(2, '0')}`,
  status: {
    connectingTitle: 'COLLEGAMENTO IN CORSO',
    connectingText: 'Attendi qualche secondo. Se non si sblocca, rivolgiti al banco.',
    bootingTitle: 'POSTAZIONE IN AVVIO',
    bootingText: 'La postazione si sta preparando.',
    unavailableTitle: 'POSTAZIONE NON DISPONIBILE',
    unavailableText: 'Rivolgiti al banco.',
  },
  dialog: {
    confirm: 'Conferma',
    cancel: 'Annulla',
    ok: 'OK',
    staffMessageTitle: 'MESSAGGIO DALLO STAFF',
  },
  lock: {
    requestAccess: 'RICHIEDI ACCESSO',
    requestSentTitle: 'RICHIESTA INVIATA',
    requestSentText: 'Attendi: il gestore sta sbloccando la postazione',
    cancelRequest: '(B) Annulla richiesta',
    rejectedTitle: 'RICHIESTA RIFIUTATA',
    rejectedText: 'Rivolgiti al banco',
    expiredTitle: 'RICHIESTA SCADUTA',
    expiredText: 'Il gestore non ha risposto in tempo: riprova o rivolgiti al banco',
    retry: 'Richiedi di nuovo',
    serverOffline: 'Server non raggiungibile: attendi qualche secondo o rivolgiti al banco',
    minimum: (minutes: number) => `Minimo ${String(minutes)} minuti`,
    timeStartsWithFirstGame: 'Il tempo parte con il primo gioco',
    hint: "Premi A sul controller oppure clicca per chiedere l'accesso",
  },
  home: {
    title: 'SELEZIONA IL TUO GIOCO',
    gamesSection: 'GIOCHI',
    appsSection: 'LAUNCHER E APP',
    emptyCatalog: 'Nessun gioco disponibile su questa postazione: rivolgiti al banco',
    enter: 'ENTRA →',
    time: 'TEMPO',
    amount: (rate: string) => `IMPORTO · ${rate}`,
    timeStartsWithFirstGame: 'IL TEMPO PARTE CON IL PRIMO GIOCO',
    minimum: (amount: string) => `MINIMO ${amount}`,
    paused: 'IN PAUSA',
    estimate: 'stima',
    offline: 'offline',
    opening: (name: string) => `Apertura di ${name}…`,
    staffCalled: 'Lo staff è stato avvisato',
    legendPlay: 'Gioca',
    legendBack: 'Indietro',
    legendSections: 'Cambia sezione',
    legendMenu: 'Menu sessione',
    legendAside: 'Chiama lo staff dal menu sessione',
    keyLb: 'LB',
    keyRb: 'RB',
  },
  sessionMenu: {
    title: 'MENU SESSIONE',
    station: 'POSTAZIONE',
    time: 'TEMPO',
    amount: 'IMPORTO',
    timeNotStarted: 'Non partito',
    home: 'Torna alla home',
    homeHint: 'Chiude il menu',
    callStaff: 'Chiama lo staff',
    callStaffHint: 'Avviso sul tablet del gestore',
    endSession: 'Termina sessione',
    endSessionHint: 'Si paga al banco',
    footer: 'A Conferma · B Chiudi',
    endConfirmTitle: 'Terminare la sessione?',
    endConfirmText: 'Il conto si paga al banco.',
  },
  sessionEnd: {
    title: 'SESSIONE TERMINATA',
    cleaningTitle: 'PULIZIA IN CORSO',
    totalTime: 'TEMPO TOTALE',
    amount: 'IMPORTO',
    rateLine: (rate: string, minimumMinutes: number) =>
      `Tariffa ${rate} · minimo ${String(minimumMinutes)} minuti`,
    payAtDesk: 'PAGA AL BANCO',
    estimateNote: 'Importo indicativo: il conto definitivo è al banco.',
    noBill: 'Il conto è al banco.',
    thanks: "Grazie per aver giocato all'Underdome",
    cleaningText:
      'Stiamo scollegando i tuoi account e ripulendo la postazione. Non spegnere il PC.',
    cleaningBye: 'Grazie e a presto!',
  },
  maintenance: {
    title: 'POSTAZIONE IN AGGIORNAMENTO',
    text: "Non è possibile usare la postazione durante l'aggiornamento. Rivolgiti al banco.",
  },
  launch: {
    /** "01 · EPIC GAMES"; con launcher `None` solo il numero, senza numero solo il launcher. */
    header: (number: string, launcher: string) =>
      [number, launcher].filter((part) => part !== '').join(' · '),
    running: 'AVVIO IN CORSO',
    started: 'GIOCO AVVIATO',
    failedTitle: 'AVVIO NON RIUSCITO',
    mayTakeMinute: 'può richiedere fino a un minuto',
    stepNumber: (n: number) => `${String(n)} · `,
    stepOpenLauncher: (launcher: string) => `Apertura di ${launcher}`,
    stepOpenGame: 'Apertura del gioco',
    stepUpdates: 'Controllo aggiornamenti del launcher',
    stepStartGame: 'Avvio del gioco',
    stepDone: 'FATTO',
    stepActive: 'IN CORSO',
    stepWaiting: 'IN ATTESA',
    timeNotStartedLead: 'Il tempo non è ancora partito:',
    timeNotStartedRest: 'parte quando il gioco si apre.',
    timeStarted: 'Il tempo è partito.',
    accountHint:
      'Se il launcher chiede di accedere, usa il tuo account: a fine sessione viene scollegato e cancellato dalla postazione.',
    timedOutTitle: 'Il gioco non si è ancora aperto.',
    timedOutText:
      "Se il launcher chiede di accedere o di aggiornare, completa l'operazione: il tempo parte solo quando il gioco si apre.",
    retry: 'Riprova',
    backHome: 'Torna alla home',
  },
  launchers,
  launcherNames,
  controllerGlyphs: {
    A: 'A',
    B: 'B',
    'LB RB': 'LB RB',
    START: 'START',
  } satisfies Record<ControllerGlyph, string>,
  stationStates,
  accessStatuses,
  launchSteps,
  catalogKinds: {
    Game: 'Gioco',
    Launcher: 'Launcher',
    App: 'App',
  },
} as const;
