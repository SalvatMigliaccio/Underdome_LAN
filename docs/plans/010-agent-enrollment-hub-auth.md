# 010 – Registrazione degli agenti, autenticazione per postazione, hub `/hubs/agent`

## 1. Obiettivo

Definire in `Underdome.Contracts` tutti i messaggi del protocollo agente↔server di §4 e implementare sul server: registrazione della postazione con codice monouso (`POST /agent/enroll`), autenticazione con token per postazione, hub `/hubs/agent` con `Hello` e `Heartbeat`, connettività delle postazioni (`Online`/`Offline`) e una riga di comando locale per generare i codici e revocare i token finché non c'è il pannello.

## 2. Requisiti

- Milestone: **M2**, casella "Hub agenti con autenticazione per postazione (SC-13)".
- **SC-13** (token per postazione, mutua autenticazione con il pinning della CA di 008), **WL-01** (il MAC lo registra l'agente al collegamento), **AG-02** e **AG-04** (lato server: collegamento in uscita dall'agente, stato e segnalazioni), **PN-05** (avviso "postazione offline", solo registrato), **NF-06** (registro delle azioni), **NF-09**.

## 3. Lato

**Condiviso** per `src/Underdome.Contracts/Agents/**` (lo userà l'agente in M4) e **server** per il resto.

## 4. Implementatore

**`server-engineer`**. Dipende da **008** (HTTPS reale) e **009** (tabelle). Revisione dedicata di `security-reviewer` (Q02).

## 5. Progettazione

### 5.1 Contratti (`src/Underdome.Contracts/Agents/`)

Tutti `sealed record` con proprietà `init`, serializzati da SignalR con `System.Text.Json` (camelCase). Le gerarchie polimorfiche usano `[JsonPolymorphic(TypeDiscriminatorPropertyName = "kind")]` e un `[JsonDerivedType]` per ogni tipo: un discriminatore sconosciuto è un errore di deserializzazione (elenco chiuso).

| File | Tipi |
| --- | --- |
| `AgentProtocol.cs` | `public static class AgentProtocol { public const int Version = 1; public const string HubPath = "/hubs/agent"; public const string EnrollPath = "/agent/enroll"; }` e i nomi dei metodi (`nameof` non basta per il client: costanti stringa `Hello`, `Heartbeat`, `ReportEvents`, `CommandResult`, `ReportInstalled`, `ReportAlert`) |
| `Enrollment.cs` | `EnrollRequest(string Code, string MacAddress, string AgentVersion)`; `EnrollResponse(Guid StationId, int StationNumber, string Token)` |
| `Hello.cs` | `AgentHello(int ProtocolVersion, string AgentVersion, string MacAddress, StationState LocalState, Guid? OpenSessionId, long LastAckedSequence, Guid? LastExecutedCommandId, long CatalogVersion, DateTimeOffset BootedAt)`; `HelloResponse(DateTimeOffset ServerTime, StationConfig Config, long CatalogVersion, long ServerLastSequence, IReadOnlyList<CommandEnvelope> PendingCommands)`; `StationConfig(int StationNumber, string DisplayName, string ProfileName, string OverlayCombo, long RateCentsPerHour, int MinimumMinutes, int HeartbeatIntervalSeconds)` |
| `StationStatus.cs` | `StationStatus(StationState State, string? ForegroundApp, Guid? RunningCatalogItemId, decimal AgentCpuPercent, long AgentMemoryBytes)` |
| `Commands.cs` | `enum CommandType { GrantAccess, DenyAccess, OpenSession, EndSession, PauseSession, ResumeSession, Lock, ShowMessage, CloseApp, Shutdown, Restart, EnterMaintenance, ExitMaintenance, RetryCleanup, BeginCleanup }` (`BeginCleanup` secondo Q28; valori numerici espliciti); `enum CommandOutcome { Succeeded, Failed, Rejected, Expired }`; `CommandEnvelope(Guid CommandId, CommandType Type, CommandPayload? Payload, DateTimeOffset IssuedAt, DateTimeOffset ExpiresAt)`; `CommandResultMessage(Guid CommandId, CommandOutcome Outcome, string? ErrorCode)`; base `CommandPayload` e derivati `GrantAccessPayload(Guid AccessRequestId, Guid SessionId)`, `DenyAccessPayload(Guid AccessRequestId, AccessDenialReason Reason)` con `enum AccessDenialReason { Rejected, Expired }`, `SessionPayload(Guid SessionId)` (per `OpenSession`, `EndSession`, `PauseSession`, `ResumeSession`, `BeginCleanup`), `ShowMessagePayload(string Text)`, `CloseAppPayload(Guid CatalogItemId)` |
| `Events.cs` | `enum AgentEventType { StateChanged, AccessRequested, AccessCancelled, FirstGameStarted, GameStarted, GameStopped, CloseRequested, CleanupStarted, CleanupSucceeded, CleanupFailed, GapDetected, MaintenanceCompleted }`; `AgentEvent(Guid EventId, long Sequence, AgentEventType Type, DateTimeOffset OccurredAt, AgentEventPayload? Payload)`; derivati di `AgentEventPayload`: `StateChangedPayload(AgentStateTrigger Trigger)` con `enum AgentStateTrigger { AgentStarted, AgentRestarted, BootCompletedNoSession, BootCompletedSessionOpen, BootCompletedInGame, BootCompletedMaintenance }` (solo i trigger che l'agente può dichiarare), `SessionRefPayload(Guid SessionId)`, `GamePayload(Guid SessionId, Guid? CatalogItemId, string ProcessName)`, `GapPayload(Guid SessionId, DateTimeOffset From, DateTimeOffset To)`, `CleanupFailedPayload(string ErrorCode)`; `EventBatch(IReadOnlyList<AgentEvent> Events)`; `EventAck(long LastSequence, IReadOnlyList<RejectedEvent> Rejected)`; `RejectedEvent(Guid EventId, long Sequence, EventRejectionReason Reason)`; `enum EventRejectionReason { Malformed, ClockSkew, TriggerNotAllowed, TransitionNotAllowed, UnknownSession, SessionClosed, Duplicate }` |
| `Alerts.cs` | `enum AgentAlertType { StaffCall, CleanupFailed, AgentError }`; `AgentAlert(Guid AlertId, AgentAlertType Type, DateTimeOffset OccurredAt, string? Code, string? Message)` |
| `Installed.cs` | `InstalledItems(IReadOnlyList<InstalledItem> Items)`, `InstalledItem(Guid CatalogItemId, bool IsInstalled)` (usati dal M3/M4; il metodo dell'hub non si implementa in M2) |
| `SessionView.cs` | `SessionView(Guid SessionId, SessionStatusView Status, DateTimeOffset OpenedAt, DateTimeOffset? TimeStartedAt, bool IsPaused, long EffectiveSeconds, long AmountCents, PaymentStatusView PaymentStatus, DateTimeOffset ServerTime)` con enum corrispondenti |
| `IAgentClient.cs` | metodi server → agente: `Task ExecuteCommand(CommandEnvelope command)`, `Task CatalogChanged(long version)`, `Task ConfigChanged(StationConfig config)`, `Task SessionUpdated(SessionView session)` |

`ProtocolVersion` in `AgentHello`, `ServerLastSequence` in `HelloResponse` e i tipi di payload sono aggiunte a §4 (Q03).

### 5.2 Token e codici

`Agents/AgentCredentials.cs`:
- **Token**: 32 byte da `RandomNumberGenerator`, codificati Base64url senza `=`; salvato solo `SHA-256(token)` in esadecimale minuscolo in `Stations.AgentTokenHash`, con `TokenIssuedAt`. Confronto per hash (indice unico).
- **Codice di registrazione** (Q22): 8 caratteri dall'alfabeto Crockford Base32 (`0123456789ABCDEFGHJKMNPQRSTVWXYZ`), mostrato come `XXXX-XXXX`; normalizzazione prima dell'hash: maiuscole, via trattini e spazi, `O→0`, `I`/`L→1`. Salvato solo `SHA-256(codice normalizzato)` in `EnrollmentCodeHash` con `EnrollmentCodeExpiresAt = now + Agents:EnrollmentCodeLifetimeMinutes` (10).
- Generare un nuovo codice per una postazione sostituisce quello precedente.

### 5.3 `POST /agent/enroll`

`Agents/EnrollmentEndpoints.cs` + `Agents/EnrollmentService.cs`:
- anonimo, solo HTTPS, limitato dal criterio di rate limiting `agent-enroll` (`Microsoft.AspNetCore.RateLimiting`, finestra fissa per IP remoto: `Agents:EnrollRateLimit:PermitLimit` = 5, `WindowSeconds` = 60) → 429 oltre il limite;
- validazione: `Code` 8 caratteri dopo la normalizzazione, `MacAddress` (6 byte, non multicast, non tutto zero; formati `AA-BB-…`, `AA:BB:…`, `AABB…`), `AgentVersion` ≤ 32 caratteri → altrimenti 400 senza dettagli sul codice;
- codice valido e non scaduto → in una transazione: nuovo token, `AgentTokenHash`, `TokenIssuedAt`, `MacAddress` normalizzato `AA-BB-CC-DD-EE-FF`, `AgentVersion`, `EnrollmentCodeHash = null`, `LastAgentSequence = 0` (un agente appena registrato ha un journal nuovo), `AuditEntry` `AgentEnrolled` (senza token né codice); risposta 200 `EnrollResponse`. Il token precedente smette di valere e la sua connessione viene chiusa (5.6);
- codice errato o scaduto → **401** con corpo vuoto, stessa risposta per i due casi; `AuditEntry` `AgentEnrollFailed` con l'IP;
- la risposta ha `Cache-Control: no-store`.

### 5.4 Autenticazione

`Agents/AgentTokenAuthenticationHandler.cs` (`AuthenticationHandler<AgentTokenAuthenticationOptions>`), schema `AgentToken`:
- legge **solo** l'intestazione `Authorization: Bearer <token>`; il token nella query string (`access_token`) è ignorato: non deve finire nei log di accesso;
- token assente → `NoResult`; token sconosciuto o postazione `IsEnabled = false` → `Fail` (401);
- claim: `station_id` (Guid), `station_number`; nessun claim con il token.
- Criterio `AgentPolicy` = utente autenticato con schema `AgentToken` e claim `station_id`.

### 5.5 Hub `/hubs/agent`

`Agents/AgentHub.cs` : `Hub<IAgentClient>`, `[Authorize(Policy = "AgentPolicy")]`. L'identità della postazione viene **sempre** dal claim, mai da un parametro.

Opzioni (`Agents:*`, Q24): `HubKeepAliveSeconds` 10, `HubClientTimeoutSeconds` 30, `HeartbeatIntervalSeconds` 10 (inviato all'agente in `StationConfig`), `OfflineAfterSeconds` 30, `MaxMessageBytes` 65536, `TokenRevalidationSeconds` 30. Mappatura: `MapHub<AgentHub>(AgentProtocol.HubPath, o => o.Transports = HttpTransportType.WebSockets)`; `EnableDetailedErrors = false`.

| Metodo | Comportamento in questo piano |
| --- | --- |
| `OnConnectedAsync` | registra la connessione in `IAgentConnectionRegistry` (una per postazione, Q23: la nuova sostituisce la vecchia, che viene chiusa con `Context.Abort()`; `Warning` e `AuditEntry` `AgentConnectionReplaced`); gruppo `station:<id>` |
| `Hello(AgentHello)` → `HelloResponse` | `ProtocolVersion ≠ AgentProtocol.Version` → `HubException("unsupported-protocol")` e chiusura; MAC validato come in 5.3, se cambiato aggiorna `MacAddress` con `AuditEntry` `StationMacChanged` (vecchio e nuovo valore: il MAC non è un segreto); `LastIp` dall'IP remoto (IPv4 mappato su IPv6 normalizzato), `AgentVersion`, `LastSeenAt`; presenza `Online`; risposta con `ServerTime` dal `TimeProvider`, `StationConfig` (tariffa corrente da `StationRates`, minimo da `Settings`), `CatalogVersion` da `Settings`, `ServerLastSequence = Stations.LastAgentSequence`, `PendingCommands = []` (li riempie il piano 011). Prima di `Hello` gli altri metodi rispondono `HubException("hello-required")` |
| `Heartbeat(StationStatus)` | aggiorna `LastSeenAt` (scrittura su DB al più ogni `HeartbeatIntervalSeconds`) e lo stato in memoria; se `State` differisce dallo stato del server: solo `Debug` (il server è l'autorità; la riconciliazione passa dagli eventi, piano 013) |
| `ReportEvents`, `CommandResult`, `ReportAlert` | dichiarati con `throw new HubException("not-implemented")`, implementati nei piani 011 e 013 |
| `ReportInstalled` | `HubException("not-implemented")` fino a M3/M4 |
| `OnDisconnectedAsync` | se la connessione è ancora quella registrata: presenza `Offline` (5.7) |

### 5.6 Revoca

`Agents/AgentAdminService.cs`: `CreateEnrollmentCodeAsync(int stationNumber, Actor actor) → string` (codice in chiaro restituito una sola volta), `RevokeTokenAsync(int stationNumber, Actor actor)` (`AgentTokenHash = null`, `AuditEntry` `AgentTokenRevoked`).
`Agents/AgentConnectionRevalidator.cs` (`BackgroundService`, ogni `TokenRevalidationSeconds`): per ogni connessione registrata confronta l'hash del token con cui si è autenticata con quello attuale nel database; se diverso o nullo, chiude la connessione. Serve perché la revoca dalla riga di comando gira in un altro processo (e resta come rete di sicurezza in M3).

### 5.7 Presenza

`Agents/StationPresenceTracker.cs` (singleton, `ConcurrentDictionary`, nessuno stato statico): per postazione `Connectivity` (`Online`, `Offline`, `WakingUp` — enum `ConnectivityState` in `Contracts/Stations/`), `LastMessageAt`, ultimo `StationStatus`. All'avvio del server tutte `Offline` (§3).
`Agents/PresenceMonitor.cs` (`BackgroundService`, ogni 5 s): `Online` senza messaggi da più di `OfflineAfterSeconds` → `Offline` e chiusura della connessione.
Passaggio `Online → Offline` con `CurrentState ≠ Off` → `Alert` `StationOffline` (Q25); in `Off` nessun avviso (spegnimento ordinato).

### 5.8 Riga di comando di amministrazione (Q21)

`Admin/AdminCli.cs`, invocato da `Program.cs` quando `args[0] == "admin"`:
- `Underdome.Server.exe admin enrollment-code --station <n>` → stampa su console il codice e la scadenza (ora di Roma); **mai** nei log;
- `Underdome.Server.exe admin revoke-token --station <n>`;
- `Underdome.Server.exe admin help`.
Costruisce un host minimo (configurazione + `DataPaths` + `UnderdomeDbContext`, niente Kestrel né hub), richiede un processo **elevato** (`WindowsPrincipal.IsInRole(WindowsBuiltInRole.Administrator)`), altrimenti esce con codice 5 e un messaggio. `AuditEntry` con `ActorType = System` e dettagli `{ "via": "cli" }`. Codici di uscita: 0 riuscito, 4 postazione inesistente, 5 non amministratore, 64 argomenti non validi. Il piano 014 aggiunge `admin wake`.

### 5.9 Supporto ai test

`tests/Underdome.Server.Tests/Support/FakeAgent.cs`: client `HubConnection` collegato al `TestServer` della fabbrica (`HttpMessageHandlerFactory = _ => server.CreateHandler()`, `Transports = WebSockets`, `SkipNegotiation = true`, `WebSocketFactory` con `server.CreateWebSocketClient()` che aggiunge `Authorization: Bearer <token>`); registra i messaggi ricevuti (`ExecuteCommand`, `SessionUpdated`, …) in code osservabili con attesa a tempo. Helper `EnrollAsync(stationNumber)` che usa `AgentAdminService` + `POST /agent/enroll`. Lo useranno i piani 011–014.

## 6. Criteri di accettazione

1. `POST /agent/enroll` con codice valido restituisce un token di 256 bit; nel database c'è solo il suo SHA-256; il codice non è più utilizzabile. [SC-13]
2. Codice errato e codice scaduto danno la stessa risposta 401; oltre 5 tentativi al minuto dallo stesso IP → 429. [SC-13]
3. Una nuova registrazione della stessa postazione invalida il token precedente e chiude la sua connessione. [SC-13]
4. L'hub rifiuta connessioni senza token, con token sconosciuto, con token di postazione disabilitata o revocata, e con token passato solo nella query string. [SC-13]
5. L'identità della postazione nell'hub viene solo dal token: nessun metodo accetta un `StationId` come parametro. [SC-13]
6. `Hello` registra MAC (normalizzato), IP, versione, `LastSeenAt` e restituisce ora del server, configurazione con tariffa e minimo correnti, `ServerLastSequence`. Un cambio di MAC è nel registro. [WL-01, AG-02, NF-06]
7. Versione di protocollo diversa → errore `unsupported-protocol` e chiusura. [SC-13]
8. Senza messaggi per `OfflineAfterSeconds` o alla disconnessione la postazione è `Offline`; se non era `Off` si crea un avviso `StationOffline`. [PN-05, AG-02]
9. Una seconda connessione della stessa postazione sostituisce la prima (Q23). [SC-13]
10. Revoca da riga di comando: entro `TokenRevalidationSeconds` la connessione attiva viene chiusa e il token non vale più. [SC-13]
11. La CLI rifiuta un processo non elevato; il codice compare solo sulla console. [SC-13]
12. Nessun token, codice o intestazione `Authorization` nei log o in `AuditEntries.DetailsJson`. [SC-13, regola 5 CLAUDE.md]
13. Contratti: ogni payload polimorfico fa andata e ritorno in JSON; un discriminatore sconosciuto fallisce. [AG-03, AG-04]
14. Collaudo sul tablet (utente, dopo M4 o con uno strumento di prova): un agente sul PC pilota si registra con un codice generato dalla CLI. [SC-13]

## 7. Casi di test

| Criterio | Tipo | Input | Atteso |
| --- | --- | --- | --- |
| 1 | xUnit `EnrollmentTests` | codice da `AgentAdminService`, `POST /agent/enroll` | 200; token Base64url da 43 caratteri; `AgentTokenHash = sha256(token)`; secondo uso dello stesso codice → 401. Trait `SC-13` |
| 2 | xUnit | codice inventato; codice scaduto (`FakeTimeProvider` + 11 min); 6 richieste in 60 s | 401, 401 con corpi identici; la sesta → 429. Trait `SC-13` |
| 2 bis | xUnit `AgentCredentialsTests` | `abcd-efgh`, `ABCDEFGH`, `0O1IL` | normalizzazione come in 5.2; alfabeto senza `I L O U`. Trait `SC-13` |
| 3 | xUnit | `FakeAgent` collegato con token A; nuovo codice, nuova registrazione → token B | connessione A chiusa; A rifiutato alla riconnessione; B accettato. Trait `SC-13` |
| 4 | xUnit `AgentHubAuthTests` | nessun token; token casuale; postazione con `IsEnabled = false`; token revocato; token in `?access_token=` | connessione rifiutata (401) in tutti i casi. Trait `SC-13` |
| 5 | xUnit (riflessione) | metodi pubblici di `AgentHub` | nessun parametro `Guid stationId`/`int stationNumber`. Trait `SC-13` |
| 6 | xUnit `HelloTests` | `Hello` con MAC `aa:bb:cc:dd:ee:ff`, poi con un MAC diverso | `MacAddress = AA-BB-CC-DD-EE-FF`; `HelloResponse.Config.RateCentsPerHour` = 300 per la postazione 1 e 400 per la 11; `AuditEntry` `StationMacChanged`. Trait `WL-01`, `AG-02` |
| 6 bis | xUnit | `Heartbeat` prima di `Hello` | `HubException("hello-required")`. Trait `SC-13` |
| 7 | xUnit | `ProtocolVersion = 99` | `HubException` e connessione chiusa. Trait `SC-13` |
| 8 | xUnit `PresenceTests` | `FakeTimeProvider`, nessun heartbeat per 31 s, stato `Ready`; poi stessa cosa con stato `Off` | `Offline` + `Alert` `StationOffline`; con `Off` nessun avviso. Trait `PN-05` |
| 9 | xUnit | due `FakeAgent` con lo stesso token | la prima connessione si chiude; `AuditEntry` `AgentConnectionReplaced`. Trait `SC-13` |
| 10 | xUnit | `RevokeTokenAsync` su un contesto separato, avanzamento di 30 s | connessione chiusa. Trait `SC-13` |
| 11 | xUnit `AdminCliTests` | `AdminCli` con un controllo di elevazione finto (interfaccia `IElevationCheck`) che dice "no"; poi "sì" con console catturata | codice 5; poi 0 con codice stampato su console e assente da `FakeLogger`. Trait `SC-13` |
| 12 | xUnit | `FakeLogger` e `AuditEntries` dopo i test 1–10 | nessuna occorrenza di token o codici in chiaro. Trait `SC-13` |
| 13 | xUnit `ContractsSerializationTests` (in `Underdome.Server.Tests`, i contratti non hanno un progetto di test proprio) | ogni derivato di `CommandPayload` e `AgentEventPayload`; JSON con `"kind": "Unknown"` | andata e ritorno uguale; `JsonException`. Trait `AG-03`, `AG-04` |
| 14 | Collaudo sul tablet (utente) | CLI sul tablet + registrazione dal PC pilota | token rilasciato, connessione `Online`; esito annotato |

Casi obbligatori di `billing-rules`: non applicabili.

## 8. Vincoli e rischi

- **Entropia del codice**: 40 bit, validità 10 minuti, 5 tentativi al minuto per IP: tentativi a forza bruta impraticabili nella finestra. Un attaccante con più IP in LAN resta limitato dalla scadenza; da annotare per `security-reviewer`.
- **Hash del token senza sale**: corretto perché il token è casuale a 256 bit (non indovinabile); il sale serve per i PIN (Q04), non qui.
- **WebSockets soltanto**: riduce la superficie (niente long polling con token in query); il client .NET dell'agente supporta le intestazioni su WebSocket.
- **CLI e servizio sullo stesso database**: WAL lo consente; la CLI usa transazioni brevi.
- **Trust della CA**: lato agente (M4). Fino ad allora i test usano `TestServer` (niente TLS) per l'hub e il test end-to-end del piano 008 per TLS.
- Nessun impatto su anticheat (tutto lato server).

## 9. Fuori ambito

- Comandi, eventi, sessioni (piani 011–013), Wake-on-LAN (014).
- Endpoint REST del pannello per codici e revoca (`/api/stations/{id}/enrollment-code`, `/revoke-token`: M3, con l'autenticazione dell'operatore).
- `GET /agent/catalog`, `GET /agent/media/{sha256}`, `ReportInstalled`, `CatalogChanged`, `ConfigChanged` (M3, con il catalogo).
- Hub del pannello `/hubs/panel` (M3).
- Implementazione dell'agente e del pinning (M4).

## 10. Stato

`implementato, in attesa di qa-engineer` (2026-12-10). L'utente ha approvato in blocco tutte le proposte delle domande aperte (Q01–Q35), comprese le correzioni alla progettazione Q06 (`AgentRestarted`, D-26), Q28 (`BeginCleanup`, D-27) e Q26 (`Lock`, D-28).

Note di implementazione (`server-engineer`):
- Contratti in `src/Underdome.Contracts/Agents/**` e `src/Underdome.Contracts/Stations/ConnectivityState.cs`; `CommandType` del protocollo condiviso con EF Core (`Underdome.Server.Persistence.Entities.Command`).
- Registrazione, credenziali, autenticazione `AgentToken`, hub `/hubs/agent`, presenza (`StationPresenceTracker`, `StationPresenceService`, `PresenceMonitor`), rivalidazione periodica (`AgentConnectionRevalidator`) e amministrazione (`AgentAdminService`, `AdminCli`, `AdminHost`, `IElevationCheck`) in `src/Underdome.Server/Agents/**` e `src/Underdome.Server/Admin/**`.
- In `AgentHub.Hello`, con `ProtocolVersion != AgentProtocol.Version`, la chiusura della connessione viene pianificata subito dopo la risposta (`ScheduleAbortAfterResponse`) così SignalR scrive e svuota il frame `HubException("unsupported-protocol")` prima dell'abort del trasporto; eventuali chiamate ripetute sulla stessa connessione vengono abortite subito.
- In `PresenceMonitor.CheckAsync`, `GoOfflineAsync(..., "timeout")` precede `_connections.Close(...)` così il motivo `"timeout"` nell'avviso `StationOffline` è deterministico rispetto alla disconnessione asincrona.
- Aggiunto anche `admin stations` nella CLI e lo strumento di collaudo `tools/Underdome.FakeAgent` per il criterio 14 sul tablet/PC pilota (documentati in `docs/guides/server-install.md` §13); aggiornato `docs/04-progettazione-tecnica.md` §4 con `ProtocolVersion`, `ServerLastSequence`, `BeginCleanup` e i payload polimorfici.
- Test in `tests/Underdome.Server.Tests/Agents/`: `AgentCredentialsTests`, `EnrollmentTests`, `AgentHubAuthTests`, `HelloTests`, `PresenceTests`, `AdminCliTests`, `ContractsSerializationTests`, `AgentSecretsTests`, `FakeAgentToolTests` (più `QaAgentsTests` di `qa-engineer`; supporto in `FakeAgent.cs` e `AgentTestHost.cs`). Criterio 14 (collaudo reale sul tablet/PC pilota) resta da eseguire con l'utente.
- Correzioni post-verifica QA e `security-reviewer` (2026-12-10):
  - `AgentsServiceCollectionExtensions`: configurazione di `HubOptions<AgentHub>` da `IConfiguration` senza risolvere `IOptions<AgentOptions>.Value` durante `MapHub`, così `ValidateOnStart` scatta in `HostRunner.RunAsync` con EventId `1002` e codice di uscita `3` (NF-09, D-30).
  - `tools/Underdome.FakeAgent`: in `CertificateTrust.Validate` separati i tre rami senza short-circuit su `SslPolicyErrors.None` quando `--ca` è impostato (`CustomRootTrust`, `DisableCertificateDownloads = true`, EKU `serverAuth`, verifica `RawDataMemory` della radice); `AllowAutoRedirect = false` in `Program.cs`; `Uri.TryCreate` in `FakeAgentOptions.Parse` (SC-13).
  - Rate limiting globale multi-IP su `POST /agent/enroll`: aggiunto `Agents:EnrollRateLimit:GlobalPermitLimit` (`25`, validato `>= PermitLimit`) concatenato al limiter per IP tramite `PartitionedRateLimiter.CreateChained` (SC-13, NF-04).
  - Validazione centralizzata `NetworkFormats.IsValidAgentVersion` (`[A-Za-z0-9._+-]`, 1..32 caratteri) in `EnrollmentService` e `AgentHub.Hello` contro log/console injection (SC-13, NF-06).
  - `EnrollmentService.TryConsumeCodeAsync` richiede `s.IsEnabled` (postazione disabilitata → `401` senza modifiche); `AgentConnectionRegistry.Register` azzera `previous` nell'`addValueFactory`; `StationPresenceTracker.TryMarkOfflineIfStale` + `StationPresenceService.TryGoOfflineIfStaleAsync` rendono atomica la scadenza/chiusura in `PresenceMonitor`; `AgentHub.ScheduleAbortAfterResponse` rimuove `HelloDoneKey`, cattura anche `ObjectDisposedException`, e `RequireHello` controlla `ClosingKey`.

**Verifica `qa-engineer` (2026-12-10): esito verificato.** Aggiunti 20 casi in `tests/Underdome.Server.Tests/Agents/QaAgentsTests.cs` (tutti verdi, 142/142 test `Agents` verdi). Prove negative sugli eseguibili reali in Release confermate: configurazione `Agents:*` invalida → EventId `1002` e `EXIT_CODE=3`; `Underdome.FakeAgent` con `--server` malformato → `EXIT_CODE=64`. Criteri 1–13 passati; criterio 14 da collaudare sul tablet/PC pilota (guida §13.1).

**Revisione dedicata `security-reviewer` (2026-12-10, Q02): esito approvato** dopo verifica post-correzioni su tutti i 7 rilievi (pinning `--ca` in `FakeAgent`, rate limiting concatenato per-IP + globale, `AgentVersion`, `IsEnabled`, `Register`, `TryMarkOfflineIfStale`, `ClosingKey`).

**Stato finale: `chiuso` (2026-12-10).** Verificato da `qa-engineer` e approvato da `security-reviewer`. Collaudo reale sul tablet/PC pilota (criterio 14, guida §13.1) da eseguire con l'utente.

## Domande decise

| # | Domanda | Decisione (proposta approvata) |
| --- | --- | --- |
| Q21 | **API del pannello in M2 e operazioni di amministrazione.** Senza pannello (M3) servono comunque codici di registrazione, revoca e (piano 014) prova del Wake-on-LAN. | In M2 **nessun endpoint REST che modifica dati**: l'autenticazione dell'operatore con PIN arriva in M3 e un endpoint di comando senza autenticazione è esattamente il rischio di SC-13. La logica sta in servizi che M3 esporrà via REST. Le operazioni amministrative passano da **`Underdome.Server.exe admin …`** sul tablet, solo da amministratore di Windows. Alternativa: anticipare in M2 login operatore + REST (allarga molto la M2). |
| Q22 | **Codice monouso di registrazione.** | 8 caratteri Crockford Base32 mostrati come `XXXX-XXXX`, validità **10 minuti**, monouso, un nuovo codice sostituisce il precedente, 5 tentativi al minuto per IP. Una nuova registrazione della stessa postazione revoca il token precedente. |
| Q23 | **Più connessioni con lo stesso token.** | Una sola connessione per postazione: la nuova **sostituisce** la vecchia (che viene chiusa) con avviso nel registro. È il caso normale dopo un riavvio dell'agente con la vecchia connessione non ancora scaduta; un uso ripetuto può segnalare un token rubato. Alternativa: rifiutare la nuova finché la vecchia è viva (rischia di bloccare l'agente vero per 30 s dopo un crash). |
| Q24 | **Intervalli e tolleranze non fissati dai documenti.** | Keep-alive SignalR 10 s, timeout del client 30 s, heartbeat 10 s (§4), **offline dopo 30 s** senza messaggi, rivalidazione dei token ogni 30 s, tolleranza dell'orologio per gli eventi nel futuro **120 s** (piano 013), controllo delle scadenze di comandi e richieste ogni 5 s (piani 011, 012). Tutti in `appsettings.json`. |
| Q25 | **Quando segnalare "postazione offline" (PN-05).** | Solo se la postazione si disconnette mentre non è `Spenta` (spegnimento non ordinato, rete persa, crash). Nessun avviso per uno spegnimento comandato. In M2 l'avviso è solo salvato; la notifica al pannello arriva in M3. |
