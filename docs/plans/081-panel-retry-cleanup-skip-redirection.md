# 081 – Pannello: "Riprova senza controllo cartelle" con conferma (I-3) e motivi nuovi della revisione M6

## 1. Obiettivo

Dare al gestore, per una postazione `Bloccata` per cartelle spostate fuori dal profilo (`profile-redirected`), un'azione "Riprova senza controllo cartelle" con conferma esplicita, e aggiungere i testi dei codici introdotti dalle correzioni di M6 (`client-account-rejected`, `shell-default-dacl-unrestricted`).

## 2. Requisiti

- Milestone **M6**, casella 4 (Bloccata e pannello) e "Rilievi di sicurezza" (revisione dei piani 069–075: **I-3**, parte pannello; testi per **I-1**, **I-2**).
- **PN-05**, **PN-01**, **SC-10**, **SC-06**, **D-22**, **NF-10**, **PN-15**, **PN-16**.

## 3. Lato

**Server (interfaccia del pannello)**: `web/panel`. Nessuna modifica a server, agente o contratti.

## 4. Implementatore

**`frontend-engineer`**. Dopo **076** (forma del payload e risposta 409 `skip_not_applicable`), **077** e **078** (codici nuovi). Ultimo delle correzioni M6 lato codice applicativo: `PanelReasonCodesTests` torna verde con questo piano.

## 5. Progettazione

### 5.1 Codice dell'ultimo avviso di pulizia (`features/stations/alertDetails.ts`)

Nuova `getLatestCleanupFailedCode(alerts, stationId): string | null`: codice (con `getAlertCode` del 075) del più recente avviso `CleanupFailed` della postazione, **riconosciuto o no** (stessa regola del server, 076 §5.3). `getLatestCleanupFailedReason` del 075 resta invariata (solo avvisi aperti).

### 5.2 Azione nella finestra delle azioni (`StationActionsModal.tsx`)

- Nuovo pulsante "Riprova senza controllo cartelle", sezione dei controlli, accanto a "Riprova pulizia", `variant="danger"`, visibile solo se `isOnline`, stato `Blocked` e `getLatestCleanupFailedCode(...) === 'profile-redirected'` (nuova prop `lastCleanupFailedCode: string | null`, calcolata in `StationsPage` dalla lista avvisi di `useStationsLive`).
- Il clic non invia nulla: apre il riquadro di conferma esistente (`confirmation`, nuovo valore `'retryCleanupSkip'`) con titolo, testo che spiega la conseguenza e pulsante di conferma `danger`. Solo la conferma chiama la nuova callback `onRetryCleanupSkipRedirection(station)`.
- "Riprova pulizia" normale invariato (nessuna conferma, nessun payload). Azione rapida sulla card (`StationsPage`, riga del `RetryCleanup`) invariata: il salto si fa solo dalla finestra delle azioni.

### 5.3 Chiamata (`stationsApi.ts`, `StationsPage.tsx`)

- `retryCleanupSkippingRedirectionCheck(stationId)` → `issueStationCommand(stationId, { type: 'RetryCleanup', payload: { skipRedirectionCheck: true } })`; tipo di `SingleCommandRequest` esteso di conseguenza (`types.ts`).
- In `StationsPage` un gestore come `handleSingleCommand` (occupato, chiusura della finestra, `showInfo` con testo dedicato). Errore `ApiError` con `code === 'skip_not_applicable'`: messaggio dalle risorse (non quello del server) nella finestra; altri errori come oggi.

### 5.4 Testi (`i18n/it.ts`, NF-10; bozza da confermare con l'utente, ritoccabile dopo il collaudo)

