# 032 – Pannello web: richieste automatiche "di background", sessione allineata all'attività reale, motivo del blocco manuale

## 1. Obiettivo

Fare in modo che solo l'interazione reale dell'operatore prolunghi la sessione del pannello: tutte le richieste che il pannello fa da solo (aggiornamenti dopo eventi SignalR, riconnessione, negoziazione dell'hub) inviano `X-Underdome-Background: 1`; l'attività locale (tocchi senza chiamate al server) tiene viva la sessione con un rinnovo esplicito limitato nel tempo; il blocco manuale non viene più mostrato come blocco per inattività.

## 2. Requisiti

- Milestone: **M3 – Pannello MVP**, correzioni della revisione finale `security-reviewer` di M2/M3 (rilievo **I1** parte client, rilievo **m6**).
- **SC-14** (scadenza per inattività, che deve dipendere dall'interazione umana), **PN-14** (operatore attivo), **PN-01** / **PN-02** (aggiornamenti in tempo reale invariati), **NF-10** (testi in `web/panel/src/i18n/it.ts`), **PN-16** (design system: nessun nuovo colore).
- Riferimenti: piano `016` criterio 4, piano `023` (client REST/CSRF, SignalR, timer di inattività; criterio 4 modificato per il blocco manuale, vedi Q59).

## 3. Lato

**Server – frontend pannello** (`web/panel/`).

## 4. Implementatore

**`frontend-engineer`**. Dopo il piano **029** (lato server: l'hub non rinnova più la sessione, condizione per la verifica completa di I1); può procedere in parallelo al piano 030. Ordine completo nel piano 029, par. 4.

## 5. Progettazione

### 5.1 Client HTTP (`web/panel/src/api/client.ts`)

- Costante esportata `BACKGROUND_HEADER_NAME = 'X-Underdome-Background'`.
- `ApiRequestOptions` riceve `background?: boolean`: se `true`, `executeRequest` imposta `BACKGROUND_HEADER_NAME: '1'`. Vale anche per il retry CSRF e per `refreshCsrfToken` chiamato durante una richiesta di background (passare il flag).
- Nuovo metodo `ApiClient.asBackground(): ApiClient`: restituisce una vista dello stesso client (stesso token CSRF, stesso handler `onUnauthorized`) che forza `background: true` su ogni richiesta. Esportare `backgroundApiClient = apiClient.asBackground()`.
- Tracciamento dell'ultima richiesta interattiva: `executeRequest` registra `lastInteractiveAt = Date.now()` quando una richiesta **non** di background riceve una risposta con stato diverso da `0` e da `401` (il server l'ha accettata e ha rinnovato la sessione). Nuovo metodo `getLastInteractiveAt(): number | null`; `setCsrfToken(null)` al logout non lo azzera, lo azzera `resetSessionTracking()` chiamato da `AuthContext` al login/blocco.
- Un `401` su una richiesta di background invoca comunque `onUnauthorized` (ritorno al login con "Sessione scaduta").

### 5.2 Funzioni API e refetch automatici

Le funzioni di lettura accettano già un `client: ApiClient` come ultimo parametro (`listStations`, `listOpenAlerts`, `getDailyReport` in `stationsApi.ts`; `getDailyReport`, `querySessions` in `cashApi.ts`; `getCatalog` in `catalogApi.ts`): i refetch automatici passano `backgroundApiClient`. Nessuna nuova firma.

| File | Punto | Cambiamento |
| --- | --- | --- |
| `features/stations/useStationsLive.ts` | `refreshDailyReport`, `refreshAll` | Parametro opzionale `{ background?: boolean }` (predefinito `false`); handler `SessionClosed` → `refreshDailyReport({ background: true })`; `onReconnected` → `refreshAll({ background: true })`. Le chiamate da azioni dell'operatore in `StationsPage.tsx` (righe ~245, ~352, ~511, ~661) restano interattive. `UseStationsLiveResult` aggiornato. |
| `features/cash/CashPage.tsx` | `loadReport`, `loadHistory`, `loadStations` | Secondo parametro `{ background?: boolean }`; handler `SessionClosed`, `StationChanged`, `onReconnected` → background. Il caricamento al cambio di data/filtri resta interattivo. |
| `features/catalog/CatalogPage.tsx` | `loadData` | Parametro `{ background?: boolean }`; `CatalogUpdated` e `onReconnected` → background. |
| `features/settings/SettingsPage.tsx` | `loadStationsData` | `onReconnected` → background. |
| `api/panelHub.ts` | `createPanelHubConnection` | `.withUrl(PANEL_HUB_URL, { headers: { [BACKGROUND_HEADER_NAME]: '1' } })`: l'header va sulla negoziazione e sui trasporti HTTP; l'upgrade WebSocket non può portarlo, per questo il server (piano 029) tratta come non interattivo l'intero percorso `/hubs/panel`. |

L'implementatore cerca con `Grep` altri `subscribe(`, `onReconnected(` o timer che chiamano API e applica la stessa regola: **è di background ogni richiesta non causata direttamente da un gesto dell'operatore**. Il caricamento iniziale di una scheda aperta dall'operatore è interattivo.

### 5.3 Rinnovo della sessione sull'attività locale (`state/AuthContext.tsx`)

Proposta consigliata della domanda **Q58**. Senza questo, con le richieste automatiche non più conteggiate, un operatore che usa il pannello senza provocare chiamate al server (scorre la mappa, apre e chiude dettagli) verrebbe disconnesso dal server dopo `inactivityMinutes` mentre il timer locale lo considera attivo.
- Nel gestore degli eventi `pointerdown`/`keydown`/`touchstart` già presente: se `status === 'authenticated'`, nessun rinnovo in corso e `Date.now() - (apiClient.getLastInteractiveAt() ?? 0) >= touchIntervalMs`, chiama `touchSession()`.
- `touchIntervalMs = Math.min(60_000, inactivityMinutes * 60_000 / 4)` (costante di interfaccia, non configurazione di sala).
- `touchSession()` usa `GET /api/auth/me` **interattivo** (`getMe`), aggiorna `inactivityMinutes` e il token CSRF dalla risposta; su `401` porta al login con motivo `'expired'`; altri errori (rete) vengono ignorati.

### 5.4 Motivo del blocco manuale (m6)

- `state/useAuth.ts`: `LockReason = 'inactivity' | 'manual' | 'expired' | null`.
- `state/AuthContext.tsx`, `lock`: `setLockReason(reason)` (correzione della riga `reason === 'inactivity' ? 'inactivity' : 'inactivity'`).
- `features/auth/LoginScreen.tsx`: banner per motivo — `'inactivity'` → `it.login.inactivityBanner`, `'expired'` → `it.login.sessionExpiredBanner`, `'manual'` → nuovo `it.login.manualLockBanner` (testo da Q59, proposta "Pannello bloccato."), stesso componente e stile del banner esistente.
- `i18n/it.ts`: aggiungere `manualLockBanner`.

### 5.5 File da modificare

`web/panel/src/api/client.ts`, `api/panelHub.ts`, `state/AuthContext.tsx`, `state/useAuth.ts`, `features/auth/LoginScreen.tsx`, `features/stations/useStationsLive.ts`, `features/stations/StationsPage.tsx` (solo se cambia la firma usata), `features/cash/CashPage.tsx`, `features/catalog/CatalogPage.tsx`, `features/settings/SettingsPage.tsx`, `i18n/it.ts`; test in `api/apiClient.test.ts`, `features/auth/InactivityLock.test.tsx`, `features/auth/LoginScreen.test.tsx`, nuovo `features/background-refresh.test.tsx` (o test accanto a ciascuna pagina). Aggiornare i mock di `AuthContextValue` nei test esistenti solo se il tipo lo richiede.

## 6. Criteri di accettazione

1. `apiClient.get(path, { background: true })` e ogni richiesta fatta con `backgroundApiClient` inviano `X-Underdome-Background: 1`; le richieste normali non lo inviano; il token CSRF è condiviso tra le due viste. [SC-14]
2. `SessionClosed` e riconnessione nella scheda POSTAZIONI, `SessionClosed`/`StationChanged`/riconnessione nella scheda CASSA, `CatalogUpdated`/riconnessione nel CATALOGO e riconnessione nelle IMPOSTAZIONI fanno richieste con l'header di background; le azioni dell'operatore e il caricamento iniziale delle schede no. [SC-14, PN-01]
3. La connessione SignalR al pannello è creata con l'header di background nelle opzioni di `withUrl`. [SC-14]
4. Un `401` su una richiesta di background riporta al login con "Sessione scaduta". [SC-14]
5. Con attività locale (eventi `pointerdown`) e nessuna richiesta interattiva da almeno `touchIntervalMs`, il pannello chiama `GET /api/auth/me` senza header di background, al massimo una volta per intervallo; con richieste interattive recenti non lo chiama. [SC-14]
6. "Blocca" mostra la schermata di login con il banner del blocco manuale; il blocco per inattività mostra ancora "Sessione bloccata per inattività"; la scadenza lato server "Sessione scaduta…". [SC-14, NF-10]
7. Nessun colore letterale nuovo, testi solo in `it.ts`; `npm run lint`, `npm run build` e `npm test` verdi. [PN-16, NF-10]

## 7. Casi di test

| Criterio | Tipo | Input | Atteso |
| --- | --- | --- | --- |
| 1 | Vitest `apiClient.test.ts` (fetch finto) | `get('/api/x', { background: true })`; `get('/api/x')`; `backgroundApiClient.post(...)` dopo `setCsrfToken('t')` | Header presente/assente; POST di background con `X-CSRF-TOKEN: t` e header di background. Trait `SC-14` |
| 2 | Vitest + Testing Library (realtime finto che emette eventi; spy su `fetch`) | Per ogni scheda: emissione dell'evento o di `onReconnected`; poi un clic su un'azione | Richieste dopo l'evento con header; richiesta dell'azione senza. Trait `SC-14`, `PN-01` |
| 3 | Vitest (mock di `@microsoft/signalr`) | `createPanelHubConnection()` | `withUrl` chiamato con `{ headers: { 'X-Underdome-Background': '1' } }`. Trait `SC-14` |
| 4 | Vitest | Richiesta di background con risposta `401` | Ritorno al login, banner "Sessione scaduta". Trait `SC-14` |
| 5 | Vitest `InactivityLock.test.tsx` (`vi.useFakeTimers`, `inactivityMinutes: 15`) | Login; avanzamento 61 s; `pointerdown`; secondo `pointerdown` dopo 10 s; poi richiesta interattiva e `pointerdown` dopo 30 s | Una sola `GET /api/auth/me` senza header di background; nessuna chiamata nel terzo caso. Trait `SC-14` |
| 6 | Vitest `LoginScreen.test.tsx` / `AuthFlow.test.tsx` | `lock('manual')`; `lock('inactivity')`; `401` da API | Banner del blocco manuale; banner inattività; banner sessione scaduta. Trait `SC-14`, `NF-10` |
| 7 | `npm --prefix web run lint`, `build`, `test` (incluso `no-literal-colors.test.ts`) | – | Verdi. |

Casi obbligatori di `billing-rules`: non applicabili.

## 8. Vincoli e rischi

- **Dipendenza dal piano 029**: senza 029 la connessione e la riconnessione all'hub continuano a contare come attività; i test Vitest di questo piano passano comunque, ma la verifica end-to-end di I1 (collaudo) va fatta dopo 029.
- **Rinnovo sull'attività locale**: è una scelta di comportamento (Q58). Senza, la sessione scade sul server dopo `inactivityMinutes` senza chiamate al server, anche se l'operatore sta usando il pannello.
- **Collaudo sul tablet**: con `Panel.InactivityMinutes = 2` (impostazione di prova), lasciare il pannello aperto sulla scheda CASSA con FakeAgent che genera eventi: dopo 2 minuti senza tocchi il pannello torna al login; toccando la mappa ogni 30 s resta aperto.
- Nessun impatto su agente, shell o anticheat.

## 9. Fuori ambito

- Regole lato server (piano **029**).
- Durata massima assoluta della sessione.
- Pannello della postazione (`web/client-ui`).

## 10. Stato

`approvato` (2026-12-14). Risposte dell'utente alle domande del piano: Q58 = proposta consigliata (rinnovo leggero al primo tocco se il server non vede richieste da almeno 1 minuto); Q59 = proposta consigliata (banner "Pannello bloccato.").

`implementato` (2026-12-14, `frontend-engineer`). `npm run lint`, `npm run typecheck`, `npm run build` e `npm test` in `web/` verdi (panel: 41 file, 182 test).
- Nota 1: applicando la regola del par. 5.2 ("è di background ogni richiesta non causata da un gesto dell'operatore"), anche il caricamento del dettaglio del conto nella modale aperta automaticamente da `SessionClosed` (`BillModal`, `GET /api/sessions/{id}`) è di background; aperta dall'operatore resta interattiva. Per questo `StationsPage.tsx` passa a `BillModal` il nuovo prop `openedAutomatically`.
- Nota 2: il rinnovo su attività locale limita i tentativi anche in caso di errore di rete (non ritenta prima di `touchIntervalMs` dall'ultimo tentativo), per rispettare "al massimo una volta per intervallo".
- Nota 3: `resetSessionTracking()` è chiamato prima della richiesta di login (non dopo), così la risposta del login conta come richiesta interattiva; dopo il blocco e su 401 azzera il tracciamento.
- Nota 4: il test esistente "il click su Blocca…" in `InactivityLock.test.tsx` attendeva il banner di inattività (il difetto m6): aggiornato al banner del blocco manuale come richiesto dal criterio 6.
- File toccati (`web/panel/src/`): `api/client.ts`, `api/panelHub.ts`, `state/AuthContext.tsx`, `state/useAuth.ts`, `features/auth/LoginScreen.tsx`, `features/stations/useStationsLive.ts`, `features/stations/StationsPage.tsx`, `features/stations/BillModal.tsx`, `features/cash/CashPage.tsx`, `features/catalog/CatalogPage.tsx`, `features/settings/SettingsPage.tsx`, `i18n/it.ts`; test `api/apiClient.test.ts`, `api/panelHub.test.ts` (nuovo), `features/background-refresh.test.tsx` (nuovo), `features/auth/InactivityLock.test.tsx`, `features/auth/LoginScreen.test.tsx`.

`testato` (2026-12-14, qa-engineer) – esito: verificato. Le note 1–4 dell'implementatore sono coerenti con il par. 5.2 ("è di background ogni richiesta non causata da un gesto dell'operatore") e con i criteri 5 e 6; la nota 1 è coperta da un nuovo test.

| Criterio | Test | Esito |
| --- | --- | --- |
| 1 – header su `background: true` e `backgroundApiClient`; CSRF condiviso | `apiClient.test.ts` "richieste di background" (6 test, incluso refresh CSRF e retry) | passato |
| 2 – eventi e riconnessione di background, azioni e caricamento iniziale no | `background-refresh.test.tsx` (POSTAZIONI, CASSA, CATALOGO, IMPOSTAZIONI); **nuovo** `features/stations/BillModal.background.test.tsx` (modale aperta dall'operatore → interattiva; aperta da `SessionClosed` → caricamento di background, "Da pagare dopo" interattivo con CSRF) | passato |
| 3 – `withUrl` con header di background | `panelHub.test.ts` | passato |
| 4 – 401 di background → login "Sessione scaduta" | `apiClient.test.ts` "un 401 su una richiesta di background…", `InactivityLock.test.tsx` "un 401 su una richiesta di background riporta al login…" | passato |
| 5 – rinnovo su attività locale al massimo una volta per intervallo | `InactivityLock.test.tsx` "pointerdown dopo 61 s…", "le richieste di background non contano…", "un 401 sul rinnovo…", "un errore di rete sul rinnovo…" | passato |
| 6 – banner manuale / inattività / scaduta | `LoginScreen.test.tsx` "banner per motivo del blocco", `InactivityLock.test.tsx` "il click su Blocca…" | passato |
| 7 – nessun colore nuovo, testi in `it.ts`, lint/build/test verdi | `ci.ps1`: `npm run lint`, `typecheck`, build, Vitest panel 42 file / 184 test (incluso `no-literal-colors`) | passato |

Da collaudare a mano (dopo il piano 029, PC di sviluppo poi tablet), con `Panel.InactivityMinutes = 2`: pannello aperto sulla scheda CASSA con FakeAgent che genera eventi (`game`, `end`) → dopo 2 minuti senza tocchi torna al login con "Sessione bloccata per inattività"; toccando la mappa ogni 30 s resta aperto; "Blocca" mostra "Pannello bloccato."; negli strumenti del browser le richieste automatiche hanno `X-Underdome-Background: 1`.

**Stato finale: `chiuso` (2026-12-14).** Verificato da `qa-engineer` e approvato da `security-reviewer` (2026-12-14). Prova end-to-end di I1 sul tablet da eseguire con l'utente.

## Domande decise

| # | Domanda | Proposta consigliata | Alternative |
| --- | --- | --- | --- |
| Q58 | **Toccare il pannello senza fare richieste al server deve tenere viva la sessione?** Dopo la correzione, gli aggiornamenti automatici non prolungano più la sessione; quindi un operatore che guarda e scorre la mappa senza premere pulsanti che chiamano il server verrebbe scollegato dopo il tempo di inattività (15 minuti). | **Sì**: al primo tocco o tasto, se il server non ha visto richieste dell'operatore nell'ultimo minuto, il pannello manda una sola richiesta leggera di rinnovo. "Inattività" resta "nessuna interazione umana", come chiede SC-14. | **No**: la sessione si prolunga solo con le azioni che chiamano il server; più severo ma può scollegare Max mentre guarda la mappa. |
| Q59 | **Messaggio dopo "Blocca".** Oggi il blocco manuale mostra "Sessione bloccata per inattività" (era scritto così anche nel piano 023), il che è fuorviante. | Banner neutro **"Pannello bloccato."**, così chi prende il tablet sa che il blocco è stato voluto. | Nessun banner dopo il blocco manuale; oppure un testo diverso a scelta dell'utente. |
