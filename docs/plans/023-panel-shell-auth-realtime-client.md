# 023 – Infrastruttura `web/panel`: auth PIN, blocco inattività, client REST+CSRF, SignalR e audio notifiche

## 1. Obiettivo

Costruire lo scheletro funzionante di `web/panel`: client HTTP tipizzato con gestione automatica CSRF ed errori, client SignalR `@microsoft/signalr` connesso a `/hubs/panel` con riconnessione automatica, schermata di login operatore con `PinPad`, blocco automatico per inattività sincronizzato con il server, shell di navigazione con header Underdome e orologio `Europe/Rome`, sintetizzatore Web Audio per le notifiche di richiesta accesso/avvisi e dizionario italiano centralizzato (`i18n/it.ts`).

## 2. Requisiti

- Milestone: **M3 – Pannello MVP**, casella 1 ("Login operatore con PIN, scadenza per inattività (PN-14, SC-14)") e fondamenta per caselle 2–4.
- **PN-14** (accesso con PIN operatore, indicazione operatore attivo e ruolo), **SC-14** (blocco per inattività, logout, sessione cookie + CSRF), **PN-02** (infrastruttura audio per richieste di accesso), **PN-15** (layout responsive tablet/telefono), **PN-16** (design system Underdome), **NF-10** (tutti i testi in `web/panel/src/i18n/it.ts`).

## 3. Lato

**Server – frontend pannello** (`web/panel/`).

## 4. Implementatore

**`frontend-engineer`**. Dipende da **016** (API `/api/auth/*`), **017** (`/hubs/panel`) e **022** (`@underdome/design-system`). Rientra nella revisione `security-reviewer` a fine M3 (Q37).

## 5. Progettazione

### 5.1 Dipendenze e configurazione

- Aggiungere `@microsoft/signalr` (versione pinned `10.0.x`, Q36) in `web/panel/package.json` e aggiornare `web/package-lock.json`.
- Verificare `web/panel/vite.config.ts`: ha già i proxy `/api`, `/hubs` (con `ws: true`) e `/health` verso `process.env.UNDERDOME_SERVER_URL ?? 'https://localhost:5443'` con `secure: false` (solo sviluppo). Nessun altro path serve perché anche le immagini del pannello passano da `/api/media/{sha256}`.

### 5.2 Architettura dei moduli (`web/panel/src/`)

```text
web/panel/src/
├─ i18n/
│  └─ it.ts                    # tutti i testi visibili (login, header, tabs, errori, stati, azioni)
├─ lib/
│  ├─ format.ts                # formatCents(360) -> "3,60 €", formatDuration(4320) -> "1:12", formatTimeRome, formatDateRome (Intl.DateTimeFormat 'it-IT', timeZone: 'Europe/Rome')
│  ├─ sound.ts                 # Web Audio API: doppio beep gradevole per richiesta accesso, tono breve per avviso critico; gestione stato muted in localStorage; sblocco AudioContext al primo gesto utente
│  └─ errors.ts                # ApiError tipizzato da ProblemDetails / codici HTTP (401, 403, 409, 423 con retryAfterSeconds, 429)
├─ api/
│  ├─ types.ts                 # tipi TypeScript stretti allineati ai DTO server (016–020)
│  ├─ client.ts                # wrapper fetch: credentials 'same-origin', cache csrfToken in memoria, iniezione automatica X-CSRF-TOKEN su mutazioni, retry 1 volta su refresh /api/auth/csrf, callback onUnauthorized su 401
│  ├─ authApi.ts               # getOperators, getMe, login, logout, getCsrf
│  └─ panelHub.ts              # factory HubConnection('/hubs/panel') con withAutomaticReconnect([0, 1000, 2000, 5000, 10000]), stato connessione ('connected' | 'reconnecting' | 'disconnected'), callback onReconnected per risincronizzare gli stati via REST
├─ state/
│  ├─ AuthContext.tsx          # stato operatore corrente, login/logout, timer inattività lato client (ascolta pointerdown/keydown/touchstart, scatta a inactivityMinutes dal server chiamando logout + tornando al login con banner "Sessione bloccata per inattività"), pulsante manuale "Blocca"
│  └─ RealtimeContext.tsx      # mantiene la connessione SignalR attiva solo quando autenticato; espone stato connessione e subscribe tipizzati agli eventi hub (StationChanged, AccessRequestCreated, AccessRequestResolved, SessionClosed, AlertRaised, AlertAcknowledged, CommandStatusChanged, CatalogUpdated)
├─ features/
│  └─ auth/
│     ├─ LoginScreen.tsx       # logo Underdome, titolo "PANNELLO GESTIONE", griglia bottoni operatori (touch ≥ 44px), PinPad, banner errore PIN/lockout con countdown, banner "Sessione scaduta per inattività", stato vuoto guidato se non ci sono operatori ("Crea il primo operatore con admin create-operator")
│     └─ LoginScreen.css
├─ components/
│  └─ PanelShell.tsx           # PanelHeader + HazardStripe 8px + banner stato riconnessione SignalR + toggle audio + pulsante Blocca + container fluido max-width 1400px (responsive tablet e smartphone ≥ 360px)
└─ App.tsx                     # switches tra LoginScreen e PanelShell con tab attive: POSTAZIONI | CATALOGO | CASSA | IMPOSTAZIONI (AGGIORNAMENTI nascosta in M3, Q41), sincronizzate con hash/URL (/postazioni, /catalogo, /cassa, /impostazioni)
```

