# 013 – Ricezione degli eventi dell'agente e riconciliazione

## 1. Obiettivo

Implementare `ReportEvents` e `ReportAlert` dell'hub `/hubs/agent`: il server riceve gli eventi numerati dell'agente (anche quelli accodati durante una disconnessione), li applica in ordine una sola volta, li traduce in transizioni di stato ed eventi di sessione tramite i servizi dei piani 011 e 012, rifiuta quelli non validi con un motivo e conferma all'agente fino a dove ha salvato.

## 2. Requisiti

- Milestone: **M2**, caselle "Hub agenti…" e "Sessioni a eventi…".
- **TR-04** (eventi accodati e rimandati alla riconnessione, nessun duplicato), **NF-04** (crash del server o dell'agente non perdono minuti), **AG-02** e **AG-04** (lato server: segnalazioni di stato, esito della pulizia, problemi), **CV-01**, **CV-02**, **SC-10** (pulizia fallita → `Blocked` e avviso), **TR-06** (buco registrato e segnalato), **PN-05** (chiamata dello staff, pulizia fallita: avvisi salvati), **SC-13** (il server non si fida dei dati del client: valida fonte, sessione, orari).

## 3. Lato

**Server** (`src/Underdome.Server/Agents/Ingestion`, test in `tests/Underdome.Server.Tests`).

## 4. Implementatore

**`server-engineer`**. Dipende da **012** (e quindi da 010, 011).

## 5. Progettazione

### 5.1 `AgentHub.ReportEvents(EventBatch) → EventAck`

Delegato a `Agents/Ingestion/AgentEventIngestionService.cs` con la postazione presa dal claim del token.

Regole del lotto:
1. `Events.Count` ≤ `Agents:MaxEventsPerBatch` (200), altrimenti `HubException("batch-too-large")` senza applicare nulla.
2. Ordinamento per `Sequence`.
3. Per ogni evento, con `expected = Stations.LastAgentSequence + 1`:
   - `Sequence < expected` → **duplicato**: non si riapplica, conta come già confermato (non va in `Rejected`);
   - `Sequence > expected` → **buco nella numerazione**: ci si ferma; gli eventi da qui in poi non sono confermati e l'agente li rimanderà;
   - `Sequence == expected` → si valida e si applica (5.2) in **una transazione** che comprende anche `LastAgentSequence = Sequence`. Un evento valido ma rifiutato (stato non ammesso, sessione chiusa…) avanza comunque `LastAgentSequence` e finisce in `Rejected` con il motivo: l'agente lo toglie dalla coda e non lo rimanda all'infinito.
4. Risposta `EventAck(LastSequence = Stations.LastAgentSequence, Rejected)`.

Un evento con `EventId` già presente in `SessionEvents` (stesso evento con una sequenza diversa, per esempio dopo un ripristino del journal) è un duplicato: non si riapplica, `Rejected` con `Duplicate`.

### 5.2 Validazione e applicazione per tipo

Controlli comuni: `OccurredAt` non oltre `ora del server + Agents:MaxClockSkewSeconds` (120, Q24), altrimenti `ClockSkew` e un avviso `ClockSkew` per lotto; payload del tipo atteso, altrimenti `Malformed`; `SessionId` del payload uguale alla sessione aperta della postazione (o a una sessione chiusa della stessa postazione, vedi sotto), altrimenti `UnknownSession`.

| Tipo | Applicazione | Rifiuti specifici |
| --- | --- | --- |
| `StateChanged` (`StateChangedPayload`) | `IStationStateService.ApplyAsync(trigger corrispondente, Actor.Agent)`; se il trigger è `AgentStarted`/`AgentRestarted` e c'è una sessione aperta, nessun effetto sulla sessione (il buco arriva come `GapDetected`) | trigger fuori da `AgentStateTrigger` → `Malformed` (non deserializzabile); transizione non ammessa → `TransitionNotAllowed` |
| `AccessRequested` | `ISessionService.CreateAccessRequestAsync` | stato ≠ `Ready` o richiesta già in attesa → `TransitionNotAllowed` |
| `AccessCancelled` | `CancelAccessRequestAsync` | nessuna richiesta in attesa → `TransitionNotAllowed` |
| `FirstGameStarted`, `GameStarted` (`GamePayload`) | `RecordGameStartedAsync` con `eventId` = `EventId` dell'agente e `sequence` (è il server a decidere se è il primo, piano 012) | sessione non aperta → `UnknownSession`/`SessionClosed` |
| `GameStopped` | `RecordGameStoppedAsync` | come sopra |
| `CloseRequested` (`SessionRefPayload`) | `EndSessionAsync(Actor.Client, OccurredAt)` | sessione già chiusa → `SessionClosed` |
| `CleanupStarted` | solo `AuditEntry` `CleanupStarted` | — |
| `CleanupSucceeded` | trigger `CleanupSucceeded` | stato ≠ `Cleaning` → `TransitionNotAllowed` |
| `CleanupFailed` (`CleanupFailedPayload`) | trigger `CleanupFailed` → `Blocked`; avviso `CleanupFailed` con `ErrorCode` | come sopra |
| `GapDetected` (`GapPayload`) | `SessionEvent` `GapDetected` (`From`, `To`, `Source = Agent`); avviso `SessionGap` (TR-06: il gestore deciderà in M3) | `To < From` → `Malformed` |
| `MaintenanceCompleted` | trigger `MaintenanceCompleted` | stato ≠ `Maintenance` → `TransitionNotAllowed` |

Gli eventi di sessione salvati dall'agente hanno `SessionEvents.Id = EventId`, `Source = Agent`, `AgentSequence = Sequence`, `OccurredAt` dell'agente, `RecordedAt` del server.

**Eventi dopo una chiusura fatta offline** (§3): se la sessione indicata è chiusa, l'evento con `OccurredAt ≤ ClosedAt` si applica (es. un `FirstGameStarted` accodato) e il conto si ricalcola (`BillRecalculated`, piano 012); se il conto era già `Paid` si crea anche un avviso `EventAfterClose`. Con `OccurredAt > ClosedAt` l'evento si scarta (`SessionClosed`) con avviso `EventAfterClose`.

### 5.3 `AgentHub.ReportAlert(AgentAlert)`

`AlertId` idempotente (stesso id → ignorato, tenuto in `Alerts.DetailsJson` come `agentAlertId` con indice nel servizio); `Code` ≤ 64 caratteri `[A-Za-z0-9_.-]`, `Message` ≤ 500 caratteri senza caratteri di controllo (troncati e ripuliti), mai interpretati come HTML. Tipi: `StaffCall` → avviso `StaffCall`; `CleanupFailed` → avviso `CleanupFailed` (senza cambio di stato: lo stato cambia solo con l'evento); `AgentError` → avviso `AgentError`.

### 5.4 Riconciliazione al `Hello`

`HelloResponse.ServerLastSequence` (piano 010) dice all'agente fino a dove il server ha salvato: l'agente rimanda solo gli eventi successivi, anche se l'ultimo `Ack` era andato perso. Se `AgentHello.LastAckedSequence > Stations.LastAgentSequence` (database ripristinato da un backup) → `Warning` e avviso `AgentError` con codice `sequence-ahead`; il server accetta di nuovo da `LastAgentSequence + 1` (gli eventi già salvati si riconoscono per `EventId`).

## 6. Criteri di accettazione

1. Un lotto rimandato per intero dopo una riconnessione non crea duplicati e il conto non cambia. [TR-04]
2. Eventi fuori ordine nel lotto si applicano in ordine di sequenza; un buco nella numerazione ferma l'applicazione e l'`Ack` si ferma prima del buco. [TR-04]
3. Dopo un riavvio del server (nuova fabbrica, stesso database) la numerazione riparte da `LastAgentSequence` e gli eventi già salvati sono riconosciuti. [NF-04, TR-04]
4. Ogni evento rifiutato ha un motivo e avanza la conferma; nessun evento valido viene perso. [AG-04, TR-04]
5. Eventi con orario oltre la tolleranza sono rifiutati con `ClockSkew` e un avviso. [SC-13, TR-04]
6. L'agente non può far scattare trigger riservati a gestore o sistema, né scrivere su sessioni di altre postazioni. [SC-13, CV-01]
7. `CleanupFailed` porta in `Blocked` con avviso; `CleanupSucceeded` in `Ready`; dopo un `AgentRestarted` da `Cleaning` la pulizia si ripete prima di `Ready`. [SC-10, CV-02]
8. `GapDetected` viene salvato e segnalato; nel conto il buco non risolto si fattura. [TR-06]
9. Eventi tardivi dopo una chiusura offline: applicati se precedenti a `ClosedAt` (conto ricalcolato), scartati con avviso se successivi. [TR-04, NF-04]
10. `ReportAlert` crea avvisi `StaffCall`, `CleanupFailed`, `AgentError` una sola volta per `AlertId`, con testi ripuliti. [PN-05, AG-04]

## 7. Casi di test

Integrazione con `UnderdomeServerFactory` + `FakeAgent` (piano 010) + `FakeTimeProvider`. `T0` = 2026-12-12T15:00:00Z.

| Criterio | Tipo | Input | Atteso |
| --- | --- | --- | --- |
| 1 | xUnit `EventIngestionTests` | sessione aperta dal gestore; lotto 1–3 (`FirstGameStarted` T0, `GameStarted`, `GameStopped`); stesso lotto rimandato; chiusura a T0+60m | `Ack` 3 entrambe le volte; un solo `FirstGameStarted`; conto 300 (caso obbligatorio "eventi duplicati dopo riconnessione"). Trait `TR-04` |
| 2 | xUnit | lotto con sequenze [3, 1, 2]; poi lotto [4, 6] | applicati 1, 2, 3; `Ack` 3; poi `Ack` 4, 6 non applicato; rinvio [5, 6] → `Ack` 6. Trait `TR-04` |
| 3 | xUnit | lotto 1–2, fabbrica ricreata sullo stesso database, nuovo `Hello` | `ServerLastSequence` 2; rinvio di 1–2 senza duplicati. Trait `NF-04` |
| 4 | xUnit | `CleanupSucceeded` mentre la postazione è `Ready` | `Rejected` con `TransitionNotAllowed`; `Ack` avanzato. Trait `AG-04` |
| 5 | xUnit | evento con `OccurredAt` = ora + 121 s; altro con ora + 119 s | primo `ClockSkew` + avviso `ClockSkew`; secondo applicato. Trait `SC-13` |
| 6 | xUnit | `StateChanged` con payload JSON costruito a mano `"trigger": "AccessAccepted"`; `FirstGameStarted` con `SessionId` della postazione 2 inviato dalla 1 | `Malformed`; `UnknownSession`; nessun cambiamento alla postazione 2. Trait `SC-13` |
| 7 | xUnit | `Cleaning` + `CleanupFailed("profile-delete")`; poi (altra postazione) `Cleaning` + `StateChanged(AgentRestarted)` + `StateChanged(BootCompletedNoSession)` + `CleanupSucceeded` | `Blocked` + avviso `CleanupFailed`; `Booting` → `Cleaning` → `Ready`. Trait `SC-10`, `CV-02` |
| 8 | xUnit | sessione con primo gioco T0, `GapDetected` T0+20m→T0+40m, chiusura T0+60m | evento salvato, avviso `SessionGap`; conto 300, `UnresolvedGaps` 1. Trait `TR-06` |
| 9 | xUnit | sessione aperta a T0 con agente scollegato; chiusura dal gestore a T0+45m; agente si ricollega e manda `FirstGameStarted` T0+5m e `GameStopped` T0+50m | primo applicato, conto ricalcolato (40 min → 200) con `BillRecalculated`; secondo `SessionClosed` + avviso `EventAfterClose`. Trait `TR-04` |
| 10 | xUnit | `ReportAlert(StaffCall)` due volte con lo stesso `AlertId`; `Message` di 2 000 caratteri con `\u0000` | un solo avviso; messaggio di 500 caratteri senza caratteri di controllo. Trait `PN-05` |
| — | xUnit | lotto di 201 eventi | `HubException("batch-too-large")`, nulla applicato. Trait `SC-13` |

Casi obbligatori di `billing-rules`: "eventi duplicati dopo riconnessione" è il test 1; gli altri sono nei piani 005 e 012.

## 8. Vincoli e rischi

- **Il server non si fida dell'agente** (§4): riceve fatti, ricalcola stato e importo; l'agente dichiara solo i trigger di `AgentStateTrigger` e gli eventi del proprio elenco.
- **Primo gioco dichiarato dall'agente**: in M2 il server non può verificare che la voce sia un gioco (catalogo in M3), vedi Q29.
- **Transazione per evento**: un lotto di 200 eventi fa 200 transazioni brevi; accettabile con 11 postazioni. Non unire in una transazione sola: un errore a metà annullerebbe anche gli eventi buoni.
- **Avvisi ripetuti**: un agente difettoso può generare molti avvisi `ClockSkew`; uno per lotto limita il rumore.
- Nessun impatto su anticheat.

## 9. Fuori ambito

- Implementazione del journal e della coda lato agente (M4).
- `ReportInstalled` (M3/M4), risoluzione dei buchi e correzioni (M3).
- Notifiche al pannello degli avvisi (M3).

## 10. Stato

`implementato, in attesa di verifica security-reviewer` (approvato 2026-12-10; implementato e verificato da `qa-engineer` 2026-12-11; applicate le correzioni della revisione `security-reviewer` M2 2026-12-11). L'utente ha approvato in blocco tutte le proposte delle domande aperte (Q01–Q35), comprese le correzioni alla progettazione Q06 (`AgentRestarted`, D-26), Q28 (`BeginCleanup`, D-27) e Q26 (`Lock`, D-28).

Correzioni applicate da revisione `security-reviewer` (2026-12-11):
- **#1 (SC-13/TR-02/TR-04/PN-07/PN-08)**: blocco retrodatazione `OccurredAt < OpenedAt - skew` su tutti gli eventi di sessione (aperti e tardivi), controlli anti-retrodatazione su `CloseRequested` (rispetto all'ultimo evento di sessione, alla connessione continua `AgentConnection.ConnectedAt` e all'ultimo contatto noto prima di `Hello` `AgentConnection.PreviousLastSeenAt` per impedire il bypass tramite riconnessione o sostituzione Q23, preservando la chiusura offline), e validazione confini `GapDetected` in `[OpenedAt - skew, (ClosedAt|now) + skew]`.
- **#2 + #4a (SC-13/TR-03/TR-04/NF-04)**: migrazione EF Core `AddEnrollmentEpochAndAlertId` con `Stations.EnrollmentEpoch` (incrementato al re-enrollment), `SessionEvents.EnrollmentEpoch` nell'indice unico `(StationId, EnrollmentEpoch, AgentSequence)`, `Alerts.AgentAlertId` con indice unico filtrato `IX_Alerts_StationId_AgentAlertId`, e gestione difensiva SQLite constraint 19.
- **#3 (SC-13/D-26/CV-02)**: validazione autorevole lato server su `BootCompletedNoSession`, `BootCompletedSessionOpen`, `BootCompletedInGame` e `BootCompletedMaintenance` rispetto a sessione aperta, `FirstGameStarted` e comando `EnterMaintenance` attivo.
- **#4b (SC-13/NF-04/PN-05)**: deduplicazione atomica O(log N) su `IX_Alerts_StationId_AgentAlertId`, rate limit per postazione (`Agents:AlertRateLimit`, `HubException("rate-limited")`) e normalizzazione di `OccurredAt` fuori tolleranza (`rawOccurredAt` + `Warning` 1363).
- **#6 (SC-13/NF-04)**: `Hello` ammesso una sola volta per connessione (`malformed` al secondo invio) e deduplicazione avvisi aperti `sequence-ahead` identici.
- **#8 (CLAUDE.md regola 4)**: rimosso `double` (`.TotalSeconds`/`.TotalMilliseconds`) in `AgentEventIngestionService` e `AgentHub`, sostituito con aritmetica intera su `Ticks`.

**Verifica `qa-engineer` (2026-12-11): esito verificato.** Aggiunti 23 casi indipendenti in `tests/Underdome.Server.Tests/Agents/QaEventIngestionTests.cs` e `Persistence/QaMigrationUpgradeTests.cs`; confermati tutti i criteri 1–10, l'upgrade migrazione con backup `VACUUM INTO`, le prove negative sull'eseguibile Release (`EventId 1002`, `EXIT_CODE=3`) e la fix `PreviousLastSeenAt` (199/199 test `Agents` verdi).

**Revisione finale `security-reviewer` M2 (2026-12-11, Q02): esito approvato.** Confermati risolti tutti i rilievi (compreso `PreviousLastSeenAt` contro il bypass di `CloseRequested` via riconnessione/sostituzione Q23).

**Stato finale: `chiuso` (2026-12-11).** Verificato da `qa-engineer` e approvato da `security-reviewer`.

## Domande decise

| # | Domanda | Decisione (proposta approvata) |
| --- | --- | --- |
| Q29 | **Verifica che il "primo gioco" sia davvero un gioco (TR-03).** Il tempo deve partire solo per le voci `Kind = Game`, ma in M2 il catalogo non esiste ancora sul server. | In M2 il server accetta `FirstGameStarted` così come lo dichiara l'agente (con `CatalogItemId` e nome del processo salvati nell'evento). In M3, quando c'è il catalogo, il server verifica `Kind = Game` e altrimenti salva l'evento come `GameStarted` senza far partire il tempo; da aggiungere come criterio nel piano del catalogo. |