| Chiave | Testo |
| --- | --- |
| `stations.actionsModal.retryCleanupSkip` | Riprova senza controllo cartelle |
| `stations.actionsModal.confirmRetryCleanupSkipTitle` | Ripetere la pulizia senza controllare le cartelle? |
| `stations.actionsModal.confirmRetryCleanupSkipBody(num)` | Postazione {num}: il cliente ha spostato cartelle o variabili fuori dal profilo. La pulizia eliminerà il profilo, ma i file scritti in quelle cartelle resteranno sul disco: controllali e cancellali a mano. L'operazione viene registrata. |
| `stations.actionsModal.confirmRetryCleanupSkipSubmit` | Riprova senza controllo |
| `stations.actionsModal.retryCleanupSkipSent(num)` | Pulizia senza controllo cartelle inviata alla postazione {num} |
| `stations.actionsModal.retryCleanupSkipNotApplicable` | Il salto del controllo vale solo se l'ultima pulizia è fallita per cartelle spostate. |
| `stations.alerts.reasons['client-account-rejected']` | Utente cliente non valido (amministratore o fuori dal gruppo dei clienti): pulizia non eseguita |
| `stations.alerts.reasons['shell-default-dacl-unrestricted']` | Protezione dei thread della shell disattivata in configurazione |

### 5.5 File

- **Modificare**: `features/stations/{alertDetails.ts,StationActionsModal.tsx,StationsPage.tsx,stationsApi.ts}`, `api/types.ts`, `i18n/it.ts`; test `alertDetails.test.ts`, `StationActionsModal.test.tsx`, `StationsPage.test.tsx`, `stationsApi` (se esiste il test).
- Nessun CSS nuovo previsto (riquadro di conferma e pulsanti esistenti); se serve, solo token del design system.

## 6. Criteri di accettazione

1. `getLatestCleanupFailedCode` restituisce il codice del più recente `CleanupFailed` della postazione, anche se riconosciuto; `null` senza avvisi o con codice non valido. [PN-05]
2. Il pulsante compare solo con postazione in linea, `Blocked` e ultimo codice `profile-redirected`. [SC-06, D-22]
3. Il comando parte solo dopo la conferma, con payload `{ skipRedirectionCheck: true }`; annullando non parte nulla; "Riprova pulizia" normale resta senza payload. [SC-10, D-22]
4. Risposta 409 `skip_not_applicable` → messaggio dalle risorse nella finestra. [NF-10]
5. I due codici nuovi hanno un testo; `PanelReasonCodesTests` (xUnit) verde. [NF-10, PN-05]
6. Solo token del design system; target touch ≥ 44 px. [PN-15, PN-16]

## 7. Casi di test

| Criterio | Tipo | Input | Atteso |
| --- | --- | --- | --- |
| 1 | Vitest `alertDetails.test.ts` | avvisi: vecchio `profile-redirected` aperto e recente `profile-remnants` riconosciuto; solo recente `profile-redirected` riconosciuto; nessuno; altra postazione | `profile-remnants`; `profile-redirected`; `null`; `null` |
| 2 | Vitest + Testing Library `StationActionsModal.test.tsx` | `Blocked` + `profile-redirected`; `Blocked` + `profile-remnants`; `Ready` + `profile-redirected`; fuori linea | pulsante presente; assente ×3 |
| 3 | stessa | clic sul pulsante; poi "Annulla"; poi clic e conferma | riquadro di conferma visibile, nessuna callback; nessuna callback; `onRetryCleanupSkipRedirection` chiamata una volta |
| 3 | Vitest `StationsPage.test.tsx` (API finta) | conferma del salto; "Riprova pulizia" normale | `issueStationCommand` con `{ type: 'RetryCleanup', payload: { skipRedirectionCheck: true } }`; con `{ type: 'RetryCleanup' }` senza payload |
| 4 | stessa | API che lancia `ApiError` con `code: 'skip_not_applicable'` | testo `retryCleanupSkipNotApplicable` nella finestra |
| 5 | Vitest (tabella dei motivi) + xUnit `PanelReasonCodesTests` | `client-account-rejected`, `shell-default-dacl-unrestricted` | testi di §5.4; test xUnit verde |
| 6 | `npm run lint` + revisione qa | CSS e componenti | nessun colore letterale |

Casi `billing-rules`: non applicabili.

**Collaudo sul tablet** (guida §7, con 076 e 078 sul pilota): provocare `profile-redirected` (078 §7.2 punto 2) → pulsante visibile nella finestra delle azioni → conferma → `Pronta`; voce `RetryCleanupRedirectionCheckSkipped` nel registro attività (se visibile nel pannello) o nel database.

## 8. Vincoli e rischi

