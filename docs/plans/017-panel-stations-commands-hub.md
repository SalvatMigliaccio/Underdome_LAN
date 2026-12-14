# 017 – API REST postazioni/comandi/richieste/avvisi, hub `/hubs/panel` e avviso orario

## 1. Obiettivo

Esporre le API REST autenticate per la mappa delle postazioni, le richieste di accesso, i comandi singoli e di gruppo (incluso D-20 "Termina sessione e spegni"), gli avvisi (con il nuovo monitor `SessionHourlyMonitor` per l'avviso ogni ora di sessione) e la gestione registrazione/revoca agenti (solo `Admin`), e attivare l'hub SignalR `/hubs/panel` per spingere tutti gli aggiornamenti in tempo reale al pannello.

## 2. Requisiti

- Milestone: **M3 – Pannello MVP**, casella 2 ("Mappa postazioni in tempo reale (PN-01), richieste di accesso con suono (PN-02), comandi singoli e di gruppo (PN-03, PN-04)").
- **PN-01** (griglia postazioni con stato, tempo, importo, gioco in corso), **PN-02** (richieste di accesso in tempo reale, accetta/rifiuta), **PN-03** (comandi per postazione), **PN-04** (comandi di gruppo), **PN-05** (avvisi: ogni ora, staff, offline, pulizia fallita, WakeFailed, buchi, backup), **WL-02** / **WL-03** (WoL singolo/tutte e stato `WakingUp`), **SC-13** (codice registrazione e revoca token da pannello Admin), **D-20** ("Termina sessione e spegni"), **D-22** (uscita da `Blocked`), **D-28** (`Lock`), **NF-02** (reattività), **NF-06** (audit con `Operator`).

## 3. Lato

**Server** (`src/Underdome.Server/Panel`, `src/Underdome.Server/Stations`, `src/Underdome.Server/Sessions`, `src/Underdome.Server/Commands`, `src/Underdome.Server/Agents`, `src/Underdome.Server/Wake`, test in `tests/Underdome.Server.Tests`).

## 4. Implementatore

**`server-engineer`**. Dipende da **016** (autenticazione cookie, policy `PanelOperatorPolicy` / `PanelAdminPolicy`, filtro CSRF). Rientra nella revisione `security-reviewer` a fine M3 (Q37).

## 5. Progettazione

### 5.1 Hub `/hubs/panel` e interfaccia `IPanelClient` / `IPanelNotifier`

- File `Panel/Hubs/IPanelClient.cs` e `Panel/Hubs/PanelHub.cs`:
  - `[Authorize(AuthenticationSchemes = PanelAuthentication.Scheme, Policy = PanelAuthentication.OperatorPolicy)]`.
  - Solo notifiche server → pannello (nessun metodo mutativo sull'hub: tutti i comandi passano da REST + CSRF, `docs/04-progettazione-tecnica.md` §6).
  - `EnableDetailedErrors = false`, trasports WebSockets + ServerSentEvents (per compatibilità proxy/browser tablet, sempre HTTPS con cookie).
  - Metodi server → client su `IPanelClient`:
    - `StationChanged(PanelStationView station)`
    - `AccessRequestCreated(AccessRequestView request)`
    - `AccessRequestResolved(AccessRequestResolutionView resolution)`
    - `SessionClosed(BillView bill)`
    - `AlertRaised(AlertView alert)`
    - `AlertAcknowledged(Guid alertId, Guid acknowledgedBy, DateTimeOffset acknowledgedAt)`
    - `CommandStatusChanged(CommandStatusView command)`
    - `CatalogUpdated(long catalogVersion)` (usato da piano 019)
  - `Panel/Hubs/IPanelNotifier.cs` + `PanelNotifier.cs`: servizio iniettato nei servizi di dominio server (con implementazione `NoOpPanelNotifier` di default nei test unitari isolati che non registrano il pannello). Gli errori di invio SignalR sono loggati (`Warning`) e non fanno mai fallire la transazione di database.
  - Rivalidazione connessioni `/hubs/panel`: `PanelConnectionRevalidator` (analogo ad `AgentConnectionRevalidator`) chiude le connessioni hub il cui operatore è stato disabilitato o ha ruotato `SecurityStamp` o la cui sessione è scaduta.

### 5.2 Vista arricchita `PanelStationView` (`Stations/PanelStationQueries.cs`)

Per soddisfare `PN-01` senza fare N+1 chiamate dal frontend, creare `IPanelStationQueries`:
- Restituisce `PanelStationView` per una o tutte le postazioni (ordinate per `Number`):
  - Identità e configurazione: `Id`, `Number`, `DisplayName`, `ProfileId`, `ProfileName`, `IsEnabled`, `RateCentsPerHour`, `MinimumMinutes`, `HasAgentToken`, `MacAddress`, `LastIp`, `AgentVersion`.
  - Stato live: `State` (`StationState`), `Connectivity` (`ConnectivityState`), `LastSeenAt`, `WakeExpiresAt?`.
  - Gioco/app corrente (da `StationPresenceTracker.LastStatus`): `ForegroundApp?`, `RunningCatalogItemId?`, `RunningCatalogItemName?`.
  - Richiesta di accesso pendente (se `AccessRequested`): `PendingAccessRequest: { Id, RequestedAt, ExpiresAt }?`.
  - Sessione attiva o in chiusura (se `SessionOpen`, `InGame` o `Closing`): `ActiveSession: { SessionId, Status, OpenedAt, TimeStartedAt, ClosedAt, IsPaused, EffectiveSeconds, BilledSeconds, AmountCents, RateCentsPerHour, MinimumMinutes, MinimumApplied, UnresolvedGaps, PaymentStatus }?`.
  - Conteggio avvisi aperti per postazione (`OpenAlertsCount`).
- Collegare `IPanelNotifier` (dopo il commit delle transazioni!) in:
  - `StationStateService` (cambio stato → `StationChanged`),
  - `StationPresenceService` e `AgentHub` (`Hello`/offline/heartbeat con cambio `ForegroundApp` → `StationChanged`),
  - `WakeService` e `WakeTimeoutMonitor` (`WakingUp` / timeout → `StationChanged` + `AlertRaised`),
  - `CommandService` (emissione/completamento/scadenza → `CommandStatusChanged` + eventuale `StationChanged`),
  - `SessionService` (richieste create/accettate/rifiutate/scadute/annullate → `AccessRequestCreated` / `AccessRequestResolved` + `StationChanged`; apertura/primo gioco/pausa/ripresa/chiusura/settle → `StationChanged` + `SessionClosed`),
  - `AlertWriter` (creazione avviso → `AlertRaised`).

### 5.3 Monitor avviso orario `SessionHourlyMonitor` (PN-05, Q47)

- File `Sessions/SessionHourlyMonitor.cs` (`BackgroundService`, controlla ogni 60 s configurabile `Sessions:HourlyAlertCheckSeconds = 60`):
  - Legge `SettingKeys.AlertsSessionHourly` da `ISettingsStore`: se `false`, non fa nulla.
  - Per ogni sessione con `Status == SessionStatus.Open`, calcola `BillingResult` con `ISessionBilling`.
  - `completedHours = (int)(result.EffectiveSeconds / 3600)`. Se `completedHours >= 1`, controlla se esiste già un `Alert` con `SessionId == session.Id`, `Type == AlertType.SessionHourly` e `hourIndex == completedHours` in `DetailsJson` (verifica idempotente).
  - Se manca, crea `AlertType.SessionHourly` con `details = { stationId, stationNumber, sessionId, hourIndex = completedHours, effectiveSeconds = result.EffectiveSeconds, amountCents = result.AmountCents }` tramite `IAlertWriter` (che notifica il pannello).

### 5.4 Gestione D-20 ("Termina sessione e spegni") e comandi di gruppo (PN-03, PN-04, Q46)

- **D-20**: nuova colonna `bool PendingShutdownAfterCleanup` su `Station` (migrazione `AddStationPendingShutdown`, default `false`).
  - Nuovo endpoint `POST /api/stations/{id}/end-and-shutdown` (o payload esplicito su `POST /api/stations/{id}/commands` con `type: "EndSessionAndShutdown"` + `{ paid: bool }`):
    - Se la postazione è in `SessionOpen` o `InGame`: chiude la sessione (`EndSessionAsync`), chiude il conto con `paid` (`SettleBillAsync`, che emette `BeginCleanup`), imposta `PendingShutdownAfterCleanup = true` sulla postazione nella stessa transazione (o subito prima dell'invio).
    - In `AgentEventIngestionService`, quando arriva `CleanupSucceeded` per una postazione con `PendingShutdownAfterCleanup == true`, azzera il flag ed emette automaticamente `CommandType.Shutdown` (con `Actor` dell'operatore originale o `Actor.System` + dettaglio audit `via = "end-and-shutdown"`). Se arriva `CleanupFailed` (→ `Blocked`), azzera `PendingShutdownAfterCleanup` (la postazione resta bloccata con avviso, CV-02/SC-10).
- **Comandi di gruppo** (`POST /api/stations/commands`):
  - Body `{ action: "WakeAll" | "ShutdownIdle" | "MaintenanceIdle" }`.
  - `WakeAll`: delega a `IWakeService.WakeAllAsync(operatorActor)`.
  - `ShutdownIdle`: per ogni postazione abilitata con `Connectivity == Online` e `CurrentState == StationState.Ready` (mai con sessione aperta!), emette `CommandType.Shutdown`.
  - `MaintenanceIdle`: per ogni postazione abilitata con `Connectivity == Online` e `CurrentState == StationState.Ready`, emette `CommandType.EnterMaintenance`.
  - Restituisce `{ action, results: [{ stationId, stationNumber, outcome, commandId?, reason? }] }`.

### 5.5 Endpoint REST

Tutti richiedono `PanelOperatorPolicy` (e CSRF sulle mutazioni), tranne dove indicato `PanelAdminPolicy`.

| Metodo e rotta | Policy | Comportamento |
| --- | --- | --- |
| `GET /api/stations` | Operator | Elenco completo `PanelStationView[]` (PN-01). |
| `GET /api/stations/{id}` | Operator | Singola `PanelStationView` o `404`. |
| `POST /api/stations/{id}/commands` | Operator + CSRF | Body `{ type, payload? }`. Ammessi: `Lock`, `ShowMessage`, `CloseApp`, `Shutdown`, `Restart`, `EnterMaintenance`, `ExitMaintenance`, `RetryCleanup`. Mappa `IssueOutcome` → `202 Accepted` (`{ commandId }`), `400`, `404`, `409 Conflict` (stato non ammesso; per `Shutdown` con sessione aperta restituisce `409` con codice `session_open_confirm_required` per guidare D-20). |
| `POST /api/stations/{id}/end-and-shutdown` | Operator + CSRF | Body `{ paid: bool }`. Esegue flusso D-20 (chiude sessione + settle + `PendingShutdownAfterCleanup`), restituisce `{ bill, cleanupCommandId }`. |
| `POST /api/stations/commands` | Operator + CSRF | Comandi di gruppo `WakeAll`, `ShutdownIdle`, `MaintenanceIdle` (PN-04). |
| `POST /api/stations/{id}/wake` | Operator + CSRF | Delega a `IWakeService.WakeAsync`, mappa `WakeOutcome` → `202`/`404`/`409`/`502` (WL-02). |
| `GET /api/access-requests` | Operator | Query `?status=Pending` (default `Pending`). Restituisce `AccessRequestView[]` (PN-02). |
| `POST /api/access-requests/{id}/accept` | Operator + CSRF | Delega a `ISessionService.AcceptAccessRequestAsync` con `Actor.Operator(operatorId)`. Restituisce `200` con `{ sessionId, commandId }` o `404`/`409`/`410 Gone` (scaduta). |
| `POST /api/access-requests/{id}/reject` | Operator + CSRF | Delega a `ISessionService.RejectAccessRequestAsync`. Restituisce `200` o `404`/`409`/`410`. |
| `GET /api/alerts` | Operator | Query `?open=true` (default `true`, opzionale `limit`, max 200). Restituisce `AlertView[]` ordinati per `CreatedAt DESC` (PN-05). |
| `POST /api/alerts/{id}/ack` | Operator + CSRF | Imposta `AcknowledgedBy = operatorId`, `AcknowledgedAt = now`, audit `AlertAcknowledged`, notifica hub `AlertAcknowledged`. Idempotente (`200`). |
| `POST /api/stations/{id}/enrollment-code` | **Admin** + CSRF | Delega ad `AgentAdminService.CreateEnrollmentCodeAsync` (lookup numero da `id`), `Cache-Control: no-store`, restituisce `{ stationNumber, code, expiresAt }` una sola volta (SC-13). |
| `POST /api/stations/{id}/revoke-token` | **Admin** + CSRF | Delega ad `AgentAdminService.RevokeTokenAsync` + disconnette subito eventuale connessione attiva in `IAgentConnectionRegistry` (senza attendere 30 s!), `204 No Content` (SC-13). |

### 5.6 File da creare / modificare

- Creare: `Panel/Hubs/IPanelClient.cs`, `Panel/Hubs/PanelHub.cs`, `Panel/Hubs/IPanelNotifier.cs`, `Panel/Hubs/PanelNotifier.cs`, `Panel/Hubs/PanelConnectionRevalidator.cs`, `Stations/PanelStationQueries.cs`, `Sessions/SessionHourlyMonitor.cs`, `Panel/Endpoints/StationEndpoints.cs`, `Panel/Endpoints/AccessRequestEndpoints.cs`, `Panel/Endpoints/AlertEndpoints.cs`, `Panel/Endpoints/PanelApiServiceCollectionExtensions.cs`.
- Modificare: `Persistence/Entities/Station.cs` (+ migrazione `AddStationPendingShutdown`), `Persistence/AuditActions.cs` (`AlertAcknowledged`), `Persistence/AlertWriter.cs`, `Stations/StationStateService.cs`, `Agents/StationPresenceService.cs`, `Agents/AgentHub.cs`, `Agents/Ingestion/AgentEventIngestionService.cs`, `Commands/CommandService.cs`, `Sessions/SessionService.cs`, `Wake/WakeService.cs`, `Wake/WakeTimeoutMonitor.cs`, `Program.cs`.

## 6. Criteri di accettazione

1. `GET /api/stations` restituisce tutte le postazioni dal database (senza numero hardcoded) con stato, connettività, tariffa, profilo, gioco in corso, richiesta pendente e sessione attiva/importo. [PN-01, NF-09]
2. Tutte le rotte `/api/stations/*`, `/api/access-requests/*`, `/api/alerts/*` e `/hubs/panel` rifiutano richieste non autenticate (`401`); `/enrollment-code` e `/revoke-token` rifiutano `Operator` (`403`) e funzionano per `Admin`. [PN-14, SC-13, SC-14]
3. Creazione, accettazione, rifiuto e scadenza di una richiesta di accesso spingono `AccessRequestCreated` / `AccessRequestResolved` e `StationChanged` su `/hubs/panel` in < 2 s. [PN-02, NF-02]
4. Comandi singoli (`Lock`, `ShowMessage`, `CloseApp`, `Shutdown`, `Restart`, `EnterMaintenance`, `ExitMaintenance`, `RetryCleanup`) e di gruppo (`WakeAll`, `ShutdownIdle`, `MaintenanceIdle`) applicano le regole di stato e registrano `Actor.Operator(id)` in `AuditEntries`. [PN-03, PN-04, D-22, D-28, NF-06]
5. `Shutdown` su postazione con sessione aperta viene rifiutato con `409`; `POST /api/stations/{id}/end-and-shutdown` chiude sessione + conto (`BeginCleanup`) e, alla ricezione di `CleanupSucceeded`, emette automaticamente `Shutdown`. Se la pulizia fallisce, lo spegnimento non parte. [D-20, D-19, CV-02]
6. `SessionHourlyMonitor` crea un solo avviso `SessionHourly` per ora effettiva compiuta (escludendo attesa pre-gioco e pause) solo se `Alerts.SessionHourly == true`, e lo notifica al pannello. [PN-05, TR-03, TR-05]
7. `POST /api/alerts/{id}/ack` chiude l'avviso con operatore e timestamp e spinge `AlertAcknowledged` su `/hubs/panel`. [PN-05, NF-06]
8. `POST /api/stations/{id}/revoke-token` chiude immediatamente la connessione SignalR dell'agente attivo (oltre a revocare l'hash in DB). [SC-13]

## 7. Casi di test

| Criterio | Tipo | Input | Atteso |
| --- | --- | --- | --- |
| 1 | xUnit `PanelStationsApiTests` | Seed 11 postazioni + sessione `InGame` su PC 1 + richiesta su PC 7 | `GET /api/stations` restituisce 11 voci con `ActiveSession` su PC 1 e `PendingAccessRequest` su PC 7. Trait `PN-01` |
| 2 | xUnit `PanelAuthorizationTests` | Chiamate anonime e con ruolo `Operator` / `Admin` su tutti gli endpoint e `/hubs/panel` | `401` anonimo, `403` `Operator` su endpoint Admin, `200`/`202` autorizzato. Trait `SC-14`, `SC-13` |
| 3 | xUnit `PanelHubRealtimeTests` | Client SignalR connesso a `/hubs/panel` con cookie + agente simulato che invia `AccessRequested` → operatore accetta | Ricevuti `AccessRequestCreated`, `AccessRequestResolved`, `StationChanged`. Trait `PN-02`, `NF-02` |
| 4 | xUnit `PanelCommandsApiTests` | Comandi singoli validi/invalidi; `ShutdownIdle` e `MaintenanceIdle` con 1 PC `InGame`, 1 `Ready` online, 1 `Off` | Solo il PC `Ready` online riceve il comando; audit con `OperatorId`. Trait `PN-03`, `PN-04`, `NF-06` |
| 5 | xUnit `EndAndShutdownTests` | `Shutdown` in `InGame`; poi `end-and-shutdown` (`paid=true`) + evento `CleanupSucceeded`; variante `CleanupFailed` | `409` su `Shutdown`; su `CleanupSucceeded` emesso `Shutdown`; su `CleanupFailed` nessun `Shutdown`. Trait `D-20`, `CV-02` |
| 6 | xUnit `SessionHourlyMonitorTests` (`FakeTimeProvider`) | Sessione con 20 min attesa + 65 min gioco + 15 min pausa; `Alerts.SessionHourly = true` poi `false` | Nessun avviso a 50 min effettivi; 1 avviso a 60 min effettivi (non duplicato al tick dopo); nessuno con setting `false`. Trait `PN-05`, `TR-05` |
| 7 | xUnit `AlertsApiTests` | `GET /api/alerts?open=true` → `POST /api/alerts/{id}/ack` → `GET /api/alerts?open=true` | Avviso rimosso dagli aperti, `AcknowledgedBy` salvato, evento `AlertAcknowledged` sull'hub. Trait `PN-05` |
| 8 | xUnit `AgentAdminApiTests` | Agente connesso su `/hubs/agent` → Admin chiama `revoke-token` | Hash rimosso in DB e connessione agente chiusa subito. Trait `SC-13` |

Casi obbligatori di `billing-rules`: `SessionHourlyMonitor` verifica coerenza con inizio al primo gioco (TR-03) ed esclusione pause (TR-05).

## 8. Vincoli e rischi

- **Ordine transazione / notifica**: inviare le notifiche su `/hubs/panel` **solo dopo** il commit sul database, così se il client fa subito un refetch legge già lo stato aggiornato.
- **Sessione cookie vs connessione SignalR**: se l'operatore fa logout o viene disabilitato, `PanelConnectionRevalidator` deve chiudere la connessione `/hubs/panel` per evitare che continui a ricevere eventi in tempo reale.
- Nessun impatto su anticheat.

## 9. Fuori ambito

- Endpoint cassa/storico/CSV/rettifiche/risoluzione buchi (piano `018`).
- Catalogo giochi e media (piano `019`).
- Configurazione tariffe/profili/impostazioni/sveglie e serving SPA (piano `020`).

## 10. Stato

`implementato, in attesa di qa-engineer` (2026-12-11). L'utente ha approvato in blocco tutte le proposte delle domande aperte (Q36–Q53) e confermato l'allineamento dei mockup.

**Verifica `qa-engineer` (2026-12-11): esito verificato.** Tutti i criteri 1–8 passati (12 test indipendenti aggiunti in `tests/Underdome.Server.Tests/Panel/QaPanelStationsHubTests.cs`, migrazione `AddStationPendingShutdown` verificata con backup `VACUUM INTO`, prova negativa Release `Sessions__HourlyAlertCheckSeconds=0` → EventId `1002`, `EXIT_CODE=3`, 0 difetti).

**Stato: `testato` (2026-12-11).** Resta la revisione finale `security-reviewer` a fine M3 (Q37).

**Stato finale: `chiuso` (2026-12-14).** Approvato da `security-reviewer` nella revisione finale M2/M3 (2026-12-14). Collaudo visivo/audio touch sul tablet da eseguire con l'utente.

## Domande decise

Domande trasversali (`Q36`–`Q42`) nel piano `016`. Specifiche di questo piano:

| # | Domanda | Proposta consigliata |
| --- | --- | --- |
| Q46 | **Flusso D-20 ("Termina sessione e spegni") e comandi di gruppo (`PN-04`).** Come coordinare chiusura conto, pulizia (CV-02) e spegnimento? | Endpoint dedicato `POST /api/stations/{id}/end-and-shutdown` (`{ paid }`) che termina la sessione, chiude il conto (emettendo `BeginCleanup`) e segna `PendingShutdownAfterCleanup = true`; all'arrivo di `CleanupSucceeded` il server invia `Shutdown`. I comandi di gruppo `ShutdownIdle` e `MaintenanceIdle` agiscono solo su postazioni `Online` e `Ready`, restituendo il riepilogo per postazione. |
| Q47 | **Avviso orario di sessione (`Alerts.SessionHourly`, `PN-05`).** Includerlo in M3 e come calcolare l'ora? | Sì, in questo piano (`SessionHourlyMonitor`): scatta ogni ora di **tempo effettivo fatturabile** (dal primo gioco, pause escluse, coerente con `TR-03`/`TR-05`), un solo avviso per `(SessionId, hourIndex)`, disattivabile tramite `Settings["Alerts.SessionHourly"]`. |
