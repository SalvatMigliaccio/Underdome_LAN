# 038 – Agente: esecuzione dei comandi, sessione locale, azioni del cliente e percorso di pulizia

## 1. Obiettivo

Far eseguire all'agente i comandi del server in modo idempotente (con scadenza e validazione dello stato), tenere nel journal la sessione locale (accesso, pausa, chiusura) e offrire le azioni del cliente che arriveranno dalla shell (richiesta di accesso, annullamento, fine sessione, chiamata dello staff). Introdurre il **percorso di pulizia** a passi, che in M4 non dichiara mai riuscita una pulizia incompleta senza un consenso esplicito in configurazione.

## 2. Requisiti

- Milestone: **M4**, casella 1 (comandi, segnalazioni).
- **AG-03** (concedi accesso, blocca, termina sessione, entra in manutenzione, mostra messaggio; spegni e riavvia nel 045), **AG-04** (esito della pulizia, problemi), **AG-05** (solo la struttura del percorso di pulizia: il profilo usa-e-getta è M6), **CV-01**, **CV-02**, **CV-03** (esito della richiesta mostrato), **SC-10** (pulizia fallita → niente Pronta), **TR-04**, **TR-05** (pausa), **PN-05** (chiamata dello staff), **D-08**, **D-19**, **D-22**, **D-27**, **D-28**.

## 3. Lato

**Postazione**: `src/Underdome.Agent`, test in `tests/Underdome.Agent.Tests` e `tests/Underdome.Agent.IntegrationTests`.

## 4. Implementatore

**`windows-agent-engineer`**. Dipende da **037**.

## 5. Progettazione

### 5.1 Processore dei comandi (`Commands/CommandProcessor.cs`, `ICommandProcessor`)

Un comando alla volta (coda interna), per ogni `CommandEnvelope`:
1. **Idempotenza**: esito già nel journal → rimanda lo stesso `CommandResult`, non riesegue (§4).
2. **Scadenza**: `ExpiresAt < IAgentClock.UtcNow` → `Expired`.
3. **Payload**: tipo di payload diverso da quello atteso per il `CommandType` (tabella 5.2) → `Rejected`, `ErrorCode = malformed`.
4. **Gestore**: `ICommandHandler` registrato per il tipo; nessun gestore → `Rejected`, `not-supported` (spegni, riavvia e chiudi app arrivano nel 045).
5. **Esecuzione** → `Succeeded` o `Failed(errorCode)`; eccezione imprevista → `Failed`, `agent-error`, `Error` nel log (mai dettagli nel `ErrorCode`).
6. Esito nel journal (stessa transazione del cambio di stato locale quando c'è) e `CommandResult` sull'hub; se offline l'esito resta nel journal e il server riconsegna il comando al `Hello` successivo (punto 1).

`ErrorCode` sempre da un elenco di costanti (`Commands/CommandErrorCodes.cs`), `[a-z0-9-]`, ≤ 64 caratteri.

### 5.2 Gestori in questo piano

Due famiglie, secondo come il server applica lo stato (piani 011, 012):

**A. Comandi che il server ha già applicato** (emessi dal servizio di sessione): l'agente si **allinea**. Prova il trigger locale; se la macchina a stati lo rifiuta, adotta comunque lo stato atteso con `Warning` (il server è l'autorità). Esito `Succeeded` salvo payload non valido.

