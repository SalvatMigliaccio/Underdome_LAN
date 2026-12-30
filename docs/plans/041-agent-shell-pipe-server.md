# 041 – Agente: named pipe verso la shell, verifica del chiamante, smistamento dei messaggi e stima del tempo

## 1. Obiettivo

Aprire nell'agente la named pipe della shell con l'ACL di §5, accettare solo la shell vera nella sessione del cliente, leggere e scrivere i messaggi a elenco chiuso del piano 034, smistarli verso le azioni dell'agente e mandare alla shell stato, catalogo, messaggi del gestore e la stima di tempo e importo ogni secondo.

## 2. Requisiti

- Milestone: **M4**, casella 2 (protocollo shell↔agente).
- **SC-01** (la shell non ha privilegi: ogni azione passa da un elenco chiuso validato dall'agente), **AG-07** (la shell non passa mai comandi o percorsi), **AG-03**/**AG-04** (messaggi del gestore, stato), **TR-07** (tempo e importo maturato visibili al cliente), **TR-01**, **D-23** (stima con valori congelati), **CV-03**, **FE-09**, **FE-10** (catalogo filtrato), **NF-03**, **NF-09**.
- Progettazione: `docs/04-progettazione-tecnica.md` §5 (come aggiornato dal 034).

## 3. Lato

**Postazione**: `src/Underdome.Agent`, test in `tests/Underdome.Agent.Tests` e `tests/Underdome.Agent.IntegrationTests`.

## 4. Implementatore

**`windows-agent-engineer`**. Dipende da **038** (azioni del cliente, `IShellNotifier`), **039** (catalogo per la shell, SID del cliente) e **040** (sessione del cliente, elenco processi).

## 5. Progettazione

### 5.1 Server della pipe (`Pipes/ShellPipeServer.cs`, `BackgroundService`)

- Nome da `Agent:Pipe:Name` (predefinito `Underdome.Shell`, NF-09).
- Creazione con `NamedPipeServerStreamAcl.Create(name, InOut, maxNumberOfServerInstances: 1, Byte, Asynchronous | FirstPipeInstance, …, pipeSecurity)`. `FirstPipeInstance` impedisce che un processo del cliente occupi il nome prima dell'agente: se fallisce → `ReportAlert(AgentError, "pipe-squatted")` e nuovo tentativo ogni 5 s.
- ACL (§5): `SYSTEM` controllo completo; **SID del cliente** lettura/scrittura (`ReadWrite`, senza `CreateNewInstance`); **nega** tutto a `NT AUTHORITY\NETWORK` (`S-1-5-2`); nessun altro. In `CurrentUser` il SID è quello dell'utente corrente.
- Una connessione alla volta; dopo la disconnessione la pipe si ricrea.

### 5.2 Verifica del chiamante (`Pipes/PipeClientVerifier.cs`)

Appena connesso, prima di leggere messaggi:
1. `GetNamedPipeClientProcessId` → pid.
2. Percorso dell'immagine (`IProcessSnapshot.TryGetImagePath`, 040) **uguale** ad `Agent:Shell:ExecutablePath`.
3. `ProcessIdToSessionId(pid)` = sessione del cliente corrente (040).
4. Utente del token del processo (`OpenProcessToken(TOKEN_QUERY)` + `GetTokenInformation(TokenUser)`) = SID del cliente.
Un controllo fallito → disconnessione, `Warning` con il motivo (mai il contenuto dei messaggi) e avviso `pipe-client-rejected` al più una volta al minuto.

### 5.3 Formato (`Pipes/PipeFraming.cs`)

- Prefisso di lunghezza di 4 byte **little-endian**, lunghezza 1..`ShellProtocol.MaxMessageBytes`; fuori intervallo → violazione, disconnessione.
- JSON UTF-8 deserializzato in `ShellMessage` (034). Tipo sconosciuto, JSON non valido, o tipo non ammesso in ingresso (qualunque tipo agente→shell, `shellInfo`) → messaggio scartato e registrato; più di 5 scarti in 60 s → disconnessione.
- Verificato contro le fixture d'oro `tests/fixtures/shell-protocol/` (034).

### 5.4 Stretta di mano e smistamento (`Pipes/ShellRequestRouter.cs`)

- Il primo messaggio deve essere `shellHello` entro `Agent:Pipe:HelloTimeoutSeconds` (5) con `ProtocolVersion = ShellProtocol.Version`; altrimenti `RequestResult(Rejected, protocol-mismatch)` e disconnessione. Dopo la stretta di mano l'agente manda subito `stateChanged`, `connectivityChanged` e, se presente, il `showMessage` in attesa.
- Limite di `Agent:Pipe:MaxRequestsPerSecond` (20) richieste al secondo: oltre → `RequestResult(Rejected, rate-limited)`.

| Messaggio in ingresso | Destinazione | Risposta |
| --- | --- | --- |
| `getSnapshot` | `SnapshotBuilder` (5.5) | `snapshot` |
| `requestAccess`, `cancelAccessRequest`, `endSession`, `callStaff` | `IClientActions` (038) | `result` |
| `launchItem` | `ILaunchService` (044; qui provvisorio: `Rejected`, `not-supported`) | `result` |
| `closeItem` | `IAppCloseService` (045; qui provvisorio: `Rejected`, `not-supported`) | `result` |
| `foregroundReport` | `IForegroundTracker` (044; qui provvisorio: memorizza il pid) | nessuna |
| `closeWindowsDone` | `IAppCloseService` (045) | nessuna |

L'id della voce in `launchItem`/`closeItem` è solo un `Guid`: l'agente cerca comando e matcher **nel proprio catalogo** (AG-07).

### 5.5 Istantanea (`Pipes/SnapshotBuilder.cs`)

`StationSnapshot` con: numero e nome della postazione (`StationConfig` salvata), stato locale, `ServerOnline`, `SessionTick` corrente (5.6) o `null`, tariffa e minimo (della sessione se aperta, altrimenti quelli correnti di `StationConfig`), `AccessRequestStatus`, versione e voci da `ShellCatalogBuilder` (039), messaggio in attesa.

### 5.6 Stima di tempo e importo (`Session/SessionTickProducer.cs`, TR-07)

- Ogni secondo, solo con sessione aperta **e** shell collegata, calcola un `SessionTick` con `SessionEstimator.Estimate` (034):
  - con un `SessionView` del server per la sessione corrente: `effectiveSecondsAtAsOf = view.EffectiveSeconds`, `asOf = view.ServerTime`, `running = view.TimeStartedAt != null && !view.IsPaused`, tariffa e minimo **congelati** della vista (`RateCentsPerHourSnapshot`, `MinimumMinutesSnapshot`), `now = IAgentClock.UtcNow`; `IsEstimate = false`;
  - senza vista del server (offline, sessione ripresa): secondi effettivi dagli eventi locali (`LocalSessionEvents`: primo gioco locale, pause), tariffa e minimo dell'ultima vista nota o, in mancanza, di `StationConfig`; `IsEstimate = true`.
- Il valore è **solo per lo schermo**: non viene mai inviato al server né salvato come importo (TR-02, TR-04).

### 5.7 Notifiche (`Pipes/ShellNotifier.cs`, implementa `IShellNotifier`)

Coda in uscita limitata a 100 messaggi: se la shell è lenta si scartano prima i `sessionTick` vecchi. Tipi: `stateChanged`, `accessRequestChanged`, `showMessage`, `connectivityChanged`, `catalogChanged` (dopo `CatalogUpdated` del 039), `sessionTick`; `launchProgress`, `foregroundChanged` (044); `closeWindows` (045). Shell non collegata → si scartano, tranne il messaggio del gestore (in attesa, 038).

### 5.8 Import nativi ammessi (aggiunti)

`kernel32`: `GetNamedPipeClientProcessId`. (`OpenProcessToken`, `GetTokenInformation`, `ProcessIdToSessionId` già dal 040.)

### 5.9 Eseguibile di prova

Estendere `tests/Underdome.Agent.TestApp` con la modalità `pipe-client <nome>`: si collega, manda `shellHello` e una sequenza di richieste lette da un file, scrive le risposte su un file. Serve all'integrazione in modalità `CurrentUser`.

## 6. Criteri di accettazione

1. La pipe ha esattamente l'ACL di §5 (SYSTEM completo, cliente lettura/scrittura, NETWORK negato) e una sola istanza. [SC-01]
2. Un processo diverso dalla shell, in un'altra sessione o di un altro utente viene disconnesso prima di leggere messaggi, con un avviso limitato nel tempo. [SC-01]
3. Messaggi malformati, troppo grandi, di tipo sconosciuto o di direzione sbagliata sono scartati e registrati; oltre la soglia la connessione si chiude. [SC-01, AG-07]
4. Senza `shellHello` valido entro 5 s la connessione si chiude. [SC-01]
5. Le richieste arrivano alle azioni giuste e ricevono `result`/`snapshot`; l'istantanea non contiene comandi né percorsi. [AG-07, FE-09, FE-10]
6. Con sessione aperta la shell riceve un `sessionTick` al secondo, calcolato con tariffa e minimo congelati; offline la stima continua dagli eventi locali. [TR-07, TR-01, AG-02]
7. Stato, esito della richiesta, connettività e messaggio del gestore arrivano alla shell quando cambiano; il messaggio arriva anche se la shell si collega dopo. [CV-03, AG-03]
8. Una pipe con lo stesso nome già creata da un altro processo impedisce l'avvio della pipe e genera l'avviso `pipe-squatted`. [SC-01]

## 7. Casi di test

### Automatici (PC di sviluppo)

| Criterio | Tipo | Input | Atteso |
| --- | --- | --- | --- |
| 1 | xUnit `ShellPipeServerTests` (`CurrentUser`) | lettura dell'ACL della pipe creata (`GetAccessControl`) | regole come da criterio, nessuna altra voce. Trait `SC-01` |
| 2 | xUnit `PipeClientVerifierTests` (`IProcessSnapshot` e API token finte) | percorso diverso; sessione diversa; SID diverso; tutto giusto | rifiutato ×3 con motivo; accettato. Trait `SC-01` |
| 2 | xUnit integrazione (`TestApp` come client, percorso configurato diverso) | connessione | disconnessione immediata, avviso una sola volta in 2 tentativi. Trait `SC-01` |
| 3 | xUnit `PipeFramingTests` | lunghezza 0; 65 537; JSON non valido; `type` sconosciuto; `stateChanged` in ingresso; 6 scarti in 10 s | scartati e registrati; disconnessione al sesto. Trait `AG-07` |
| 3 | xUnit | tutte le fixture d'oro shell → agente | lette nel tipo atteso |
| 4 | xUnit | nessun messaggio per 5 s; `shellHello` con versione 2 | disconnessione; `result` `Rejected/protocol-mismatch` e disconnessione. Trait `SC-01` |
| 5 | xUnit integrazione (`TestApp` client, percorso configurato = `TestApp`) | `shellHello`, `getSnapshot`, `requestAccess` con server collegato | `snapshot` senza le chiavi `launchCommand`, `launchArguments`, `executableMatchers`; `result` `Accepted`; richiesta visibile sul server. Trait `AG-07`, `FE-10` |
| 6 | xUnit `SessionTickProducerTests` (`FakeTimeProvider`) | vista del server: tempo partito, `EffectiveSeconds` 1 200, tariffa congelata 300, tariffa corrente 500, minimo 30; `now` = `ServerTime` + 10 min | 1 800 s, **150 c** (vale lo snapshot, caso obbligatorio "tariffa cambiata durante la sessione"). Trait `TR-07`, `TR-01` |
| 6 | xUnit | vista con `IsPaused = true` e `now` + 10 min | secondi invariati (TR-05) |
| 6 | xUnit | nessuna vista; primo gioco locale a T0, `now` = T0 + 1 h 40 min, tariffa 400 | `IsEstimate = true`, **667 c** (caso obbligatorio "simulatore con decimali"). Trait `AG-02` |
| 6 | xUnit | nessuna shell collegata | nessun calcolo (NF-03) |
| 7 | xUnit | `ShowMessage` con shell scollegata, poi collegamento | `showMessage` inviato subito dopo la stretta di mano. Trait `AG-03` |
| 7 | xUnit | `DenyAccess(Expired)` | `accessRequestChanged` `Expired`. Trait `CV-03` |
| 8 | xUnit | il test crea prima una pipe con lo stesso nome | avviso `pipe-squatted`, nessuna eccezione non gestita. Trait `SC-01` |

### Collaudo sul PC pilota (con l'utente, dopo 042 e 046)

1. La shell vera si collega; nel registro nessun `pipe-client-rejected`.
2. Con l'utente cliente aprire PowerShell (finché AppLocker, M6, non lo impedisce) ed eseguire un client della pipe di prova: disconnesso con avviso `pipe-client-rejected` sul pannello.
3. Con un secondo utente standard: accesso alla pipe negato.

## 8. Vincoli e rischi

- **La shell non è fidata del tutto**: gira come il cliente, quindi un cliente abile potrebbe imitarla; per questo l'agente accetta solo azioni a elenco chiuso, già ammesse al cliente (richiesta di accesso, avvio di voci del catalogo per id, fine sessione, chiamata dello staff), mai comandi o percorsi (SC-01, AG-07). Il controllo del percorso dell'eseguibile alza l'asticella ma non è la protezione principale: lo sono l'elenco chiuso e, in M6, AppLocker.
- **NF-03**: il calcolo al secondo è leggero e si ferma senza shell collegata.
- **Soldi**: la stima non è mai un importo di conto; nessun `double`.
- Anticheat: nessun impatto (pipe locale, nessun accesso ai giochi).
- Revisione `security-reviewer`: sì (pipe, ACL, verifica del chiamante).

## 9. Fuori ambito

- Lato shell della pipe (042); avvio delle voci e primo piano (044); chiusura delle app (045).

## 10. Domande decise

Nessuna specifica di questo piano. Dipende dalle risposte a Q61 e Q73 (piano 034).

## 11. Stato

`approvato` (2026-12-15). L'utente ha approvato in blocco tutte le proposte consigliate delle domande aperte Q61–Q77.

`implementato` (2026-12-15, `windows-agent-engineer`). `dotnet build Underdome.sln -c Debug`: 0 avvisi, 0 errori; `dotnet test Underdome.sln`: Domain 731, Agent 187 (29 nuovi del 041), Agent.IntegrationTests 16 (2 nuovi), Server 1260, tutti verdi (test dell'agente ripetuti 4 volte senza instabilita'; nessun processo di prova lasciato in esecuzione).

Dove sono i criteri di accettazione:
1. SC-01 – `Pipes/ShellPipeServer.cs` (`ShellPipeSecurity.Build/Create`: `NamedPipeServerStreamAcl.Create` con 1 istanza, `Asynchronous | FirstPipeInstance`; ACL protetta: SYSTEM `FullControl`, cliente `ReadWrite | Synchronize`, `NT AUTHORITY\NETWORK` negato). SID del cliente da `Identity/ClientAccountResolver.cs` (039; in `CurrentUser` l'utente corrente). Test: `ShellPipeServerTests.CreatedPipe_HasExactlyTheAcl_…`.
2. SC-01 – `Pipes/PipeClientVerifier.cs` (percorso dell'immagine = `Agent:Shell:ExecutablePath`, sessione = quella del cliente, SID del token = cliente) prima di leggere qualunque messaggio; rifiuto → `Warning` 1853 col motivo e avviso `pipe-client-rejected` al massimo uno al minuto. Test: `PipeClientVerifierTests`, `ShellPipeServerTests.WrongProcess_…`, integrazione `PipeFlowTests.OtherConfiguredShellPath_…` (TestApp vero, due tentativi, un solo avviso sul server).
3. SC-01, AG-07 – `Pipes/PipeFraming.cs` (prefisso 4 byte LE, 1..65 536, fuori intervallo → disconnessione), `ShellMessageCodec` (opzioni web, campi obbligatori e non nulli, solo i 10 tipi shell → agente), `ShellRequestRouter` (scarti registrati, oltre 5 in 60 s → disconnessione). Test: `PipeProtocolTests` (lunghezze 0 e 65 537, JSON non valido, tipo sconosciuto, direzione sbagliata, campo mancante, `shellHello` ripetuto; disconnessione al sesto scarto; fixture d'oro di `tests/fixtures/shell-protocol/`).
4. SC-01 – `ShellRequestRouter.ReadHelloAsync`: `shellHello` entro `Agent:Pipe:HelloTimeoutSeconds` con `ProtocolVersion = 1`, altrimenti `result Rejected/protocol-mismatch` e disconnessione. Test: `NoHelloFor5Seconds_Disconnected`, `HelloVersion2_…`.
5. AG-07, FE-09, FE-10 – `ShellRequestRouter.DispatchAsync` (tabella di 5.4; `launchItem`/`closeItem` provvisori `Rejected/not-supported`, `foregroundReport` memorizzato), `Pipes/SnapshotBuilder.cs` (catalogo da `ShellCatalogBuilder` del 039, mai comandi/percorsi), limite `Agent:Pipe:MaxRequestsPerSecond`. Test: `ShellRoutingTests.Handshake_…`, `MoreThanMaxRequestsPerSecond_RateLimited`, integrazione `PipeFlowTests.RealShellPath_…` (TestApp vero, richiesta visibile sul server).
6. TR-07, TR-01, AG-02 – `Session/SessionTickProducer.cs`: ogni secondo solo con sessione aperta e shell collegata; con la vista del server `SessionEstimator` con tariffa e minimo congelati, senza vista secondi dagli eventi locali (primo gioco, pause) e tariffa dell'ultima vista della stessa sessione o di `StationConfig`; mai inviata al server ne' salvata. Test: `SessionTickProducerTests` (150 c, pausa, 667 c, nessuna shell = nessun calcolo, un tick al secondo).
7. CV-03, AG-03 – `Pipes/ShellNotifier.cs` (sostituisce `NullShellNotifier`, rimosso): `stateChanged`, `accessRequestChanged`, `showMessage`, `connectivityChanged`, `catalogChanged`, richiesta di `sessionTick`; dopo la stretta di mano `stateChanged`, `connectivityChanged` e il messaggio in attesa (`PendingMessageStore.Take`). Coda limitata a 100 (`ShellOutbox`, scarta prima i `sessionTick`). Test: `ShowMessageWhileDisconnected_…`, `DenyAccessExpired_…`, `CatalogUpdatedAndConnectivity_…`, `Outbox_Full_…`.
8. SC-01 – `FirstPipeInstance` fallita → `Error` 1852, avviso `pipe-squatted`, nuovo tentativo ogni 5 s, nessuna eccezione. Test: `NameAlreadyTaken_PipeSquattedAlert_…`.

Note e scostamenti:
- **Import nativi**: `ProcessIdToSessionId` e `OpenProcessToken`, che il piano dava "gia' dal 040", nel 040 non erano stati importati: aggiunti qui insieme a `GetNamedPipeClientProcessId` (elenco chiuso `NativeApiAllowlist`, tutti in `Interop/`; il token si apre con il solo `TOKEN_QUERY` da un handle `PROCESS_QUERY_LIMITED_INFORMATION`). Eseguiti davvero sul PC di sviluppo in `CurrentUser` dal test d'integrazione.
- **ACL del cliente `ReadWrite | Synchronize`**: `Synchronize` serve a ogni apertura di un client .NET; nessun `CreateNewInstance` (verificato dal test).
- **Pipe riusata, non ricreata**: dopo ogni connessione `Disconnect()` sulla stessa istanza, cosi' il nome non resta mai libero per un altro processo; si ricrea solo se l'istanza non e' piu' utilizzabile.
- **`pipe-squatted`**: un avviso per episodio (non uno ogni 5 s, per non riempire la coda degli avvisi); il log `Error` e' a ogni tentativo.
- **Messaggio oltre 64 KiB verso la shell** (es. catalogo enorme): non inviato, `Error` 1859; per `snapshot` la shell riceve `result Failed`.
- **`not-supported`** non e' tra i codici di `ShellProtocol.ErrorCodes` (contratti non modificati): usato `CommandErrorCodes.NotSupported` dell'agente, solo fino ai piani 044/045.
- **Stima**: in `SessionOpen`/`InGame`; la vista del server conta solo se e' della sessione aperta.
- `TestApp`: modalita' `pipe-client <nome> <richieste> <risposte>`; i test che avviano o uccidono TestApp sono nella stessa collezione xUnit (`ShellSupervisorProcessTests` compreso) per non interferire tra loro.

File toccati:
- Creati: `src/Underdome.Agent/Pipes/{PipeFraming,PipeClientVerifier,ShellServices,ShellNotifier,SnapshotBuilder,ShellRequestRouter,ShellPipeServer}.cs`, `src/Underdome.Agent/Session/SessionTickProducer.cs`; test: `tests/Underdome.Agent.Tests/Support/PipeFakes.cs`, `tests/Underdome.Agent.Tests/Pipes/PipeTests.cs`, `tests/Underdome.Agent.IntegrationTests/PipeFlowTests.cs`.
- Modificati: `src/Underdome.Agent/Interop/{Kernel32,AdvApi32,NativeSessions}.cs`, `Shell/ShellNotifications.cs` (rimosso `NullShellNotifier`), `Hosting/{AgentHostBuilder,AgentLog}.cs`, `Configuration/{AgentOptions,AgentOptionsValidator}.cs` e `appsettings.json` (sezione `Pipe`, gia' aggiunta col 039); test: `NativeApiAllowlist.cs`, `Support/{LinkFakes,AgentTestSupport}.cs`, `tests/Underdome.Agent.IntegrationTests/{Support/AgentHarness.cs,ShellSupervisorProcessTests.cs}`, `tests/Underdome.Agent.TestApp/Program.cs`.

`testato` (2026-12-18, `qa-engineer`). Verifica indipendente dal piano: criteri 1, 2, 8 `ShellPipeServerTests` e `PipeClientVerifierTests`, integrazione `PipeFlowTests.OtherConfiguredShellPath_…`; 3–4 `PipeProtocolTests` (lunghezze, JSON, tipo, direzione, sesto scarto, nessun hello in 5 s, versione 2); 5 `ShellRoutingTests` e `PipeFlowTests.RealShellPath_…`; 6 `SessionTickProducerTests` (150 c con tariffa congelata, pausa, 667 c offline, nessuna shell = nessun calcolo); 7 `ShowMessageWhileDisconnected_…`, `DenyAccessExpired_…`, `CatalogUpdatedAndConnectivity_…`.

- Correzione di qa al test `SessionTickProducerTests.ShellConnected_OneTickPerSecond_NeverSentToServer`: con la suite in parallelo il primo `Advance` poteva arrivare prima che il timer periodico esistesse (un secondo perso, 2 invece di 3). Ora attende il timer e, dopo ogni secondo simulato, la stima corrispondente; asserzioni invariate.
- Suite: `./scripts/ci.ps1` verde (build Release 0 avvisi; xUnit 2 450 passati, 0 falliti, 1 saltato [`PublishedStation_HasOnlyAllowedNativeBinaries_AndNoDrivers`, senza `artifacts/station`]: Domain 740, Agent 303, Agent.IntegrationTests 19, Shell 126, Server 1 262; Vitest 400 [design-system 90, client-ui 65, panel 245]; Pester 202, 0 falliti; PSScriptAnalyzer pulito); `dotnet test Underdome.sln` ripetuto 5 volte di fila: 5 su 5 verdi, ognuna con 2 450 passati, 0 falliti, 1 saltato.
- Da collaudare sul PC pilota: guida `docs/guides/pilot-m4-agent-shell.md` §12 (esiti in `docs/06-collaudo-pilota.md`): voce 6 (client estraneo → `pipe-client-rejected`; secondo utente standard: accesso negato) e il passo 1 del piano (shell vera collegata, nessun `pipe-client-rejected`).

**Stato finale: `chiuso` (2026-12-29).** M4 chiusa: QA verificato, revisione di sicurezza approvata con riserve (rilievi rimandati a M6 in `docs/02-piano-di-lavoro.md`), prova generale tablet + PC di Max riuscita (`docs/06-collaudo-pilota.md`).