### 5.3 Sicurezza lato client

- **Nessun segreto o PIN salvato** in `localStorage`, `sessionStorage` o cookie JS. In `localStorage` sta solo una preferenza non sensibile (`underdome.panel.muted`).
- **Scadenza inattività coerente (SC-14)**: il timer lato browser è una comodità UX per chiudere subito la vista sul tablet dopo `inactivityMinutes`; la sicurezza reale resta sul server (cookie scaduto → `401` → `onUnauthorized` riporta immediatamente a `LoginScreen` e disconnette `/hubs/panel`).
- **Zero `style={{...}}` inline** e zero `dangerouslySetInnerHTML` (CSP `style-src 'self'`, `script-src 'self'`).
- **Orari e soldi**: solo visualizzazione (`formatCents` riceve `number` intero di centesimi dal server, mai calcoli con `float`/`double` per decidere importi).

## 6. Criteri di accettazione

1. All'avvio, se `GET /api/auth/me` risponde `401`, viene mostrata `LoginScreen` con i pulsanti degli operatori abilitati da `GET /api/auth/operators` e il `PinPad`. [PN-14, SC-14]
2. Inserendo il PIN corretto, `POST /api/auth/login` apre `PanelShell` mostrando nome operatore, ora locale `Europe/Rome`, le 4 schede M3 (`POSTAZIONI`, `CATALOGO`, `CASSA`, `IMPOSTAZIONI` — `AGGIORNAMENTI` nascosta, Q41), e apre `/hubs/panel`. [PN-14, PN-16]
3. PIN errato mostra messaggio chiaro; `423 Locked` mostra il tempo di attesa; `429` mostra avviso troppi tentativi; il PIN nel campo si azzera sempre dopo un invio fallito. [SC-14]
4. Dopo `inactivityMinutes` senza interazione dell'utente (o al click su "Blocca"), il pannello chiama `POST /api/auth/logout`, disconnette `/hubs/panel` e mostra `LoginScreen` con il messaggio "Sessione bloccata per inattività". Qualunque `401` da API provoca lo stesso ritorno immediato al login. [SC-14]
5. Tutte le richieste mutative (`POST`/`PUT`/`DELETE`) del client API includono automaticamente `X-CSRF-TOKEN` e `credentials: 'same-origin'`. [SC-14]
6. `sound.ts` riproduce un suono sintetizzato via Web Audio API (senza file audio né richieste esterne), rispetta il pulsante muto e non lancia eccezioni se l'AudioContext è assente/bloccato. [PN-02]
7. `formatCents`, `formatDuration` e i formatter `Europe/Rome` producono esattamente i formati dei mockup (`"3,60 €"`, `"1:12"`, `"18:42"`). [PN-16, TR-02]
8. Tutti i testi visibili stanno in `web/panel/src/i18n/it.ts`; il layout dell'header e del login è usabile sia su tablet sia su telefono (360 px) senza overflow orizzontale; `no-literal-colors.test.ts` e `lint`/`typecheck`/`build` verdi. [PN-15, PN-16, NF-10]

## 7. Casi di test