| Comando | Payload | Effetto locale |
| --- | --- | --- |
| `GrantAccess` | `GrantAccessPayload` | trigger `AccessAccepted` → `SessionOpen`; `OpenSessionId`, `SessionOpenedAt` = ora, tempo non partito, `AccessRequestStatus = Accepted` |
| `DenyAccess` | `DenyAccessPayload` | `AccessRejected`/`AccessExpired` → `Ready`; `AccessRequestStatus = Rejected`/`Expired` (CV-03) |
| `OpenSession` | `SessionPayload` | `SessionOpened` → `SessionOpen` |
| `EndSession` | `SessionPayload` | `SessionEnded` → `Closing`; chiede la chiusura delle app del cliente a `IClientAppCloser` (implementato nel 045; qui un'implementazione provvisoria che non fa nulla e lo registra) |
| `PauseSession` / `ResumeSession` | `SessionPayload` | `IsPaused`; evento locale `Paused`/`Resumed` in `LocalSessionEvents` per la stima offline (TR-05) |
| `BeginCleanup` | `SessionPayload` | `BillSettled` → `Cleaning`; avvia la pulizia (5.4) dopo aver risposto `Succeeded` (D-19, D-27) |

Sessione del payload diversa da quella locale → si adotta quella del payload, con `Warning`.

**B. Comandi che il server applica solo a `Succeeded`**: l'agente **valida** lo stato locale; stato non ammesso → `Rejected`, `not-allowed-in-state`.

| Comando | Stati ammessi | Effetto |
| --- | --- | --- |
| `Lock` (D-28) | `Ready`, `AccessRequested` | da `AccessRequested`: `Ready`, `AccessRequestStatus = Rejected`; la shell torna alla schermata di blocco |
| `ShowMessage` | tutti tranne `Off` | testo (max 500, senza caratteri di controllo: altrimenti `Rejected`) consegnato alla shell tramite `IShellNotifier` (041); se la shell non è collegata resta in attesa come `PendingMessage` per 5 minuti (`Agent:Messages:PendingTtlMinutes`) |
| `EnterMaintenance` | `Ready`, `Blocked` | `Maintenance`; in M4 nessun lavoro di aggiornamento (Fase 2): la shell mostra "Postazione in aggiornamento" |
| `ExitMaintenance` | `Maintenance` | accoda `MaintenanceCompleted` → `Cleaning`, poi pulizia |
| `RetryCleanup` (D-22) | `Blocked` | `Cleaning`, poi pulizia |

### 5.3 Azioni del cliente (`Session/ClientActions.cs`, `IClientActions`)

Usate dalla pipe nel piano 041. Ogni azione restituisce `ShellRequestOutcome` + codice (034):

| Azione | Condizioni | Effetto |
| --- | --- | --- |
| `RequestAccessAsync` | stato `Ready`, server `Online` (altrimenti `server-offline`: la richiesta non arriverebbe al gestore) | evento `AccessRequested`; stato `AccessRequested`; `AccessRequestStatus = Pending` |
| `CancelAccessRequestAsync` | stato `AccessRequested` | evento `AccessCancelled`; `Ready`; `Cancelled` |
| `EndSessionAsync` | `SessionOpen` o `InGame` (anche offline: si accoda) | evento `CloseRequested(SessionId)`; `Closing`; chiusura delle app (`IClientAppCloser`) |
| `CallStaffAsync` | qualunque stato tranne `Off`; al massimo una ogni `Agent:StaffCall:MinIntervalSeconds` (30) → altrimenti `rate-limited` | `ReportAlert(StaffCall)` (coda offline del 037) |

### 5.4 Percorso di pulizia (`Cleanup/CleanupRunner.cs`, `ICleanupRunner`)

- Un solo percorso alla volta. All'inizio: `CleanupPending = 1` nel journal, evento `CleanupStarted`.
- Passi `ICleanupStep` in ordine da `Agent:Cleanup:Steps` (elenco di nomi; nome sconosciuto → configurazione non valida, codice 3 all'avvio). Ogni passo ha un tempo massimo `Agent:Cleanup:StepTimeoutSeconds` (60); superato → fallimento `step-timeout`.
- Passi disponibili dopo questo piano: nessuno di pulizia vera. Il 045 aggiunge `CloseClientApplications`; M6 aggiunge profilo e launcher.
- **Consenso esplicito (Q69)**: se `Agent:Cleanup:PartialCleanupAcknowledged` è `false` (predefinito), il percorso termina con `CleanupFailed("cleanup-incomplete")` anche se i passi riescono → `Blocked` e avviso al gestore. Con `true` (solo da `appsettings.Local.json` sul PC di sviluppo o sul PC pilota, mai nei file versionati) → `CleanupSucceeded` → `Ready`.
- Passo fallito → `CleanupFailed(codice del passo)` + `ReportAlert(CleanupFailed)` → `Blocked` (SC-10).
- A fine percorso: `CleanupPending = 0`; con successo si azzerano sessione, pausa e `AccessRequestStatus`.
- Riavvio a metà pulizia: `CleanupPending = 1` → all'avvio `AgentRestarted` → `BootCompletedNoSession` → si ripete (CV-02, già nel 037). Sostituisce l'implementazione provvisoria del 037.

### 5.5 Notifiche verso la shell

`Shell/IShellNotifier.cs` (interfaccia; implementazione nel 041, qui una che scarta e registra a livello `Debug`): `StateChanged`, `AccessRequestChanged`, `ShowMessage`, `SessionTick` richiesto. Tutti i cambi di stato del 5.2–5.4 la chiamano.

## 6. Criteri di accettazione

1. Un comando ripetuto con lo stesso `CommandId` non viene rieseguito e restituisce lo stesso esito; uno scaduto è `Expired`; uno con payload sbagliato è `Rejected`. [AG-03]
2. I comandi della famiglia A allineano lo stato locale anche se la macchina a stati locale li rifiuterebbe, con un avviso nel log. [AG-03, CV-01]
3. I comandi della famiglia B fuori dagli stati ammessi sono `Rejected` con `not-allowed-in-state`. [AG-03, D-28, D-22]
4. Richiesta di accesso, rifiuto, scadenza e annullamento producono gli eventi giusti e aggiornano `AccessRequestStatus`; senza server la richiesta è rifiutata con `server-offline`. [D-08, CV-03]
5. La fine sessione chiesta dal cliente manda `CloseRequested` anche offline (in coda) e porta in `Closing`. [AG-02, TR-04]
6. La chiamata dello staff crea un solo avviso ed è limitata nel tempo. [PN-05]
7. Con `PartialCleanupAcknowledged = false` nessuna pulizia porta a `Ready`: esito `CleanupFailed("cleanup-incomplete")`, `Blocked`, avviso. Con `true` e passi riusciti → `Ready`. Un passo fallito o oltre il tempo → `Blocked` con il codice del passo. [SC-10, CV-02]
8. Un riavvio durante la pulizia la ripete prima di `Ready`. [CV-02]
9. Pausa e ripresa sono registrate localmente per la stima. [TR-05]

## 7. Casi di test

### Automatici (PC di sviluppo)

| Criterio | Tipo | Input | Atteso |
| --- | --- | --- | --- |
| 1 | xUnit `CommandProcessorTests` (journal reale, hub finto) | `ShowMessage` due volte con lo stesso id; `Lock` con `ExpiresAt` passato; `GrantAccess` con `SessionPayload` | un solo messaggio alla shell e due `CommandResult(Succeeded)`; `Expired`; `Rejected/malformed`. Trait `AG-03` |
| 1 | xUnit | `Shutdown` prima del piano 045 | `Rejected/not-supported` |
| 2 | xUnit | stato locale `Ready`, arriva `GrantAccess` (evento `AccessRequested` perso) | stato `SessionOpen`, `Warning` registrato, `Succeeded`. Trait `CV-01` |
| 3 | xUnit `[Theory]` | `Lock` in `InGame`; `RetryCleanup` in `Ready`; `ExitMaintenance` in `Ready`; `EnterMaintenance` in `SessionOpen` | `Rejected/not-allowed-in-state`. Trait `D-28`, `D-22` |
| 4 | xUnit integrazione (server in memoria) | `RequestAccess` → il gestore rifiuta dal servizio di sessione; poi nuova richiesta che scade (`FakeTimeProvider` + 301 s); poi `CancelAccessRequest` | `AccessRequestStatus` `Rejected`, `Expired`, `Cancelled`; stato server e locale `Ready`. Trait `CV-03`, `D-08` |
| 4 | xUnit | `RequestAccess` con server scollegato | `Rejected/server-offline`, nessun evento accodato |
| 5 | xUnit | sessione aperta, server scollegato, `EndSession` del cliente, poi collegamento | evento `CloseRequested` consegnato, conto calcolato sul server. Trait `TR-04` |
| 6 | xUnit | `CallStaff` due volte in 10 s | un avviso, secondo `rate-limited`. Trait `PN-05` |
| 7 | xUnit `CleanupRunnerTests` | (a) passi vuoti, consenso `false`; (b) consenso `true`; (c) passo finto che fallisce con `x-failed`; (d) passo che dura oltre il tempo | (a) `CleanupFailed(cleanup-incomplete)` + avviso + `Blocked`; (b) `CleanupSucceeded` + `Ready`; (c) `CleanupFailed(x-failed)`; (d) `CleanupFailed(step-timeout)`. Trait `SC-10` |
| 7 | xUnit integrazione | flusso completo: `RequestAccess` → accettazione → `EndSession` cliente → gestore chiude il conto "Da pagare dopo" → `BeginCleanup` → pulizia con consenso `true` | stati server: `AccessRequested` → `SessionOpen` → `Closing` → `Cleaning` → `Ready`; conto **150 c** (nessun gioco, caso obbligatorio `billing-rules`). Trait `D-19`, `TR-02` |
| 8 | xUnit | `CleanupPending = 1` nel journal, riavvio simulato | `AgentRestarted` → `BootCompletedNoSession` → nuova pulizia. Trait `CV-02` |
| 9 | xUnit | `PauseSession` e `ResumeSession` | `LocalSessionEvents` con `Paused`/`Resumed`, `IsPaused` coerente. Trait `TR-05` |

### Collaudo sul PC pilota (con l'utente, dopo 046 e 042)

1. Dal pannello: richiesta di accesso dalla postazione, accettazione, "Termina sessione", "Chiudi conto": la postazione passa da `Blocked` (consenso assente) a `Ready` solo con il consenso impostato in `appsettings.Local.json` sul pilota.
2. "Invia messaggio" dal pannello: compare sulla postazione (dopo il 043).

## 8. Vincoli e rischi

- **Pulizia incompleta in M4**: finché non c'è M6 la pulizia non cancella account né profilo. Il consenso esplicito evita che una postazione vera torni `Ready` con gli account di un cliente dentro per una configurazione dimenticata (SC-06, SC-10). Sul PC pilota in M4 si usano solo account di prova.
- **Allineamento al server**: la famiglia A non rifiuta mai per stato locale, altrimenti agente e server divergerebbero; ogni allineamento forzato è registrato.
- **Segreti**: il testo dei messaggi del gestore non contiene segreti ma va comunque registrato solo per lunghezza, non per contenuto.
- Anticheat: nessun impatto.
- Revisione `security-reviewer`: sì (comandi, stati, pulizia).

## 9. Fuori ambito

- `CloseApp`, `Shutdown`, `Restart` e il passo `CloseClientApplications` (045).
- Profilo usa-e-getta, pulizia dei launcher, uscita dagli account (M6, SC-06, SC-07, AG-05).
- Lavoro di manutenzione e aggiornamenti (Fase 2, MN-*).

## 10. Domande decise

| # | Domanda | Proposta consigliata | Alternative |
| --- | --- | --- | --- |
| Q69 | **Pulizia in M4.** La pulizia vera (profilo Windows usa-e-getta, uscita dai launcher) è M6. In M4 l'agente deve comunque passare da Pulizia prima di Pronta (CV-02). Cosa fa nel frattempo? | Il percorso di pulizia esiste ma, finché non ci sono i passi di M6, **fallisce** (postazione `Bloccata` con avviso) a meno che in configurazione locale non ci sia `Agent:Cleanup:PartialCleanupAcknowledged = true`, da impostare solo sul PC di sviluppo e sul PC pilota (con account di prova). In M4 l'unico passo vero è la chiusura delle applicazioni del cliente (piano 045). | (B) In M4 la pulizia riesce sempre dopo aver chiuso le applicazioni, senza consenso (più comodo, ma una postazione installata per errore tornerebbe Pronta con gli account del cliente). (C) Spostare tutta la pulizia (anche la chiusura delle app) in M6 e tenere in M4 la postazione sempre `Bloccata` dopo una sessione. |

## 11. Stato

`approvato` (2026-12-15). L'utente ha approvato in blocco tutte le proposte consigliate delle domande aperte Q61–Q77.

`implementato` (2026-12-15, `windows-agent-engineer`). `dotnet build Underdome.sln -c Debug`: 0 avvisi, 0 errori; `dotnet test Underdome.sln`: Domain 731, Agent 92 (prima 61), Agent.IntegrationTests 11 (prima 8), Server 1130, tutti verdi.

Note e scostamenti:
- **Provvisori del 037 sostituiti**: `NotSupportedCommandProcessor` e `ProvisionalCleanupRunner` rimossi (con i log 1308 e 1408); `ICommandProcessor` sta ora in `Commands/`, `ICleanupRunner` in `Cleanup/`. Il test d'avvio del 037 ora si aspetta `cleanup-incomplete` (Q69) e `CleanupPending = 0` a fine percorso (par. 5.4).
- **Esito nello stesso commit dello stato** (par. 5.1 punto 6): nuovo `IAgentJournal.SaveStateAsync(state, outcome)` e sovraccarichi di `ILocalStateStore.ApplyAsync`/`UpdateAsync` e nuovo `AlignAsync` (famiglia A) che salvano l'esito `Succeeded` nella stessa transazione; il processore poi registra comunque l'esito (`INSERT OR IGNORE`, il primo vince) e rilegge quello salvato.
- **Lavoro dopo la risposta**: `ICommandProcessor.ProcessAsync` restituisce `CommandExecution(Result, AfterReply)`; `CommandDispatcher` invia `CommandResult` e poi avvia `AfterReply` (pulizia dopo `BeginCleanup`/`ExitMaintenance`/`RetryCleanup`, chiusura delle app dopo `EndSession`) tramite `IBackgroundWork`, senza bloccare la coda dei comandi.
- **`EnterMaintenance` in `Maintenance`** → `Succeeded` (non `not-allowed-in-state`): con `BootCompletedMaintenance` (037) lo stesso comando resta in attesa sul server e viene rieseguito dopo l'avvio; rifiutarlo avrebbe segnato `Rejected` un comando di fatto eseguito. Gli altri stati non ammessi restano rifiutati come da tabella.
- **Pausa/ripresa con stato locale incoerente**: stato atteso = stato attuale se `SessionOpen`/`InGame`, altrimenti `InGame` se il tempo e' partito, `SessionOpen` se no.
- **Pausa e ripresa locali**: `LocalSessionEvents` con tipi `Paused = 100`/`Resumed = 101` (`LocalSessionEventKind`, fuori dall'intervallo di `AgentEventType` salvato nella stessa colonna); non vanno al server.
- **Sequenza di avvio**: offline, con `CleanupPending = 1` la sessione del journal non conta (e' gia' chiusa sul server): `BootCompletedNoSession` e pulizia ripetuta (criterio 8).
- **`LocalAccessRequestStatus`** esteso con `Rejected`, `Expired`, `Cancelled`, `Accepted` (stessi valori di `Contracts.Shell.AccessRequestStatus`); `ShellStateBridge` manda alla shell `StateChanged`, `AccessRequestChanged` e la richiesta di `SessionTick` a ogni cambio dello stato locale (implementazione provvisoria `NullShellNotifier` fino al 041).
- **`PendingMessage`**: in memoria (`PendingMessageStore`, solo l'ultimo messaggio, TTL `Agent:Messages:PendingTtlMinutes`); il testo non va mai nel log (solo la lunghezza).
- **Passi di pulizia**: elenco chiuso `CleanupStepNames.Known` vuoto (il 045 aggiungera' `CloseClientApplications`); un nome sconosciuto in `Agent:Cleanup:Steps` fa fallire la validazione (codice 3). Con `PartialCleanupAcknowledged = true` l'agente registra all'avvio un `Warning` (EventId 1608).
- **Rischio residuo (offline)**: per `RetryCleanup` il server cambia stato solo alla ricezione di `Succeeded`; se la risposta si perde (server scollegato) gli eventi della pulizia possono arrivare prima della riconsegna del comando e il server li rifiuta (`TransitionNotAllowed`). La postazione resta coerente localmente; il gestore ripete "Riprova pulizia". Da valutare con `security-reviewer`/server.
- Catalogo: nessuna dipendenza (039 sospeso).

File toccati:
- Creati: `src/Underdome.Agent/Commands/{CommandErrorCodes,CommandProcessor,SessionCommandHandler,StationCommandHandler}.cs`, `Cleanup/{CleanupContracts,CleanupRunner}.cs`, `Session/{ClientActions,ClientAppCloser}.cs`, `Shell/ShellNotifications.cs`, `Lifecycle/BackgroundWork.cs`; test: `tests/Underdome.Agent.Tests/Support/CommandFakes.cs`, `Commands/{CommandProcessorTests,ClientActionsTests}.cs`, `Cleanup/CleanupRunnerTests.cs`, `tests/Underdome.Agent.IntegrationTests/ClientFlowTests.cs`.
- Modificati: `src/Underdome.Agent/Storage/{LocalStationState,IAgentJournal,AgentJournal}.cs`, `Lifecycle/{LocalStateStore,BootSequence}.cs`, `Connection/CommandDispatcher.cs`, `Configuration/{AgentOptions,AgentOptionsValidator}.cs`, `Hosting/{AgentHostBuilder,AgentLog}.cs`, `appsettings.json` (sezioni `Cleanup`, `Messages`, `StaffCall`), `appsettings.Local.json.example`; rimosso `Lifecycle/ProvisionalServices.cs`; test: `Support/{LinkFakes,AgentTestSupport}.cs`, `Lifecycle/BootSequenceTests.cs`, `Configuration/AgentOptionsTests.cs`, `tests/Underdome.Agent.IntegrationTests/Support/AgentHarness.cs`.

`testato` (2026-12-18, `qa-engineer`). Verifica indipendente dal piano: criteri 1–3, 9 `CommandProcessorTests`; 4–6 `ClientActionsTests` e `ClientFlowTests` (rifiuto, scadenza, annullamento; `CloseRequested` offline; chiamata dello staff limitata); 7 `CleanupRunnerTests` e `ClientFlowTests.FullFlow_…_150Cents`; 8 `CleanupRunnerTests.Boot_CleanupPendingAfterCrash_…`.

- Il caso "`Shutdown` prima del 045 → not-supported" è superato dal piano 045 (`PowerCommandHandlerTests`). Scostamento `EnterMaintenance` in `Maintenance` → `Succeeded` coerente con D-21/D-26. Rischio residuo `RetryCleanup` offline annotato dall'implementatore: da vedere con `security-reviewer`.
- Suite: `./scripts/ci.ps1` verde (build Release 0 avvisi; xUnit 2 450 passati, 0 falliti, 1 saltato [`PublishedStation_HasOnlyAllowedNativeBinaries_AndNoDrivers`, senza `artifacts/station`]: Domain 740, Agent 303, Agent.IntegrationTests 19, Shell 126, Server 1 262; Vitest 400 [design-system 90, client-ui 65, panel 245]; Pester 202, 0 falliti; PSScriptAnalyzer pulito); `dotnet test Underdome.sln` ripetuto 5 volte di fila: 5 su 5 verdi, ognuna con 2 450 passati, 0 falliti, 1 saltato.
- Da collaudare sul PC pilota: guida `docs/guides/pilot-m4-agent-shell.md` §12 (esiti in `docs/06-collaudo-pilota.md`): voce 3 (con e senza consenso; "Invia messaggio").

**Stato finale: `chiuso` (2026-12-29).** M4 chiusa: QA verificato, revisione di sicurezza approvata con riserve (rilievi rimandati a M6 in `docs/02-piano-di-lavoro.md`), prova generale tablet + PC di Max riuscita (`docs/06-collaudo-pilota.md`).
