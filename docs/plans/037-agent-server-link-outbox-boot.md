# 037 – Agente: collegamento al server, riconnessione, coda degli eventi, heartbeat e sequenza di avvio

## 1. Obiettivo

Collegare l'agente all'hub `/hubs/agent` con TLS fissato sulla CA della sala, ricollegarlo da solo, inviare gli eventi del journal in ordine e senza duplicati, mandare l'heartbeat, e implementare la sequenza di avvio della postazione (`AgentStarted`/`AgentRestarted`, buco di sessione, decisione di fine avvio) con lo stato locale tenuto dalla macchina a stati di `Underdome.Domain`.

## 2. Requisiti

- Milestone: **M4**, casella 1 (riconnessione, segnalazioni).
- **AG-01** (l'agente riparte e riprende dal journal), **AG-02** (collegamento in uscita, riconnessione automatica, stato invariato senza server, sincronizzazione dopo), **AG-04** (stato e risorse nell'heartbeat; problemi con `ReportAlert`), **TR-04** (eventi numerati, coda offline, riconsegna idempotente), **TR-06** (`GapDetected` dopo spegnimento o crash), **CV-02** (dopo un riavvio senza sessione si passa da Pulizia), **NF-04**, **SC-13** (solo HTTPS, token nell'intestazione, CA fissata), **D-21**, **D-26**.

## 3. Lato

**Postazione**: `src/Underdome.Agent`, test in `tests/Underdome.Agent.Tests` e nel nuovo `tests/Underdome.Agent.IntegrationTests`.

## 4. Implementatore

**`windows-agent-engineer`**. Dipende da **036** (journal, token, validazione TLS) e **034** (campi nuovi di `HelloResponse`). Per i test d'integrazione con stato e sessione reali serve anche **035** (in sua assenza i test che leggono `ServerState`/`OpenSession` restano in attesa).

## 5. Progettazione

### 5.1 Stato locale (`Lifecycle/LocalStateStore.cs`, `ILocalStateStore`)

- Unico punto che cambia lo stato locale: `ApplyAsync(StationTrigger trigger, CancellationToken)` chiama `StationStateMachine.Apply(state, trigger, ActorType.Agent oppure la fonte del comando)` e salva `LocalState` nel journal; transizione rifiutata → nessun cambio, `Warning` strutturato, risultato tipizzato.
- `AdoptServerStateAsync(StationState, SessionView?)`: allineamento all'autorità del server dopo `Hello` (5.4), registrato con `Information`.
- Evento .NET `StateChanged` per gli altri componenti (pipe 041, processi 044).

### 5.2 Connessione (`Connection/ServerLink.cs`, `BackgroundService`)

- `HubConnectionBuilder` su `Agent:Server:Url` + `AgentProtocol.HubPath`; `Transports = WebSockets`, `SkipNegotiation = true`; `AccessTokenProvider` dal `TokenStore` (il client .NET lo manda nell'intestazione `Authorization`, mai in query string, §4); `WebSocketConfiguration` con `RemoteCertificateValidationCallback = ServerCertificateValidator.Validate` (piano 036).
- Fabbrica astratta `IHubConnectionFactory` per poter iniettare nei test il trasporto di `TestServer`.
- **Riconnessione**: `IRetryPolicy` con `Agent:Reconnect:DelaysSeconds` (`[1, 2, 5, 10, 30]`, poi 30 per sempre, §3); lo stesso ritmo per il primo collegamento all'avvio. Mai rinunciare.
- A ogni collegamento (primo o ripreso) → `Hello` (5.4). Un `HubException("unsupported-protocol")` → `Error`, avviso locale e nuovo tentativo dopo l'ultimo intervallo (non chiudere il servizio).
- Revoca o token non valido (`401` in handshake) → `Error` con EventId dedicato, tentativi al ritmo più lento (30 s), nessun ciclo stretto; il gestore rifà `enroll`.
- Client HTTP per gli endpoint REST dell'agente (`/agent/catalog`, `/agent/media`, piano 039): `AgentHttpClient` con `SocketsHttpHandler`, stesso validatore TLS, intestazione `Authorization: Bearer`.
- Proprietà osservabile `IsOnline` + evento `ConnectivityChanged` (per la pipe, 041).

### 5.3 Ora del server

Nel `HelloResponse`: `offset = ServerTime − ora locale` (in tick `long`), salvato in `Meta.ClockOffsetTicks`. `IAgentClock.UtcNow` = `TimeProvider` + offset: lo usano **tutti** gli eventi (`OccurredAt`), §3 "Orologi". Offset oltre `Agent:Clock:WarnSkewSeconds` (60) → avviso `AgentError` `clock-skew` una volta per collegamento.

### 5.4 `Hello` e riconciliazione

`AgentHello(ProtocolVersion, AgentVersion, MacAddress, LocalState, OpenSessionId, LastAckedSequence, LastExecutedCommandId, CatalogVersion, BootedAt)` dal journal. Con la risposta:
1. salva `StationConfig` (in memoria e in `Meta` come JSON, per funzionare offline al riavvio) e l'offset;
2. se `ServerLastSequence > LastAckedSequence` → `AcknowledgeAsync(ServerLastSequence)`; se `<` → nessuna azione locale (il server ha già il suo avviso `sequence-ahead`, piano 013) e si rimanda tutto da `ServerLastSequence + 1`;
3. **sessione**: se `OpenSession` è valorizzata e diversa da quella locale, si adotta quella del server (sessione aperta dal gestore mentre la postazione era spenta, o journal perso); se il server non ha sessioni aperte e il journal sì, la sessione locale resta finché non arrivano `EndSession`/`BeginCleanup` (§3, chiusura offline);
4. `PendingCommands` → `ICommandProcessor` (implementato in 038; qui un'implementazione provvisoria che risponde `Rejected` con `not-supported`);
5. `CatalogVersion` diversa da quella locale → evento `CatalogOutdated` (consumato dal 039);
6. avvia l'invio della coda (5.5).

### 5.5 Coda degli eventi (`Connection/OutboxSender.cs`)

- Si sveglia quando: collegamento riuscito, nuovo evento nel journal (segnale da `AppendEventAsync`), ogni 5 s se ci sono eventi non confermati.
- Invia `ReportEvents(EventBatch)` con al massimo `Agent:Outbox:MaxBatchSize` (100, minore del limite di 200 del server) eventi in ordine di sequenza; un solo invio alla volta.
- Con l'`EventAck`: `AcknowledgeAsync(ack.LastSequence)`; ogni `RejectedEvent` → `Warning` con tipo e motivo, e notifica a `IEventRejectionHandler` (usato da 5.6 per i trigger di avvio). Gli eventi rifiutati sono comunque confermati (il server ha avanzato la numerazione, piano 013): non si rimandano.
- `HubException("batch-too-large")` → dimezza il lotto e riprova; `rate-limited` → attende 5 s.
- Disconnessione a metà invio: niente da fare; al prossimo `Hello` il server dice fin dove ha salvato.

### 5.6 Sequenza di avvio (`Lifecycle/BootSequence.cs`)

All'avvio del servizio, prima di accettare comandi:
1. Legge il journal. `CleanShutdown = 1` (scritto solo dallo spegnimento ordinato del piano 045) o stato locale `Off` → trigger `AgentStarted`; altrimenti `AgentRestarted` (D-26). Azzera `CleanShutdown`, `BootedAt = ora`.
2. Accoda `StateChanged(AgentStarted|AgentRestarted)`; stato locale `Booting`.
3. Se c'era una sessione aperta e `ora − LastAliveAt > Agent:Journal:GapThresholdSeconds` (30, allineato a `Agents:OfflineAfterSeconds` del server) → accoda `GapDetected(SessionId, From = LastAliveAt, To = ora)` (TR-06, §3).
4. Attende il primo `Hello` fino a `Agent:Boot:WaitForServerSeconds` (20). Se arriva: `maintenanceRequested` = c'è un `EnterMaintenance` tra i `PendingCommands`; sessione e tempo partito da `OpenSession` (o dal journal se il server non risponde). Se non arriva: decide dal journal, senza manutenzione.
5. `BootDecision.Decide(...)` → accoda `StateChanged(BootCompleted…)` e applica il trigger allo stato locale.
6. Esito `Cleaning` → `ICleanupRunner.RunAsync` (implementato nel 038; qui un'implementazione provvisoria che **fallisce** con `cleanup-not-implemented`, così nessuna postazione diventa Pronta senza pulizia, CV-02).
7. **Rifiuto del trigger d'avvio** (es. `AgentRestarted` rifiutato perché il server ha la postazione in `Off`): un solo tentativo con l'altro trigger (`AgentStarted` ↔ `AgentRestarted`), poi si adotta lo stato del server.

`LastAliveAt` aggiornato ogni `Agent:Journal:LastAliveIntervalSeconds` (30) da un timer.

### 5.7 Heartbeat e avvisi

- `Connection/HeartbeatSender.cs`: ogni `StationConfig.HeartbeatIntervalSeconds` (default 10) invia `StationStatus(State, ForegroundApp, RunningCatalogItemId, AgentCpuPercent, AgentMemoryBytes)`. `ForegroundApp`/`RunningCatalogItemId` da `IRuntimeStatusProvider` (nel piano 044; qui restituisce `null`). CPU: differenza di `Process.TotalProcessorTime` in tick tra due battiti / (tick trascorsi × numero di processori) × 100, in `decimal` arrotondato a 2 decimali; memoria: `WorkingSet64`.
- `Connection/AlertReporter.cs` (`IAlertReporter`): `ReportAlert(AgentAlert)` con `AlertId` nuovo; se offline, coda in memoria di al massimo 50 avvisi (i più vecchi scartati con `Warning`), inviata al collegamento. `Message` mai con segreti, al massimo 500 caratteri.
- Gestori dei metodi server → agente: `ConfigChanged` (salva), `SessionUpdated` (salva l'ultimo `SessionView`, usato dalla stima del 041), `CatalogChanged` (evento per il 039), `ExecuteCommand` (→ `ICommandProcessor`).

### 5.8 Test di architettura

`AgentAssembly_References_NoServerOrShell`: ammettere **solo** gli assembly del client SignalR (`Microsoft.AspNetCore.SignalR.Client`, `.Client.Core`, `.Common`, `.Protocols.Json`, `Microsoft.AspNetCore.Http.Connections.Client`, `.Common`, `Microsoft.AspNetCore.Connections.Abstractions`); ogni altro `Microsoft.AspNetCore*` resta vietato. Riferimento al pacchetto `Microsoft.AspNetCore.SignalR.Client` (già centralizzato).

### 5.9 Progetto di test d'integrazione

Nuovo `tests/Underdome.Agent.IntegrationTests` (`net10.0-windows`, riferimenti a `Underdome.Agent`, `Underdome.Server`, `Microsoft.AspNetCore.Mvc.Testing`), aggiunto alla soluzione e a `scripts/test.ps1` (lo esegue già `dotnet test` sulla soluzione). Riusa `tests/Underdome.Server.Tests/Support/UnderdomeServerFactory.cs` come file collegato (`<Compile Include=… Link=…>`); se ha dipendenze interne a quel progetto, se ne fa una copia ridotta nello stesso percorso logico, annotandolo nel rapporto. I test usano `IHubConnectionFactory` con il trasporto di `TestServer` e `FakeTimeProvider`.

## 6. Criteri di accettazione

1. Al primo collegamento l'agente manda `Hello` con i dati del journal e riceve la configurazione; la postazione è `Online` sul server. [AG-02]
2. Eventi accodati mentre il server non c'è vengono inviati al collegamento, in ordine, una sola volta; un lotto rimandato dopo una disconnessione non crea duplicati sul server. [TR-04, AG-02]
3. Dopo una disconnessione l'agente si ricollega da solo con gli intervalli configurati e rimanda `Hello`; durante la disconnessione lo stato locale non cambia. [AG-02]
4. Gli eventi hanno l'orario corretto con lo scarto del server. [TR-04]
5. Avvio pulito → `AgentStarted`; avvio dopo crash → `AgentRestarted`; con sessione aperta e silenzio oltre la soglia → `GapDetected` con `From = LastAliveAt`; senza sessione → `Cleaning` e pulizia (mai `Ready` senza pulizia riuscita). [D-26, TR-06, CV-02]
6. Con un `EnterMaintenance` in attesa e nessuna sessione l'avvio va in `Maintenance`; con sessione aperta vince la sessione. [D-21, D-26]
7. Heartbeat all'intervallo del server con stato, CPU in `decimal` e memoria. [AG-04]
8. Il collegamento rifiuta un server con certificato di un'altra CA e non manda il token in query string. [SC-13]
9. Gli avvisi offline arrivano al collegamento, una sola volta per `AlertId`. [AG-04, PN-05]
10. Il test di architettura ammette solo il client SignalR tra gli assembly `Microsoft.AspNetCore*`. [D-03]

## 7. Casi di test

### Automatici (PC di sviluppo)

`T0` = 2026-12-14T15:00:00Z.

| Criterio | Tipo | Input | Atteso |
| --- | --- | --- | --- |
| 1 | xUnit integrazione `ServerLinkTests` | agente registrato con codice reale sul server in memoria | `Hello` ricevuto, `ServerLastSequence` 0, presenza `Online`. Trait `AG-02` |
| 2 | xUnit | 3 eventi accodati prima del collegamento; collegamento; poi fabbrica del server ricreata sullo stesso database e nuovo collegamento | `Ack` 3; nessun evento duplicato in `SessionEvents`/`StationStateEvents`; `Outbox` vuota. Trait `TR-04` |
| 3 | xUnit | connessione interrotta dal server (`Abort`); evento accodato durante l'interruzione | nuovo `Hello` entro gli intervalli (`FakeTimeProvider` + politica di riprova), evento consegnato; stato locale invariato durante l'interruzione. Trait `AG-02` |
| 4 | xUnit | `ServerTime` = ora locale + 90 s | `OccurredAt` degli eventi = ora locale + 90 s; avviso `clock-skew`. Trait `TR-04` |
| 5 | xUnit `BootSequenceTests` (journal reale in cartella temporanea, `IServerLink` finto) | (a) `CleanShutdown = 1`; (b) stato `InGame`, `LastAliveAt` = T0, avvio a T0+10m; (c) stato `Ready`, nessuna sessione | (a) `AgentStarted`; (b) `AgentRestarted`, `GapDetected(T0, T0+10m)`, `BootCompletedInGame`; (c) `AgentRestarted`, `BootCompletedNoSession`, stato `Cleaning`, pulizia provvisoria fallita → `CleanupFailed`, mai `Ready`. Trait `D-26`, `TR-06`, `CV-02` |
| 5 | xUnit | stato `InGame`, `LastAliveAt` = 20 s prima dell'avvio | nessun `GapDetected`. Trait `TR-06` |
| 5 | xUnit integrazione | server con postazione `Off`, journal non pulito | `AgentRestarted` rifiutato, `AgentStarted` accettato, stato finale coerente con il server. Trait `D-26` |
| 6 | xUnit | `PendingCommands` con `EnterMaintenance`, senza sessione; stesso con sessione aperta | `BootCompletedMaintenance`; `BootCompletedSessionOpen`. Trait `D-21`, `D-26` |
| 7 | xUnit | `HeartbeatIntervalSeconds = 10`, 35 s di `FakeTimeProvider` | 3 heartbeat, `AgentCpuPercent` `decimal`, nessun `double` nel calcolo (ispezione). Trait `AG-04` |
| 8 | xUnit integrazione Kestrel HTTPS reale (come `QaFakeAgentProcessTests`) | server con la sua CA; agente con la CA giusta, poi con un'altra CA | collegato; poi nessun collegamento ed `Error` registrato. Trait `SC-13` |
| 8 | xUnit | richiesta intercettata nel trasporto di test | intestazione `Authorization: Bearer`, nessun `access_token` nell'URL. Trait `SC-13` |
| 9 | xUnit | 2 avvisi creati offline; collegamento; ricollegamento | 2 avvisi sul server, nessun duplicato. Trait `PN-05` |
| 10 | xUnit | `ArchitectureTests` | verdi. Trait `D-03` |

### Collaudo sul PC pilota (con l'utente, dopo 046)

1. Cavo di rete staccato 2 minuti durante una sessione: il pannello mostra `Offline`, poi `Online` entro ~30 s dal riattacco; nessun evento perso (pilot-pc-checklist, AG-02, TR-04).
2. Spegnimento brusco (tasto di alimentazione) con sessione aperta: alla riaccensione il pannello mostra l'avviso di buco (`SessionGap`) con orari plausibili (TR-06).
3. Riavvio del servizio (`Restart-Service`) durante una sessione: nessun buco se sotto i 30 s.

## 8. Vincoli e rischi

- **Server autorità**: l'agente adotta lo stato del server dopo `Hello`; non "vince" mai sul server per sessione o stato.
- **Pulizia provvisoria che fallisce**: fino al piano 038 una postazione che si avvia senza sessione va in `Blocked`. Voluto: CV-02 e SC-10 vietano `Ready` senza pulizia.
- **Ordine dei piani**: senza 035 `ServerState`/`OpenSession` arrivano con i valori provvisori del 034; la logica deve funzionare anche senza (ricadendo sulle regole di 5.6 punto 7).
- **NF-03**: un solo `HubConnection`, timer poco frequenti, nessun polling stretto.
- Anticheat: nessun impatto.
- Revisione `security-reviewer`: sì (rete, TLS, token, riconciliazione).

## 9. Fuori ambito

- Esecuzione reale dei comandi e pulizia (038), catalogo (039), shell e pipe (040–042), processi (044), spegnimento ordinato e `CleanShutdown` (045).

## 10. Domande decise

Nessuna specifica di questo piano. Dipende dalle risposte a Q70 (piano 036) e Q72 (piano 034).

## 11. Stato

`approvato` (2026-12-15). L'utente ha approvato in blocco tutte le proposte consigliate delle domande aperte Q61–Q77.

`implementato` (2026-12-15, `windows-agent-engineer`). `dotnet build Underdome.sln -c Debug`: 0 avvisi, 0 errori; `dotnet test Underdome.sln`: Domain 731, Agent 61, Agent.IntegrationTests 8 (nuovo), Server 1130, tutti verdi (integrazione ripetuta 4 volte senza instabilità).

Note e scostamenti:
- **Struttura**: `ServerLink` gestisce solo il collegamento (ciclo con `ReconnectPolicy` su `TimeProvider`, un `HubConnection` alla volta, nuovo `Hello` a ogni collegamento); la riconciliazione di `Hello` sta in `HelloReconciler` (testabile senza SignalR). Gli avvisi passano da una coda (`AlertQueue`, `IAlertReporter`) inviata da `AlertSender`; i comandi da `CommandDispatcher`, che aspetta la fine dell'avvio. `BootState` è separato da `BootSequence` per evitare una dipendenza circolare nel contenitore.
- **Rifiuto del trigger d'avvio (5.6 punto 7)**: la sequenza attende la conferma dell'evento d'avvio (`IEventDelivery`, alimentato da `OutboxSender`) prima di decidere `BootCompleted*`; se rifiutato riprova una volta con l'altro trigger, poi adotta lo stato del server. Prima di eseguire i comandi in attesa aspetta anche la conferma di `BootCompleted*`, così un `EnterMaintenance` rifiutato con `not-supported` non invalida `BootCompletedMaintenance` sul server.
- **Adozione dello stato del server dopo `Hello`**: solo a fine avvio e solo se la coda è vuota (altrimenti si tornerebbe indietro prima che il server applichi gli eventi locali); se il server non ha sessioni e il journal sì, la sessione locale resta (5.4 punto 3).
- **Pulizia provvisoria**: accoda `CleanupStarted` e `CleanupFailed("cleanup-not-implemented")`, stato `Blocked`, `CleanupPending = 1`, avviso `CleanupFailed`. Comandi provvisori: `Rejected/not-supported`.
- **`unsupported-protocol`**: `Error` (EventId 1205) e nuovo tentativo al ritmo più lento; nessun avviso accodato (non arriverebbe al server e riempirebbe la coda a ogni tentativo).
- **Token rifiutato** (`401` nell'handshake): riconosciuto da `HttpRequestException.StatusCode` o dal messaggio `'401'` di `WebSocketException`; `Error` 1204 e tentativi ogni 30 s. Non coperto da un test d'integrazione (solo unitario sul riconoscimento): da provare sul pilota revocando il token.
- **Test d'integrazione**: `UnderdomeServerFactory`, `TimerTimeProvider` e `AgentTestHost` del server sono file collegati (nessuna copia). Al posto di `FakeTimeProvider` si usa il `TimerTimeProvider` già esistente (nessun pacchetto nuovo), condiviso tra server e agente. Il caso "fabbrica del server ricreata sullo stesso database" (criterio 2) è sostituito da: eventi accodati offline, consegna, poi **rinvio dello stesso lotto** sulla connessione e verifica che il server non crei duplicati (la fabbrica cancella la cartella dati al Dispose e non si può riaprire lo stesso database). Il trasporto `TestServer` imita quello WebSocket del client .NET (token dall'`AccessTokenProvider` nell'intestazione); la prova sul trasporto vero è il test Kestrel HTTPS (`KestrelTlsTests`: registrazione e collegamento con la CA giusta; con un'altra CA nessun collegamento ed `Error` 1207).
- **`Program.cs`** dell'agente è ora una classe `Underdome.Agent.Program` con `Main` (non istruzioni di primo livello), per non collidere con il `Program` del server nel progetto d'integrazione che referenzia entrambi.
- Test di architettura: ammessi solo i 7 assembly del client SignalR tra i `Microsoft.AspNetCore*`, verificati sia sui riferimenti dell'assembly sia sui file nella cartella di output.

File toccati:
- Creati: `src/Underdome.Agent/Lifecycle/{AgentClock,LocalStateStore,ServerDataStore,BootSequence,ProvisionalServices}.cs`, `Connection/{IServerLink,ServerLink,HelloReconciler,HubConnectionFactory,OutboxSender,EventDelivery,HeartbeatSender,AlertReporter,AlertSender,CommandDispatcher,WakeSignal,AgentHttpClient}.cs`; test: `tests/Underdome.Agent.Tests/Support/LinkFakes.cs`, `Lifecycle/BootSequenceTests.cs`, `Connection/ConnectionUnitTests.cs`; nuovo progetto `tests/Underdome.Agent.IntegrationTests/` (`Underdome.Agent.IntegrationTests.csproj`, `packages.lock.json`, `Support/AgentHarness.cs`, `ServerLinkTests.cs`, `KestrelTlsTests.cs`).
- Modificati: `src/Underdome.Agent/Program.cs`, `Underdome.Agent.csproj` (+ `Microsoft.AspNetCore.SignalR.Client`), `packages.lock.json`, `appsettings.json` (sezioni `Reconnect`, `Clock`, `Boot`, `Outbox`, `Alerts`, `Journal:GapThresholdSeconds`), `Configuration/AgentOptions.cs`, `AgentOptionsValidator.cs`, `Hosting/AgentHostBuilder.cs`, `Hosting/AgentLog.cs`; `Underdome.sln`; `tests/Underdome.Agent.Tests/ArchitectureTests.cs`, `Underdome.Agent.Tests.csproj` (collegato `TimerTimeProvider.cs`).

`testato` (2026-12-18, `qa-engineer`). Verifica indipendente dal piano: criteri 1–3 `ServerLinkTests` (Hello, eventi offline in ordine una volta, lotto rimandato senza duplicati, `Abort` → nuovo Hello e stato invariato); 4 `ConnectionUnitTests.Hello_ServerNinetySecondsAhead_…`; 5–6 `BootSequenceTests` e `ServerLinkTests.ServerOff_JournalNotClean_…`; 7 `Heartbeat_TenSecondsFor35Seconds_…`; 8 `KestrelTlsTests` e `Handshake_TokenInAuthorizationHeaderNeverInUrl`; 9 `AlertsCreatedOffline_ArriveOnceAfterConnectAndReconnect`; 10 `ArchitectureTests`.

- Scostamento del caso 2 (rinvio dello stesso lotto invece della fabbrica ricreata) equivalente per TR-04. Rifiuto del token (401) coperto solo da test unitario: resta da provare sul pilota revocando il token.
- Suite: `./scripts/ci.ps1` verde (build Release 0 avvisi; xUnit 2 450 passati, 0 falliti, 1 saltato [`PublishedStation_HasOnlyAllowedNativeBinaries_AndNoDrivers`, senza `artifacts/station`]: Domain 740, Agent 303, Agent.IntegrationTests 19, Shell 126, Server 1 262; Vitest 400 [design-system 90, client-ui 65, panel 245]; Pester 202, 0 falliti; PSScriptAnalyzer pulito); `dotnet test Underdome.sln` ripetuto 5 volte di fila: 5 su 5 verdi, ognuna con 2 450 passati, 0 falliti, 1 saltato.
- Da collaudare sul PC pilota: guida `docs/guides/pilot-m4-agent-shell.md` §12 (esiti in `docs/06-collaudo-pilota.md`): voce 2 (cavo staccato 2 min) e i passi 2–3 del piano (spegnimento brusco con sessione → `SessionGap`; `Restart-Service` < 30 s senza buco); revoca del token → `Error` 1204 e tentativi ogni 30 s.

**Stato finale: `chiuso` (2026-12-29).** M4 chiusa: QA verificato, revisione di sicurezza approvata con riserve (rilievi rimandati a M6 in `docs/02-piano-di-lavoro.md`), prova generale tablet + PC di Max riuscita (`docs/06-collaudo-pilota.md`).
