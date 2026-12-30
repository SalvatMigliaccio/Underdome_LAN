# 076 – Contratti e server: "Riprova pulizia" senza controllo dei reindirizzamenti (I-3, revisione M6)

## 1. Obiettivo

Permettere al gestore di ripetere la pulizia di una postazione `Bloccata` per `profile-redirected` saltando il passo `InspectProfileRedirections`, con conferma esplicita, flag validato dal server e voce di audit. È la parte contratti + server della correzione I-3 della revisione di sicurezza di M6.

## 2. Requisiti

- Milestone **M6**, caselle 3 e 4 (pulizia e Bloccata) e "Rilievi di sicurezza" (revisione dei piani 069–075, rilievo **I-3**).
- **SC-06**, **SC-10**, **D-22**, **AG-03**, **PN-05**, **NF-02**, **NF-06**, **Q118** (effetto cambiato dalla decisione dell'utente del 2026-12-30).

## 3. Lato

**Condiviso + server**: `src/Underdome.Contracts`, `src/Underdome.Server`, `tests/Underdome.Server.Tests`.

## 4. Implementatore

**`server-engineer`** (anche la modifica a `Underdome.Contracts`). Primo piano delle correzioni M6. Dipendono da questo: **078** (agente, legge il payload) e **081** (pannello, invia il payload).

Ordine delle correzioni M6: **076 → 077 → 078 → 081**; **079 → 080** (lockdown) indipendenti dagli altri, il 079 prima di AppLocker in Enforce.

## 5. Progettazione

### 5.1 Contratto (`Underdome.Contracts/Agents/Commands.cs`)

- Nuovo `public sealed record RetryCleanupPayload(bool SkipRedirectionCheck) : CommandPayload;` con `[JsonDerivedType(typeof(RetryCleanupPayload), "RetryCleanup")]`.
- `RetryCleanup` accetta payload `null` (comportamento di oggi, controllo attivo) oppure `RetryCleanupPayload`. Il server manda il payload **solo** quando `SkipRedirectionCheck = true`; con `false` invia `null` (compatibilità con un agente non ancora aggiornato, che rifiuterebbe un payload: rollout D-15).

### 5.2 Endpoint (`Panel/Endpoints/StationEndpoints.cs`)

`POST /api/stations/{id}/commands` con `type = "RetryCleanup"`: `TryBuildCommandPayload` accetta, oltre a nessun payload, un oggetto `{ "skipRedirectionCheck": true|false }` (booleano obbligatorio se l'oggetto c'è; altri campi ignorati come per gli altri payload; tipo non booleano → 400). `true` → `RetryCleanupPayload(true)`; `false` → `null`. Politica invariata (`OperatorPolicy`, il gestore).

### 5.3 Validazione (`Commands/CommandService.cs`)

- `ValidatePayload`: `RetryCleanup` ammette `null` o `RetryCleanupPayload { SkipRedirectionCheck: true }` (un `RetryCleanupPayload(false)` costruito da altro codice → invalido, così c'è una sola forma per "controllo attivo").
- Con `SkipRedirectionCheck = true`, in `IssueAsync`, oltre allo stato `Blocked` già richiesto: il più recente `Alert` di tipo `CleanupFailed` della postazione (riconosciuto o no) deve avere `errorCode = "profile-redirected"` nel `DetailsJson`. Altrimenti `IssueOutcome.Invalid` con motivo `skip-not-applicable` → l'endpoint risponde 409 `{ error, code: "skip_not_applicable" }` (aggiungere il caso nello `switch` dell'endpoint; serve distinguere il motivo, per esempio con un nuovo valore `IssueOutcome.PreconditionFailed`).
- Nessuna migrazione: il payload si salva nel comando come gli altri payload.

### 5.4 Audit

- `CommandIssued`: nei dettagli anche `skipRedirectionCheck: true` quando presente.
- Nuova azione `AuditActions.RetryCleanupRedirectionCheckSkipped` (stessa transazione del comando): attore = gestore, `TargetType = "Station"`, dettagli `{ stationId, stationNumber, commandId, lastCleanupFailedAlertId }`. Nessun dato del cliente.

### 5.5 Correlazione (050, 056, 074)

Invariata: un `RetryCleanup` con payload si collega ai `CleanupStarted` come oggi (`RetryCleanupCorrelation` non guarda il payload). Test di non regressione.

### 5.6 File

- **Modificare**: `src/Underdome.Contracts/Agents/Commands.cs`, `src/Underdome.Server/{Panel/Endpoints/StationEndpoints.cs,Commands/CommandService.cs,Persistence/AuditActions.cs}`, `src/Underdome.Server/README.md` (riga sul payload).
- **Test**: `CommandServiceTests` (o la classe dei comandi esistente), `StationEndpointsTests`, test di serializzazione dei contratti (`CommandPayload` polimorfico), `RetryCleanupReconciliationTests` (non regressione).

## 6. Criteri di accettazione

1. `RetryCleanupPayload` si serializza e deserializza con `kind = "RetryCleanup"`; un `kind` sconosciuto resta errore. [AG-03]
2. Senza payload o con `skipRedirectionCheck: false` il comando emesso ha payload `null` (come oggi). [D-22, NF-02]
3. Con `skipRedirectionCheck: true` il comando si emette solo da `Blocked` e solo se l'ultimo avviso `CleanupFailed` della postazione ha `errorCode = profile-redirected`; altrimenti 409 `skip_not_applicable` (o `state_not_allowed` se non è `Blocked`). [SC-06, SC-10]
4. Payload non valido (campo non booleano, `RetryCleanupPayload(false)` da codice) → 400 / `Invalid`. [AG-03]
5. Ogni emissione con salto scrive `CommandIssued` con `skipRedirectionCheck: true` e `RetryCleanupRedirectionCheckSkipped` con il gestore come attore. [NF-06, SC-10]
6. Correlazione `RetryCleanup` ↔ `CleanupStarted` invariata (test 050, 056, 074 verdi). [D-22, CV-02]
7. Suite verde, build senza warning.

## 7. Casi di test

Tutti xUnit con `[Trait("Req", …)]`, DB in memoria come nei test esistenti.

| Criterio | Input | Atteso |
| --- | --- | --- |
| 1 | serializzazione di `CommandEnvelope` con `RetryCleanupPayload(true)`; JSON con `kind = "Boh"` | round-trip uguale, `"kind":"RetryCleanup"`; `JsonException`. Trait `AG-03` |
| 2 | POST `RetryCleanup` senza payload; con `{ "skipRedirectionCheck": false }` (postazione `Blocked`) | 202, `Payload` del comando salvato `null` in entrambi. Trait `D-22` |
| 3 | `Blocked` + ultimo `CleanupFailed` con `profile-redirected` (riconosciuto); `Blocked` + ultimo con `profile-remnants` e uno più vecchio con `profile-redirected`; `Blocked` senza avvisi; `Ready` | 202 con `RetryCleanupPayload(true)`; 409 `skip_not_applicable` ×2; 409 `state_not_allowed`. Trait `SC-06` |
| 4 | `{ "skipRedirectionCheck": "yes" }`; `IssueAsync` con `RetryCleanupPayload(false)` | 400; `Invalid`. Trait `AG-03` |
| 5 | caso 202 del criterio 3 | due voci di audit nella stessa transazione, attore = gestore, `lastCleanupFailedAlertId` valorizzato. Trait `NF-06` |
| 6 | `RetryCleanupReconciliationTests` esistenti + un caso con payload `true` seguito da `CleanupStarted`/`CleanupSucceeded` | `Ready`, comando `Succeeded`. Trait `D-22` |
| 7 | `./scripts/test.ps1` | verde |

Casi `billing-rules`: non applicabili.

**Collaudo sul PC pilota**: con il 078 e il 081 (guida §6.3 del 078).

## 8. Vincoli e rischi

- **Sicurezza**: il salto lascia sul disco i file che il cliente ha scritto fuori dal profilo (SC-06): per questo è limitato al caso `profile-redirected`, richiede conferma nel pannello (081) e lascia traccia nell'audit. L'agente salta solo il passo 2: guardia del SID, logout ed eliminazione del profilo restano.
- **Compatibilità**: payload solo con `true`; agenti vecchi ricevono sempre `null`.
- Nessuna nuova opzione (NF-09 invariato); niente segreti né dati del cliente nell'audit.
- Revisione **`security-reviewer`**: sì (comandi verso l'agente, autorizzazione del gestore).

## 9. Fuori ambito

- Agente (078), pannello (081). Limitare il salto agli amministratori (non richiesto: lo usa il gestore).

## 10. Domande aperte

Nessuna.

## 11. Stato

`testato` (2026-12-30, `qa-engineer`). Verifica qa: criteri 1–6 coperti dai test xUnit esistenti (RetryCleanupSkipRedirectionCheckTests, PanelRetryCleanupSkipApiTests, ContractsSerializationTests, RetryCleanupReconciliationTests) più QaRetryCleanupSkipTests: consegna via SignalR all'agente finto (payload RetryCleanupPayload(true) con salto, null senza), precondizione con dettagli dell'ultimo avviso non leggibili (fallisce chiusa), comando e due voci di audit atomici nella transazione del chiamante. Criterio 7: CI verde, build senza warning.

Prima: `implementato` (2026-12-30, `server-engineer`; approvato il 2026-12-30, decisioni dell'utente sotto).

Nota di implementazione:
- Contratto: `RetryCleanupPayload(bool SkipRedirectionCheck)` con discriminatore `RetryCleanup` in `src/Underdome.Contracts/Agents/Commands.cs`.
- Server: `IssueOutcome.PreconditionFailed` + `CommandService.SkipNotApplicableReason` (`skip-not-applicable`); `ValidatePayload` ammette per `RetryCleanup` solo `null` o `RetryCleanupPayload(true)`; la precondizione (ultimo `Alert` `CleanupFailed` della postazione, ordinato per `CreatedAt` e poi `Id`, con `errorCode = profile-redirected` nel `DetailsJson`) si controlla dopo la regola di stato, quindi da uno stato diverso da `Blocked` la risposta resta `state_not_allowed`. Audit `CommandIssued` con `skipRedirectionCheck: true` e `RetryCleanupRedirectionCheckSkipped` nella stessa unita' di lavoro (stesso `SaveChanges` o transazione del chiamante). L'endpoint traduce `PreconditionFailed` in 409 `skip_not_applicable`; `{ "skipRedirectionCheck": false }` produce payload `null`; campo mancante, `null`, non booleano o payload non oggetto -> 400.
- Test: `tests/Underdome.Server.Tests/Commands/RetryCleanupSkipRedirectionCheckTests.cs`, `tests/Underdome.Server.Tests/Panel/PanelRetryCleanupSkipApiTests.cs`, un caso nuovo in `RetryCleanupReconciliationTests` e in `ContractsSerializationTests` (`RetryCleanupPayload` anche nell'elenco dei payload coperti). `CommandValidationTests.CreateCommandService` diventa `internal` per riusarlo.
- Scostamento minore: non esiste una classe `StationEndpointsTests`; i test dell'endpoint stanno nel nuovo file `PanelRetryCleanupSkipApiTests` accanto a `PanelCommandsApiTests`.

## Decisioni dell'utente (2026-12-30)

- I-3: il controllo dei reindirizzamenti si restringe alle variabili ricavate dal profilo e alle cartelle di sistema (078); in più il gestore dal pannello può fare "Riprova pulizia" saltando il controllo, con conferma esplicita (flag validato nel comando `RetryCleanup`: contratti + server + agente + pannello; audit lato server). Decisione "controllo mirato + uscita".
- Correggere I-1..I-5 subito, in M6.

**Stato finale: `chiuso` (2026-12-30).** M6 chiusa nello sviluppo: QA "verificato", revisione di sicurezza approvata (con riserve annotate). Collaudo sul PC pilota: `docs/guides/pilot-m6-lockdown.md`.