- Il pannello mostra il pulsante in base agli avvisi caricati; l'autorità è il server (076), che ricontrolla la condizione. Il pannello non mostra mai testo libero dell'agente (075).
- Azione pericolosa per SC-06: conferma obbligatoria, `variant="danger"`, testo che dice cosa resta sul disco.
- Anticheat, privilegi, segreti: nessun impatto.
- Revisione **`security-reviewer`**: insieme al 076 (stessa funzione), a discrezione della sessione principale.

## 9. Fuori ambito

- Server e agente (076, 078); registro attività dedicato nel pannello.

## 10. Domande aperte

Nessuna (testi di §5.4 in bozza, da far confermare all'utente come per il 075).

## 11. Stato

`testato` (2026-12-30, `qa-engineer`). Verifica qa: criteri 1–5 coperti dai test Vitest esistenti e da PanelReasonCodesTests (verde); criterio 6 verificato sul codice (Button variant danger esistente, nessun CSS nuovo). Limite noto (solo avvisi aperti nel pannello) valutato: fallisce chiuso, il server resta l'autorità; riportato alla sessione principale.

Prima: `implementato` (2026-12-30, `frontend-engineer`; approvato il 2026-12-30, decisioni dell'utente sotto).

**Nota di implementazione.**
- `alertDetails.ts`: `getLatestCleanupFailedCode` (CleanupFailed più recente della postazione, riconosciuto o no; codice validato con `getAlertCode`).
- `StationActionsModal.tsx`: prop `lastCleanupFailedCode` e callback `onRetryCleanupSkipRedirection`; pulsante `danger` "Riprova senza controllo cartelle" accanto a "Riprova pulizia", visibile solo in linea + `Blocked` + `profile-redirected`; apre il riquadro di conferma esistente (`'retryCleanupSkip'`), solo la conferma chiama la callback. Testi della conferma raccolti in un'unica funzione locale (nessun cambio per le altre conferme).
- `stationsApi.ts`: `retryCleanupSkippingRedirectionCheck`; `types.ts`: `RetryCleanupCommandPayload { skipRedirectionCheck: true }` nell'unione `SingleCommandPayload` (senza `kind`, come richiede l'endpoint del 076).
- `StationsPage.tsx`: `handleRetryCleanupSkipRedirection` (occupato, chiusura, `showInfo` dedicato); `ApiError` `skip_not_applicable` → testo delle risorse nella finestra, senza toast d'errore.
- `i18n/it.ts`: testi di §5.4 e i due motivi nuovi.
- Test: `alertDetails.test.ts` (criteri 1, 5; tabella dei motivi estesa), `StationActionsModal.test.tsx` (criteri 2, 3), `StationsPage.test.tsx` (criteri 3, 4). `PanelReasonCodesTests` verde.
- Scostamento: la callback è opzionale nella firma (senza callback il pulsante non compare), per non toccare i test esistenti che montano la finestra senza la nuova prop; `StationsPage` la passa sempre.
- Limite noto (non modificato, il piano dice di usare la lista di `useStationsLive`): quella lista contiene solo avvisi **aperti** (`/api/alerts?open=true`, e `AlertAcknowledged` li rimuove). Se il gestore riconosce l'avviso `profile-redirected`, il pulsante sparisce anche se il server accetterebbe il salto; se riconosce un avviso più recente con altro codice e resta aperto un `profile-redirected` più vecchio, il pulsante compare e il server risponde 409 (`retryCleanupSkipNotApplicable`). Il server resta l'autorità; per allinearsi del tutto servirebbe l'ultimo codice per postazione dal server (fuori ambito).

## Decisioni dell'utente (2026-12-30)

- I-3 ("controllo mirato + uscita"): il gestore dal pannello può fare "Riprova pulizia" saltando il controllo dei reindirizzamenti, con conferma esplicita; flag validato nel comando `RetryCleanup` (contratti + server + agente + pannello) con audit lato server.
- Correggere subito, in M6.

**Stato finale: `chiuso` (2026-12-30).** M6 chiusa nello sviluppo: QA "verificato", revisione di sicurezza approvata (con riserve annotate). Collaudo sul PC pilota: `docs/guides/pilot-m6-lockdown.md`.
