// Testi visibili della postazione (NF-10).
import type { AccessRequestStatus, LaunchStep, StationState } from '../bridge/protocol';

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

export const it = {
  diagnostics: {
    title: 'Schermata provvisoria – M4',
    subtitle: 'Solo per le prove sul PC pilota: verrà sostituita dalle schermate definitive (M5).',
    stationHeading: 'Postazione',
    station: 'Postazione',
    state: 'Stato',
    server: 'Server',
    serverOnline: 'Collegato',
    serverOffline: 'Non collegato',
    snapshotError: 'Fotografia non disponibile',
    sessionHeading: 'Sessione',
    elapsed: 'Tempo trascorso',
    amount: 'Importo stimato',
    noSession: 'Nessuna sessione aperta',
    timeNotStarted: 'Il tempo parte con il primo gioco',
    paused: 'In pausa',
    accessHeading: 'Richiesta di accesso',
    accessStatus: 'Esito',
    requestAccess: 'Richiedi accesso',
    cancelAccessRequest: 'Annulla richiesta',
    endSession: 'Termina sessione',
    callStaff: 'Chiama lo staff',
    staffMessage: 'Messaggio del gestore',
    launchHeading: 'Ultimo avvio',
    noLaunch: 'Nessun avvio',
    catalogHeading: 'Catalogo',
    catalogEmpty: 'Catalogo vuoto',
    launch: 'Avvia',
    close: 'Chiudi',
    coverAlt: (name: string) => `Copertina di ${name}`,
    lastOutcome: 'Ultimo esito',
    outcomeAccepted: 'Accettata',
    outcomeRejected: 'Rifiutata',
    outcomeFailed: 'Non riuscita',
    errorCode: (code: string) => `codice: ${code}`,
  },
  stationStates,
  accessStatuses,
  launchSteps,
  catalogKinds: {
    Game: 'Gioco',
    Launcher: 'Launcher',
    App: 'App',
  },
} as const;