| Criterio | Tipo | Input | Atteso |
| --- | --- | --- | --- |
| 1 | Vitest `LoginScreen.test.tsx` | Mock `GET /api/auth/me` → 401, `GET /api/auth/operators` → `[Max, Anna]` | Renderizza i 2 operatori e il `PinPad`; caso lista vuota mostra guida CLI. |
| 2 | Vitest `AuthFlow.test.tsx` | Selezione `Max` + PIN `123456` → `POST /api/auth/login` 200 | Mostra `PanelShell` con `Operatore: Max`, 4 tab (senza `AGGIORNAMENTI`) e avvia connessione hub mockata. |
| 3 | Vitest `LoginScreen.test.tsx` | Risposte `401`, `423 { retryAfterSeconds: 60 }`, `429` | Messaggi localizzati da `it.ts`, campo PIN svuotato dopo errore. |
| 4 | Vitest `InactivityLock.test.tsx` (`vi.useFakeTimers`) | Login con `inactivityMinutes: 1` → 60 s senza eventi; poi test con click al sec 40 | Nel primo caso logout + ritorno a `LoginScreen` con avviso inattività; nel secondo il timer si resetta. Su `401` da API ritorno immediato al login. |
| 5 | Vitest `apiClient.test.ts` | Chiamata `POST` con `csrfToken` in memoria; caso `400` CSRF scaduto → refresh | Header `X-CSRF-TOKEN` presente e `credentials: 'same-origin'`. |
| 6 | Vitest `sound.test.ts` | Chiamata `playAccessRequest()` con mock `AudioContext`, con `muted=true`, senza `AudioContext` | Crea oscillatore se non muto; silenzioso se muto; nessuna eccezione se assente. |
| 7 | Vitest `format.test.ts` | `formatCents(150)`, `formatCents(667)`, `formatDuration(4320)`, timestamp UTC in ora solare e ora legale | `"1,50 €"`, `"6,67 €"`, `"1:12"`, ore `Europe/Rome` corrette (+1/+2). |
| 8 | Vitest + `build.ps1` | Test suite completa `web/` | 0 colori letterali, 0 `style={`, 0 errori a11y/TS/ESLint. |

Casi obbligatori di `billing-rules`: `formatCents` verificato sui valori esatti (`150` → `"1,50 €"`, `200` → `"2,00 €"`, `500` → `"5,00 €"`, `667` → `"6,67 €"`, `333` → `"3,33 €"`, `360` → `"3,60 €"`, `625` → `"6,25 €"`).

## 8. Vincoli e rischi

- **Sblocco AudioContext sui browser mobile/tablet**: i browser bloccano l'audio prima di un gesto dell'utente. Siccome l'operatore fa sempre tap per inserire il PIN al login, sbloccare/riprendere l'`AudioContext` sul primo click/tap della pagina garantisce che il suono delle richieste (`PN-02`) funzioni affidabilmente sul tablet!
- **Riconnessione SignalR**: dopo una disconnessione temporanea (es. telefono del gestore che cambia punto di accesso Wi-Fi in sala), al `onreconnected` le viste devono rifare una lettura REST per non perdere eventi avvenuti durante il buco di rete.

## 9. Fuori ambito

- Contenuto delle 4 schede applicative: `POSTAZIONI` (`024`), `CASSA` (`025`), `CATALOGO` (`026`), `IMPOSTAZIONI` (`027`). In questo piano ogni scheda renderizza un contenitore segnaposto leggero che i piani `024`–`027` sostituiscono.

## 10. Stato

`implementato, in attesa di qa-engineer` (2026-12-11). L'utente ha approvato in blocco tutte le proposte delle domande aperte (Q36–Q53) e confermato l'allineamento dei mockup.

**Verifica `qa-engineer` (2026-12-11): esito verificato.** Verificato allineamento 1:1 DTO server ↔ `types.ts` ed eventi `IPanelClient`, tutti i criteri 1–8 e i 7 valori `billing-rules` su `formatCents`, zero colori letterali/inline styles/emoji/segreti in storage; aggiunti 26 test indipendenti (`qa-format-sound.test.ts`, `qa-client-config.test.ts`, `qa-panel-shell-realtime.test.tsx`). Suite `web/` verde (`lint`, `typecheck`, `format:check`, `build`, Vitest **149/149**).

**Stato: `testato` (2026-12-11).** Resta la revisione finale `security-reviewer` a fine M3 (Q37) e la verifica visiva/audio sul tablet Surface Pro 5.

**Stato finale: `chiuso` (2026-12-14).** Approvato da `security-reviewer`; il rilievo I1 (richieste automatiche) è chiuso dai piani 029 e 032, m6 dal piano 032. Verifica visiva/audio sul tablet da eseguire con l'utente.

## Domande decise

Tutte le domande trasversali (`Q36`–`Q42`, inclusa `Q36` su `@microsoft/signalr` e `Q41` su tab `AGGIORNAMENTI`) sono nel piano `016`. Nessuna domanda specifica aggiuntiva.
