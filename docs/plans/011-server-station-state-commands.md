# 011 – Stato delle postazioni e comandi verso gli agenti

## 1. Obiettivo

Rendere il server l'autorità sullo stato delle postazioni: ogni transizione passa da `StationStateMachine` (piano 006), viene salvata come `StationStateEvent` e registrata; e consegnare agli agenti i comandi di §4 in modo idempotente, con id, scadenza ed esito (`Pending → Delivered → Succeeded/Failed/Rejected/Expired`).

## 2. Requisiti

- Milestone: **M2**, casella "Hub agenti con autenticazione per postazione" (comandi sull'hub autenticato) e base di "Sessioni a eventi".
- **CV-01** (ogni cambio di stato è un evento salvato con orario e autore), **AG-03** (lato server: comandi a elenco chiuso), **NF-02** (consegna sulla connessione aperta), **NF-06** (registro di ogni comando), **SC-13** (un agente può rispondere solo ai propri comandi), **WL-05** (spegnimento e riavvio passano dall'agente), **D-22**.

## 3. Lato

**Server** (`src/Underdome.Server/Stations`, `src/Underdome.Server/Commands`, test in `tests/Underdome.Server.Tests`).

## 4. Implementatore

**`server-engineer`**. Dipende da **006** e **010**.

## 5. Progettazione

### 5.1 Servizio dello stato

`Stations/StationStateService.cs` (`IStationStateService`, scoped):

```csharp
Task<TransitionResult> ApplyAsync(Guid stationId, StationTrigger trigger, Actor actor,
                                  string? reason, CancellationToken ct);
```

- legge `Stations.CurrentState`, chiama `StationStateMachine.Apply(current, trigger, actor.Type)`;
- **riuscita**: nella stessa transazione aggiorna `CurrentState`, incrementa `StateVersion` (token di concorrenza), aggiunge `StationStateEvent` (`FromState`, `ToState`, `Trigger`, `OccurredAt` dal `TimeProvider`, `ActorType`, `ActorId`, `Reason`). Su `DbUpdateConcurrencyException` rilegge e riprova **una** volta; se fallisce ancora, restituisce l'errore;
- **rifiutata**: nessuna modifica allo stato; `Warning` strutturato e `AuditEntry` `StateTransitionRejected` (stato, trigger, fonte, errore);
- `Paused`/`Resumed` (stato invariato) producono comunque uno `StationStateEvent` con `FromState = ToState`? **No**: la pausa è un evento di sessione (piano 012), non un cambio di stato; il servizio per questi due trigger valida e basta, senza `StationStateEvent`.

Può essere chiamato dentro una transazione aperta dal chiamante (i piani 012 e 013 combinano stato, sessione e sequenza dell'agente in una sola transazione): metodo con `UnderdomeDbContext` condiviso nello scope e nessun `SaveChanges` se il chiamante ha già una transazione (`Database.CurrentTransaction != null`) — il chiamante salva.

### 5.2 Servizio dei comandi

`Commands/CommandService.cs` (`ICommandService`, scoped):

| Metodo | Comportamento |
| --- | --- |
| `IssueAsync(Guid stationId, CommandType type, CommandPayload? payload, Actor actor, CancellationToken ct) → IssueResult` | valida (5.3); crea `Command` `Pending` con `IssuedAt` = ora, `ExpiresAt` = ora + scadenza del tipo (5.4), `PayloadJson`; `AuditEntry` `CommandIssued`; se la postazione è `Online` lo invia subito (5.5) |
| `GetDeliverableAsync(Guid stationId) → IReadOnlyList<CommandEnvelope>` | comandi `Pending` o `Delivered` non scaduti, in ordine di `IssuedAt`; usato da `Hello` |
| `CompleteAsync(Guid stationId, CommandResultMessage result) → CompleteOutcome` | (5.6) |
| `ExpireDueAsync() → int` | `Pending`/`Delivered` con `ExpiresAt ≤ ora` → `Expired`, `CompletedAt`, `AuditEntry` `CommandExpired` |

`IssueResult`: `Issued(commandId)`, `Invalid(reason)`, `TransitionNotAllowed(state)`, `StationNotFound`. Mai eccezioni per i casi previsti.

### 5.3 Validazione dei comandi

| Tipo | Payload richiesto | Stati ammessi all'emissione | Effetto sullo stato |
| --- | --- | --- | --- |
| `Shutdown`, `Restart` | nessuno | quelli in cui `Shutdown` è ammesso (`Ready`, `Maintenance`, `Blocked`) | `Shutdown` → trigger `Shutdown` applicato **all'esito `Succeeded`**; `Restart` → nessun trigger (al ritorno l'agente dichiara `AgentRestarted`) |
| `EnterMaintenance` | nessuno | `Ready`, `Blocked`, `Off` (resta in attesa e la usa l'agente all'avvio, D-21) | trigger `EnterMaintenance` all'esito `Succeeded` (se lo stato è `Ready`/`Blocked`); da `Off` lo stato cambia con `BootCompletedMaintenance` dichiarato dall'agente |
| `RetryCleanup` | nessuno | `Blocked` | trigger `RetryCleanup` all'esito `Succeeded` |
| `ExitMaintenance` | nessuno | `Maintenance` | nessuno (l'agente dichiara `MaintenanceCompleted` con un evento, piano 013) |
| `ShowMessage` | `ShowMessagePayload`, testo 1–500 caratteri, senza caratteri di controllo | ogni stato tranne `Off` | nessuno |
| `CloseApp` | `CloseAppPayload` | `SessionOpen`, `InGame`, `Maintenance` | nessuno |
| `Lock` | nessuno | secondo Q26 | secondo Q26 |
| `GrantAccess`, `DenyAccess`, `OpenSession`, `EndSession`, `PauseSession`, `ResumeSession`, `BeginCleanup` | come in 010 | **solo** tramite il servizio di sessione (piano 012), che applica da sé i trigger; `IssueAsync` li accetta solo con il parametro interno `issuedBySessionService` | nessuno qui |

Il "chi può farlo" per gli operatori (ruoli `Admin`/`Operator`) arriva con il pannello in M3; qui `Actor` è registrato e basta.

### 5.4 Scadenze

`Commands:DefaultExpirySeconds` = 30, `Commands:ExpiryOverridesSeconds` = `{ "Shutdown": 600, "EnterMaintenance": 600, "Restart": 600, "BeginCleanup": 600 }` (§4: 30 s per gli interattivi, 10 minuti per spegnimento e manutenzione), `Commands:SweepIntervalSeconds` = 5. `Commands/CommandExpiryService.cs` (`BackgroundService`) chiama `ExpireDueAsync` a ogni intervallo.

### 5.5 Consegna

- `Commands/CommandDispatcher.cs`: `IHubContext<AgentHub, IAgentClient>`, `Clients.Group("station:<id>").ExecuteCommand(envelope)`; se l'invio termina senza eccezioni → `Delivered`. `Delivered` significa "inviato sulla connessione", non "eseguito": l'esito vero arriva con `CommandResult`.
- `Hello` (piano 010) ora riempie `PendingCommands` con `GetDeliverableAsync` e li marca `Delivered`. Ignora `LastExecutedCommandId` per il filtro (l'idempotenza è dell'agente, §4): un comando già eseguito ma senza esito ricevuto viene riproposto e l'agente risponde con lo stesso esito.
- Comandi a postazione offline: restano `Pending` fino alla scadenza (§3).

### 5.6 Esiti (`AgentHub.CommandResult`)

`CompleteAsync`:
- comando inesistente o di **un'altra postazione** → ignorato, `Warning` e `AuditEntry` `CommandResultForeign` (possibile abuso, SC-13);
- comando già in stato finale → ignorato (idempotente), nessun nuovo registro;
- `Outcome` → stato (`Succeeded`, `Failed`, `Rejected`, `Expired`), `CompletedAt`, `ErrorCode` (≤ 64 caratteri, `[A-Za-z0-9_.-]`, altrimenti sostituito da `invalid`), `AuditEntry` `CommandCompleted`;
- `Succeeded` → applica l'effetto di 5.3 con `Actor` = chi ha emesso il comando (l'operatore resta l'autore del cambio di stato, CV-01); se la transizione nel frattempo non è più ammessa, la rifiuta e la registra (5.1).

### 5.7 Lettura per i test e per M3

`Stations/StationQueries.cs`: `GetStationAsync(int number)` e `ListStationsAsync()` → `StationView` (numero, nome, stato, connettività da `StationPresenceTracker`, `LastSeenAt`), usati dai test e, in M3, da `GET /api/stations`.

## 6. Criteri di accettazione

1. Una transizione ammessa aggiorna stato e `StateVersion` e salva uno `StationStateEvent` con orario e autore; una rifiutata non cambia nulla ed è nel registro. [CV-01]
2. Due transizioni concorrenti sulla stessa postazione non si sovrascrivono: una vince, l'altra viene rivalutata sullo stato nuovo. [CV-01]
3. Un comando a postazione `Online` arriva al client finto in meno di 2 s (misura indicativa in `TestServer`; quella vera è in M7). [NF-02, AG-03]
4. Un comando a postazione offline resta `Pending`, viene consegnato nel `HelloResponse` della connessione successiva e, se scade prima, diventa `Expired`. [AG-03]
5. Un esito ripetuto non cambia nulla; un esito per un comando di un'altra postazione è ignorato e registrato. [SC-13, AG-03]
6. Validazione: payload mancante o non valido, stato non ammesso, comandi di sessione emessi fuori dal servizio di sessione → rifiutati senza creare il comando. [AG-03]
7. `Shutdown` porta la postazione in `Off` solo dopo l'esito `Succeeded`; `RetryCleanup` da `Blocked` porta in `Cleaning`. [WL-05, D-22]
8. Scadenze dei comandi da configurazione (30 s / 600 s). [NF-09]
9. Ogni emissione, esito e scadenza è in `AuditEntries`. [NF-06]

## 7. Casi di test

| Criterio | Tipo | Input | Atteso |
| --- | --- | --- | --- |
| 1 | xUnit `StationStateServiceTests` (`TestDatabase`) | `Off` + `AgentStarted` (Agent); `Ready` + `CleanupSucceeded` | `Booting` + evento con `ActorType = Agent`; rifiuto, stato invariato, `AuditEntry` `StateTransitionRejected`. Trait `CV-01` |
| 2 | xUnit | due contesti: entrambi leggono `Ready`; uno applica `SessionOpened`, l'altro `EnterMaintenance` | uno riesce; l'altro riprova su `SessionOpen` e viene rifiutato. Trait `CV-01` |
| 3 | xUnit `CommandDeliveryTests` (`FakeAgent`) | `ShowMessage("Ciao")` a postazione collegata | `ExecuteCommand` ricevuto entro 2 s; stato `Delivered`. Trait `NF-02`, `AG-03` |
| 4 | xUnit | comando emesso senza agente; poi `FakeAgent` si collega e manda `Hello`; secondo caso: `FakeTimeProvider` + 31 s prima del collegamento | presente in `PendingCommands`; nel secondo caso `Expired` e assente. Trait `AG-03` |
| 5 | xUnit | `CommandResult` due volte; `CommandResult` dalla postazione 2 per un comando della 1 | invariato; ignorato + `AuditEntry` `CommandResultForeign`. Trait `SC-13` |
| 6 | xUnit `[Theory]` | `ShowMessage` senza payload, con 501 caratteri, con `\u0007`; `CloseApp` in `Ready`; `Shutdown` in `InGame`; `EndSession` da `IssueAsync` pubblico | `Invalid` / `TransitionNotAllowed`, nessuna riga in `Commands`. Trait `AG-03` |
| 7 | xUnit | `Shutdown` in `Ready` → esito `Succeeded`; `RetryCleanup` in `Blocked` → `Succeeded` | `Off` con autore l'operatore; `Cleaning`. Trait `WL-05`, `D-22` |
| 8 | xUnit | configurazione con `DefaultExpirySeconds = 45` | `ExpiresAt - IssuedAt = 45 s`. Trait `NF-09` |
| 9 | xUnit | dopo i test 3–7 | `CommandIssued`, `CommandCompleted`, `CommandExpired` presenti. Trait `NF-06` |

Casi obbligatori di `billing-rules`: non applicabili.

## 8. Vincoli e rischi

- **Server autorità**: lo stato cambia solo tramite `StationStateService`; nessun altro codice scrive `CurrentState` (controllo in revisione: `Grep "CurrentState ="`).
- **Consegna "almeno una volta"**: un comando può arrivare due volte (invio diretto + `Hello`); l'agente lo deduplica per `CommandId` (§4, M4).
- **SignalR in `TestServer`**: tempi indicativi; NF-02 si misura in M7 sulla LAN vera.
- Nessun impatto su anticheat.

## 9. Fuori ambito

- Comandi di sessione e richieste di accesso (piano 012), eventi dell'agente (013), Wake-on-LAN (014).
- `POST /api/stations/{id}/commands` e comandi di gruppo `ShutdownIdle`/`MaintenanceIdle` (M3, sopra `ICommandService`).
- "Termina sessione e spegni" (D-20): orchestrazione nel pannello (M3).
- Notifica `CommandStatusChanged` al pannello (M3).

## 10. Stato

`implementato, in attesa di qa-engineer` (2026-12-10).

Note di implementazione (`server-engineer`):
- `Stations/StationStateService.cs` (`IStationStateService`) è l'unica classe applicativa che modifica `Stations.CurrentState` (oltre al seed iniziale `DatabaseSeeder.cs`); usa `StationTransitionResult` / `StationTransitionError` (`NotAllowed`, `SourceNotAllowed`, `StationNotFound`, `ConcurrencyConflict`) per gestire anche concorrenza persistente e postazione inesistente senza toccare `Underdome.Domain`, riprova una volta su `DbUpdateConcurrencyException` e partecipa a transazioni esterne (`_db.Database.CurrentTransaction != null`) senza chiamare `SaveChangesAsync`. `Paused`/`Resumed` validano senza scrivere `StationStateEvent`.
- `Stations/StationQueries.cs` (`IStationQueries`, `StationView`) combina DB e `StationPresenceTracker`.
- `Commands/CommandOptions.cs` + `CommandOptionsValidator.cs`: sezione `Commands` in `appsettings.json` (`30 s` default, `600 s` per `Shutdown`/`EnterMaintenance`/`Restart`/`BeginCleanup`, sweep `5 s`) validata con `ValidateOnStart()` dentro `HostRunner` (EventId 1002, codice 3).
- `Commands/CommandService.cs` (`ICommandService`), `CommandDispatcher.cs` (`ICommandDispatcher`), `CommandExpiryService.cs`, `CommandsLog.cs` (EventId 1200–1216), `StationsCommandsServiceCollectionExtensions.cs`: validazione completa §5.3 + Q26/D-28 (`Lock` in `Ready`/`AccessRequested`, con `AccessRejected` su `Succeeded` se ancora in `AccessRequested`), overload interno `issuedBySessionService` per il piano 012, serializzazione polimorfica esplicita di `CommandPayload`, aggiornamenti condizionali atomici (`Pending -> Delivered`, `Pending/Delivered -> esito finale / Expired`), sanitizzazione `ErrorCode` (`[A-Za-z0-9_.-]` ≤ 64 o `"invalid"`).
- Aggiunto `CommandStatus.Rejected` in `Persistence/Entities/Enums.cs` (salvato come testo, nessuna migrazione) e le nuove costanti in `AuditActions.cs`.
- Integrati `Hello` (`PendingCommands` + `Delivered`) e `CommandResult` in `Agents/AgentHub.cs`; aggiornato `QaAgentsTests.HubMethods_AfterHello_AllStubbedMethodsThrowNotImplemented` rimuovendo l'asserzione sullo stub di `CommandResult` e aggiunta la riga `Commands:*` in `docs/guides/server-install.md`.

**Verifica `qa-engineer` (2026-12-10): esito verificato.** Verificato vincolo §8 (`CurrentState =` solo in `StationStateService` e seed), tutti i criteri 1–9 e i casi limite (aggiunti 46 casi indipendenti in `tests/Underdome.Server.Tests/Stations/QaStationsTests.cs` e `Commands/QaCommandsTests.cs`; 99/99 test `Stations` + `Commands` verdi; prove eseguibili Release su `Commands:*` non valide → `EventId 1002`, `EXIT_CODE=3`). Nessun difetto riscontrato.

**Stato: `testato` (2026-12-10).** Resta la revisione unica di `security-reviewer` a fine M2 (Q02) e la misura LAN reale di `NF-02` in M7.

**Correzione revisione `security-reviewer` M2 (2026-12-11, #5):** in `CommandService`, `CommandType.Lock` in stato `AccessRequested` verifica ora che la fonte (`actor.Type`) sia ammessa per `AccessRejected` (`Operator`, rifiutando `Actor.System`) e, al completamento `Succeeded`, chiude nella stessa transazione la `AccessRequest` `Pending` come `Rejected` scrivendo `AuditActions.AccessRequestRejected` (`CommandDeliveryTests.Lock_InAccessRequested_RejectsPendingRequestAllowsImmediateNewRequestAndRefusesSystemActor`).

**Ri-verifica `qa-engineer` e revisione finale `security-reviewer` M2 (2026-12-11): esito verificato e approvato.**

**Stato finale: `chiuso` (2026-12-11).** Misura LAN reale di `NF-02` in M7 sul PC pilota.

## Domande decise

| # | Domanda | Decisione (proposta approvata) |
| --- | --- | --- |
| Q26 | **Cosa fa il comando "Blocca" (`Lock`, AG-03 e PN-03).** La macchina a stati non ha uno stato o una transizione per il blocco, e la specifica non dice se "blocca" chiude la sessione. | `Lock` = **riporta la postazione alla schermata di blocco senza clienti**: ammesso solo in `Ready` e `AccessRequested` (in quest'ultimo caso equivale a rifiutare la richiesta), nessun cambio di stato oltre a quello. Per una postazione con sessione si usa "Termina sessione". Alternativa: `Lock` durante una sessione = pausa + schermata di blocco (servirebbe uno stato o un attributo nuovo). |
