# 043 – `client-ui`: ponte tipizzato verso la shell, Content-Security-Policy e schermata provvisoria di diagnostica

## 1. Obiettivo

Dare a `web/client-ui` il minimo indispensabile per provare M4 dalla postazione: un modulo tipizzato che parla con la shell tramite `window.chrome.webview` con lo stesso elenco chiuso di messaggi del 034, un hook che tiene lo stato della postazione, la Content-Security-Policy del frontend e una schermata **provvisoria** di diagnostica (stato, tempo, catalogo, pulsanti) che M5 sostituirà con le schermate vere.

## 2. Requisiti

- Milestone: **M4**, caselle 2 e 3 (prove end-to-end dalla postazione). Le schermate vere sono **M5**.
- **AG-07** (il frontend chiede l'avvio di una voce per id, mai comandi), **TR-07** (tempo e importo dalla stima dell'agente), **CV-03** (esito della richiesta), **FE-09**, **FE-10**, **FE-11** (catalogo e immagini locali), **SC-11**, **SC-12** (CSP, nessuna risorsa esterna), **NF-10** (testi in `i18n`), **FE-01**/**PN-16** (solo token del design system, anche nella schermata provvisoria).
- Rimandato dalla revisione M1: "Content-Security-Policy (prima di M4)" per il frontend della postazione.

## 3. Lato

**Postazione** (frontend): `web/client-ui`.

## 4. Implementatore

**`frontend-engineer`**. Dipende da **034** (tipi e fixture d'oro). Può procedere in parallelo ai piani dell'agente; la prova dal vivo richiede **041** e **042**.

## 5. Progettazione

### 5.1 Tipi (`src/bridge/protocol.ts`)

- Unione discriminata su `type` di tutti i messaggi del 034 (stessi nomi di campo camelCase, enum come unioni di stringhe: `'Accepted' | 'Rejected' | 'Failed'`, `StationState` come stringa: in pipe viaggia come stringa per convenzione del 034).
- Costanti `FRONTEND_TO_AGENT_TYPES` (7) e `AGENT_TO_FRONTEND_TYPES` (10) + `shellInfo`.
- Validatori a mano senza librerie nuove (`isAgentToFrontendMessage(x): x is …`): controllano `type` ammesso e tipi dei campi obbligatori; tutto il resto è scartato.

### 5.2 Ponte (`src/bridge/shellBridge.ts`)

- `createShellBridge(webview = window.chrome?.webview)`: `postMessage` per le richieste, `addEventListener('message')` per le risposte e le notifiche.
- Richieste con `requestId = crypto.randomUUID()`; promessa risolta da `result`/`snapshot` con lo stesso id; scadenza `REQUEST_TIMEOUT_MS` (5 000, in `src/config.ts`) → `{ outcome: 'Failed', errorCode: 'timeout' }`.
- Messaggi in arrivo non validi → ignorati (in sviluppo `console.warn`).
- API: `getSnapshot()`, `requestAccess()`, `cancelAccessRequest()`, `launchItem(id)`, `closeItem(id)`, `endSession()`, `callStaff()`, `subscribe(listener)`.
- Fuori da WebView2 (`window.chrome?.webview` assente): in `import.meta.env.DEV` un ponte finto `src/bridge/mockShellBridge.ts` con stato simulato (per `vite dev` nel browser); in produzione un ponte "non disponibile" che risponde `agent-unavailable`. Il ponte finto non deve finire nel pacchetto di produzione (import dinamico condizionato da `import.meta.env.DEV`).

### 5.3 Stato (`src/bridge/useShellState.ts`)

Hook React unico: all'avvio e a ogni `connectivityChanged` → `getSnapshot`; applica `stateChanged`, `sessionTick`, `accessRequestChanged`, `showMessage`, `launchProgress`, `foregroundChanged`; `catalogChanged` → nuovo `getSnapshot`; `shellInfo` → base delle immagini. Restituisce `{ snapshot, tick, accessStatus, message, launch, foreground, mediaBaseUrl, actions }`.

### 5.4 Schermata provvisoria (`src/dev/DiagnosticsScreen.tsx`)

- **Non** è il design M5: intestazione ben visibile "Schermata provvisoria – M4" (testo in `i18n/it.ts`), layout semplice, solo token CSS del design system (nessun colore sparso), utilizzabile con mouse e tastiera (il controller è M5).
- Mostra: postazione e nome, stato, server collegato/non collegato, tempo trascorso (`hh:mm:ss`) e importo stimato in euro (`Intl.NumberFormat('it-IT', { style: 'currency', currency: 'EUR' })` dai centesimi interi, nessun calcolo d'importo nel frontend), messaggio "Il tempo parte con il primo gioco" se il tempo non è partito (TR-07), esito della richiesta di accesso, messaggio del gestore, ultimo `launchProgress`, elenco del catalogo con copertina (`mediaBaseUrl + coverFileName`), nome, tipo e pulsanti "Avvia"/"Chiudi"; pulsanti "Richiedi accesso", "Annulla richiesta", "Termina sessione", "Chiama lo staff". Ogni esito `Rejected`/`Failed` mostra il codice in chiaro.
- `App.tsx` mostra questa schermata al posto del segnaposto.

### 5.5 Content-Security-Policy

- Plugin Vite locale `cspPlugin` (in `vite.config.ts`, `apply: 'build'`, `transformIndexHtml`) che aggiunge il `<meta http-equiv="Content-Security-Policy">` **solo nella build** (in `vite dev` lo script di React Refresh è in linea):
  `default-src 'none'; script-src 'self'; style-src 'self'; img-src 'self' ${VITE_MEDIA_ORIGIN}; font-src 'self'; connect-src 'none'; base-uri 'none'; form-action 'none'; object-src 'none'`.
- `VITE_MEDIA_ORIGIN` da `web/client-ui/.env` (versionato, valore `https://media.underdome.example`, uguale a `Shell:MediaHost`); la build fallisce se manca o non è `https://`.
- Nessuna risorsa esterna (font, script, immagini da Internet) nel pacchetto.

### 5.6 Allineamento con il C#

Test Vitest che legge le fixture d'oro `tests/fixtures/shell-protocol/*.json` (034) e verifica che i validatori accettino ogni messaggio agente → frontend e che i messaggi costruiti dal ponte per le richieste abbiano la stessa forma delle fixture shell → agente.

## 6. Criteri di accettazione

1. Il ponte invia solo i 7 tipi di richiesta, con `requestId`, e accetta solo i tipi agente → frontend validi; i messaggi non validi sono ignorati. [AG-07, SC-01]
2. Le richieste senza risposta scadono in 5 s con `timeout`. [AG-07]
3. Lo stato si aggiorna con le notifiche e il catalogo si ricarica su `catalogChanged`. [FE-09, TR-07]
4. La schermata provvisoria permette di provare richiesta di accesso, annullamento, avvio e chiusura di una voce, fine sessione e chiamata dello staff, e mostra tempo, importo e messaggio "Il tempo parte con il primo gioco". [TR-07, CV-03]
5. Gli importi sono mostrati dai centesimi interi senza calcoli nel frontend. [TR-02]
6. La build contiene la CSP di 5.5; `vite dev` funziona senza CSP. [SC-11, SC-12]
7. Il ponte finto non è nel pacchetto di produzione. [SC-12]
8. Tipi TS e fixture C# sono allineati. [AG-07]
9. Testi in `i18n/it.ts`; solo token del design system. [NF-10, FE-01]

## 7. Casi di test

### Automatici (PC di sviluppo)

| Criterio | Tipo | Input | Atteso |
| --- | --- | --- | --- |
| 1 | Vitest `shellBridge.test.ts` (mock di `window.chrome.webview`) | `launchItem(id)`; messaggio in arrivo `closeWindows`; `{ type: 'snapshot' }` senza campi | `postMessage` con `type: 'launchItem'`, `requestId`, `catalogItemId`; ignorati gli altri due. `describe('AG-07 …')` |
| 2 | Vitest (timer finti) | richiesta senza risposta per 5 s | `{ outcome: 'Failed', errorCode: 'timeout' }` |
| 3 | Vitest `useShellState.test.tsx` | `snapshot`, poi `sessionTick`, poi `catalogChanged` | stato aggiornato; secondo `getSnapshot` inviato. `describe('TR-07 …')` |
| 4 | Vitest + Testing Library `DiagnosticsScreen.test.tsx` | snapshot con sessione aperta e tempo non partito; clic su "Richiedi accesso", "Avvia", "Termina sessione" | testo "Il tempo parte con il primo gioco"; messaggi giusti inviati; esito `Rejected/not-allowed-in-state` mostrato |
| 5 | Vitest | `estimatedAmountCents = 667` | "6,67 €" (spazio non separabile incluso secondo `Intl`) |
| 6 | Comando (qa) | `npm --prefix web run build` e lettura di `web/client-ui/dist/index.html` | meta CSP presente con `img-src 'self' https://media.underdome.example` e `connect-src 'none'` |
| 6 | Comando (qa) | `.env` senza `VITE_MEDIA_ORIGIN` | build fallita con messaggio chiaro |
| 7 | Comando (qa) | `Select-String -Path web/client-ui/dist/assets/*.js -Pattern 'mockShellBridge'` | nessuna occorrenza |
| 8 | Vitest `fixtures.test.ts` | tutte le fixture del 034 | validate |
| 9 | Ispezione + lint | `Grep "#[0-9a-fA-F]{3,6}\|rgb\(" web/client-ui/src` | nessun colore fuori dai token |

### Collaudo sul PC pilota (con l'utente, dopo 041, 042, 044)

1. Dalla schermata provvisoria: "Richiedi accesso" → il tablet suona; accettazione → stato "Sessione aperta", "Il tempo parte con il primo gioco".
2. "Avvia" su un gioco → avanzamento visibile; al gioco avviato il tempo parte (TR-03).
3. "Termina sessione" → stato "Chiusura"; il pannello apre il conto.

## 8. Vincoli e rischi

- **Schermata provvisoria**: non va mostrata ai clienti veri; in M4 il pilota si usa solo per prove. M5 la sostituisce e la rimuove (o la tiene dietro un'impostazione di sviluppo).
- **CSP in meta**: `frame-ancestors` non si può mettere in un meta; non serve (la pagina non è mai in un frame).
- **Origine delle immagini fissata alla build**: se si cambia `Shell:MediaHost` bisogna ricompilare il frontend; documentato in `.env`.
- Anticheat: nessun impatto.
- Revisione `security-reviewer`: leggera (CSP, ponte), dentro la revisione finale di M4.

## 9. Fuori ambito

- Schermate Blocco, Home, Avvio, Fine sessione, Manutenzione, gamepad, animazioni, cache del catalogo lato frontend (M5).

## 10. Domande decise

| # | Domanda | Proposta consigliata | Alternative |
| --- | --- | --- | --- |
| Q76 | **Frontend in M4.** Il frontend vero è M5, ma per provare sul PC pilota l'avvio dei giochi dalla shell, la richiesta di accesso e la fine sessione serve un'interfaccia. | In M4 un **ponte tipizzato** (che resta in M5) e una **schermata provvisoria di diagnostica** con pulsanti, senza il design definitivo; M5 la sostituisce. | (B) Nessuna interfaccia in M4: sul pilota si provano solo i comandi dal pannello e l'avvio manuale dei giochi dai launcher (avvio dalla shell, AG-07, provato solo in M5). |

## 11. Stato

`implementato` (2026-12-15), da `frontend-engineer`. Approvato il 2026-12-15. L'utente ha approvato in blocco tutte le proposte consigliate delle domande aperte Q61–Q77.

**Nota di implementazione (2026-12-15).**
- Ponte, tipi, validatori, stato, schermata provvisoria e CSP come da par. 5. I validatori stanno in un file a parte (`src/bridge/validators.ts`) invece che in `protocol.ts`.
- `createShellBridge(webview)` resta sincrono; `loadShellBridge()` sceglie WebView2, ponte finto (solo `import.meta.env.DEV`, import dinamico) o ponte "non disponibile". Il ponte si crea in `main.tsx` prima del rendering e ripropone l'ultimo `shellInfo` ai nuovi ascoltatori, così il `shellInfo` mandato dalla shell dopo `NavigationCompleted` non va perso.
- `useShellState` espone in più `snapshotError` (codice dell'ultimo errore di `getSnapshot`, es. `agent-unavailable`), mostrato dalla schermata provvisoria; su `stateChanged` senza `sessionId` il tempo viene tolto.
- Build: `assetsInlineLimit: 0`, così nessuna risorsa finisce in linea come `data:` (la CSP la bloccherebbe). Il meta CSP è il primo elemento di `<head>`.
- `.env` versionato: la radice del repository ignora `.env`, quindi `web/client-ui/.gitignore` contiene `!.env` (il file ha solo l'origine pubblica delle immagini, nessun segreto).
- Rimossi il segnaposto (`App.css`, testi `appTitle`/`placeholder`).
- Verifiche locali: `npm run lint`, `npm run format:check`, `npm run typecheck`, `npm run build`, `npm test` verdi (client-ui 7 file / 65 test); `dist/index.html` contiene la CSP; nessuna occorrenza di `mockShellBridge` negli asset; build con `VITE_MEDIA_ORIGIN` vuota o `http://` fallita con messaggio chiaro.

**File toccati** (`web/client-ui/`): `.env`, `.gitignore`, `vite.config.ts`, `src/App.tsx`, `src/App.test.tsx`, `src/main.tsx`, `src/config.ts`, `src/config.test.ts`, `src/format.ts`, `src/format.test.ts`, `src/i18n/it.ts`, `src/bridge/protocol.ts`, `src/bridge/validators.ts`, `src/bridge/shellBridge.ts`, `src/bridge/shellBridge.test.ts`, `src/bridge/mockShellBridge.ts`, `src/bridge/useShellState.ts`, `src/bridge/useShellState.test.tsx`, `src/bridge/fixtures.test.ts`, `src/dev/DiagnosticsScreen.tsx`, `src/dev/DiagnosticsScreen.css`, `src/dev/DiagnosticsScreen.test.tsx`, `src/test/fakeWebView.ts`, `src/test/sampleSnapshot.ts`; eliminato `src/App.css`.

`testato` (2026-12-18, `qa-engineer`). Verifica indipendente dal piano: criteri 1–2 `shellBridge.test.ts`; 3 `useShellState.test.tsx`; 4 `DiagnosticsScreen.test.tsx`; 5 `format.test.ts`; 6 comando: `web/client-ui/dist/index.html` contiene la CSP con `img-src 'self' https://media.underdome.example` e `connect-src 'none'` (build del 2026-12-18); 7 nessuna occorrenza di `mockShellBridge` in `dist/assets/*.js`; 8 `fixtures.test.ts`; 9 lint e nessun colore letterale in `web/client-ui/src`.

- Caso "`.env` senza `VITE_MEDIA_ORIGIN` → build fallita" coperto da `config.test.ts` e verificato dall'implementatore; qa non ha modificato `.env`.
- Suite: `./scripts/ci.ps1` verde (build Release 0 avvisi; xUnit 2 450 passati, 0 falliti, 1 saltato [`PublishedStation_HasOnlyAllowedNativeBinaries_AndNoDrivers`, senza `artifacts/station`]: Domain 740, Agent 303, Agent.IntegrationTests 19, Shell 126, Server 1 262; Vitest 400 [design-system 90, client-ui 65, panel 245]; Pester 202, 0 falliti; PSScriptAnalyzer pulito); `dotnet test Underdome.sln` ripetuto 5 volte di fila: 5 su 5 verdi, ognuna con 2 450 passati, 0 falliti, 1 saltato.
- Da collaudare sul PC pilota: guida `docs/guides/pilot-m4-agent-shell.md` §12 (esiti in `docs/06-collaudo-pilota.md`): voce 3 e voci 7a–7d, passi 1–2 (schermata provvisoria: richiesta, avvio, "Il tempo parte con il primo gioco").

**Stato finale: `chiuso` (2026-12-29).** M4 chiusa: QA verificato, revisione di sicurezza approvata con riserve (rilievi rimandati a M6 in `docs/02-piano-di-lavoro.md`), prova generale tablet + PC di Max riuscita (`docs/06-collaudo-pilota.md`).
