# 075 – Pannello: motivo della pulizia fallita e degli avvisi dell'agente

## 1. Obiettivo

Far vedere al gestore **perché** una postazione è `Bloccata` e cosa segnala l'agente: il codice di errore che il server salva già negli avvisi (`detailsJson`) diventa un testo italiano sulla card della postazione e nell'elenco degli avvisi. Oggi il pannello mostra solo "Pulizia fallita · bloccata" e "Errore segnalato dall'agente".

## 2. Requisiti

- Milestone **M6**, casella 4 (la postazione non torna Pronta se la pulizia fallisce, **e il pannello lo segnala**).
- **SC-10**, **PN-05**, **PN-01**, **CV-02**, **D-22**, **NF-10**, **PN-15**, **PN-16**, **FE-01**.

## 3. Lato

**Server (interfaccia del pannello)**: `web/panel`. Nessuna modifica a server, agente o contratti.

## 4. Implementatore

**`frontend-engineer`**. Indipendente; i codici sono quelli fissati da 038, 040, 045, 054, 069, 070 e 071 (elenco in §5.2): se 069–071 cambiano un codice durante l'implementazione, si aggiorna solo la tabella delle risorse.

## 5. Progettazione

### 5.1 Lettura del codice (`features/stations/alertDetails.ts`, nuovo)

```ts
export function getAlertCode(alert: AlertView): string | null
```

`JSON.parse(alert.detailsJson)` in `try/catch`; prende `errorCode` (avvisi creati dall'evento `CleanupFailed`) oppure `code` (avvisi dell'agente); valido solo se stringa che rispetta `^[a-z0-9-]{1,64}$`, altrimenti `null`. Il campo `message` dell'agente **non** si mostra (testi solo dalle risorse, NF-10).

### 5.2 Testi (`i18n/it.ts`, nuova sezione `stations.alerts.reasons`)

