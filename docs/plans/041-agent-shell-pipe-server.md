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