| Codice | Testo (bozza, da rivedere con l'utente) |
| --- | --- |
| `cleanup-incomplete` | Pulizia incompleta: passi del profilo e dei launcher non configurati |
| `apps-still-running` | Alcune applicazioni del cliente non si sono chiuse |
| `step-timeout` | Un passo della pulizia non è terminato in tempo |
| `step-failed` | Un passo della pulizia non è riuscito |
| `profile-redirected` | Cartelle del cliente spostate fuori dal profilo: controllare la postazione |
| `logoff-failed` | Disconnessione del cliente non riuscita |
| `profile-delete-failed` | Profilo del cliente non eliminato |
| `profile-remnants` | Restano file del profilo del cliente |
| `launcher-clean-failed` | Pulizia dei file di un launcher non riuscita |
| `fresh-session-timeout` | Nuovo accesso automatico non avvenuto in tempo |
| `temporary-profile` | Windows ha usato un profilo temporaneo |
| `shell-crash-loop` | La shell si chiude di continuo |
| `shell-start-failed` | La shell non riesce a partire |
| `foreign-shell` | Chiusa una shell non avviata dall'agente (possibile manomissione) |
| `shell-adopted` | Shell ripresa dopo un riavvio dell'agente |
| `shell-unrestricted` | Protezione del processo della shell disattivata in configurazione |
| `pipe-client-rejected` | Rifiutato un programma che cercava di parlare con l'agente |
| `profile-unavailable` | Profilo del cliente non valido: shell e giochi non avviabili |
| `unsafe-cache-directory` | Cartella delle immagini non sicura: copertine disattivate |

Codice sconosciuto: testo generico del tipo di avviso seguito da "(codice: `<codice>`)". Nessun codice: solo il testo del tipo, come oggi.

### 5.3 Dove si mostra

- **Elenco degli avvisi** (`AlertsDrawer.tsx`): sotto la descrizione del tipo, una riga con il motivo (classe nuova `stations-alerts__reason`, solo token del design system).
- **Card della postazione** (`StationCard.tsx`, stato `Blocked`): il dettaglio diventa "Pulizia fallita · `<motivo>`" usando il più recente avviso `CleanupFailed` **non riconosciuto** di quella postazione (dalla lista avvisi già caricata da `useStationsLive`); senza avviso aperto resta il testo attuale. Testo troncato su una riga con il motivo completo in `title` e nella finestra delle azioni (`StationActionsModal`).
- Avvisi `CleanupFailed` doppi per lo stesso guasto (vedi Q119 nel 071): in elenco si mostrano come oggi; la card usa comunque il più recente.

### 5.4 File

- **Creare**: `features/stations/alertDetails.ts`, `alertDetails.test.ts`.
- **Modificare**: `features/stations/{AlertsDrawer,StationCard,StationActionsModal}.tsx`, CSS della pagina postazioni, `i18n/it.ts`; test esistenti `AlertsDrawer.test.tsx`, `StationsPage.test.tsx`, `StationActionsModal.test.tsx`.

## 6. Criteri di accettazione

1. `getAlertCode` legge `errorCode` o `code`, scarta JSON non valido, valori non stringa o fuori formato. [PN-05]
2. Ogni codice di §5.2 ha un testo nelle risorse; un codice sconosciuto mostra il testo generico con il codice. [NF-10, PN-05]
3. L'elenco degli avvisi mostra il motivo sotto il tipo. [PN-05, SC-10]
4. Una postazione `Bloccata` con un avviso `CleanupFailed` aperto mostra il motivo sulla card e nella finestra delle azioni; riconosciuto l'avviso, torna il testo generico. [SC-10, PN-01, D-22]
5. Il `message` dell'agente non compare mai nell'interfaccia. [NF-10]
6. Solo token del design system; target touch invariati (≥ 44 px). [PN-15, PN-16]

## 7. Casi di test

| Criterio | Tipo | Input | Atteso |
| --- | --- | --- | --- |
| 1 | Vitest `alertDetails.test.ts` | `{"errorCode":"profile-remnants"}`; `{"code":"foreign-shell"}`; `null`; `"{"`; `{"code":5}`; `{"code":"X Y"}`; codice di 65 caratteri | codice, codice, `null` ×5 |
| 2 | Vitest | ogni codice di §5.2; `nuovo-codice` | testo atteso; testo generico + "(codice: nuovo-codice)" |
| 3 | Vitest + Testing Library `AlertsDrawer.test.tsx` | avviso `CleanupFailed` con `errorCode` `profile-delete-failed` | riga "Profilo del cliente non eliminato" visibile |
| 4 | Vitest `StationsPage.test.tsx` | postazione `Blocked` con due avvisi `CleanupFailed` aperti (vecchio `step-timeout`, recente `profile-redirected`); poi riconoscimento del recente e del vecchio | card con "profile-redirected" tradotto; poi `step-timeout`; poi testo generico |
| 5 | Vitest | avviso con `message: "testo agente"` | testo assente dal DOM |
| 6 | Revisione qa + `npm run lint` | CSS | nessun colore letterale |

Casi `billing-rules`: non applicabili.

**Collaudo sul tablet** (guida §7): con il 071 sul pilota, provocare `profile-remnants` (§7.2 punto a del 071) → card "Pulizia fallita · Restano file del profilo del cliente"; riconoscere l'avviso, "Riprova pulizia" → `Pronta`.

## 8. Vincoli e rischi

- Il pannello si fida solo dei codici a elenco: `detailsJson` è dato del server ma con origine nell'agente, quindi nessun testo libero mostrato.
- Anticheat, privilegi, segreti: nessun impatto.
- Revisione **`security-reviewer`**: non necessaria (solo visualizzazione); a discrezione della sessione principale.

## 9. Fuori ambito

- Deduplica degli avvisi (071, Q119); stato dei comandi nel pannello (rilievo del 056, non in M6); schermate della postazione.

## 10. Domande aperte

Nessuna (i testi di §5.2 sono una bozza da far confermare all'utente insieme alle domande di M6).

## 11. Stato

`testato` (2026-12-30, `qa-engineer`). Verifica qa: criteri 1–5 coperti da test Vitest verdi, criterio 6 (solo token, troncamento su una riga) verificato sul CSS. Guida §7 scritta da qa (era un segnaposto); coerenza dei codici con l'agente verificata da `PanelReasonCodesTests`.

Prima: `implementato` (2026-12-30, `frontend-engineer`). Approvato il 2026-12-30 dall'utente; risposte nella sezione "Decisioni dell'utente" qui sotto.

Nota di implementazione:
- Nuovo `web/panel/src/features/stations/alertDetails.ts`: `getAlertCode`, `getAlertTypeDescription` (spostata da `AlertsDrawer.tsx`), `describeAlertCode`, `getAlertReason`, `getLatestCleanupFailedReason`. La ricerca nella tabella dei motivi usa solo proprietà proprie (un codice come `constructor` resta "sconosciuto").
- Testi in `i18n/it.ts`: `stations.alerts.reasons` (19 codici di §5.2, identici al testo approvato), `stations.alerts.unknownReason`, `stations.details.blockedCleanupReason`.
- `StationCard` e `StationActionsModal` ricevono la prop opzionale `blockedReason`, calcolata in `StationsPage` dalla lista avvisi di `useStationsLive`; nella finestra delle azioni il motivo compare in un riquadro (`stations-blocked-reason`) solo con stato `Blocked`.
- Codice sconosciuto: il testo è letterale come in §5.2, quindi nell'elenco degli avvisi la riga del motivo ripete il testo del tipo ("Pulizia fine sessione fallita (codice: x)") e sulla card diventa "Pulizia fallita · Pulizia fine sessione fallita (codice: x)". Si può ritoccare dopo il collaudo.
- Se il più recente avviso `CleanupFailed` aperto non ha un codice valido, la card mostra il testo generico anche se un avviso più vecchio ha un codice (lettura letterale di §5.3).
- Codici verificati contro 038, 040, 045, 054, 069, 070, 071 e `CommandErrorCodes.cs` (`step-failed`, `step-timeout`): nessuna incoerenza.

## Decisioni dell'utente (2026-12-30)

Testi di §5.2 approvati come bozza dall'utente insieme alle opzioni raccomandate di M6; si possono ritoccare dopo il collaudo.

**Stato finale: `chiuso` (2026-12-30).** M6 chiusa nello sviluppo: QA "verificato", revisione di sicurezza approvata (con riserve annotate). Collaudo sul PC pilota: `docs/guides/pilot-m6-lockdown.md`.
