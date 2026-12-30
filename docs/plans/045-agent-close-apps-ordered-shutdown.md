# 045 – Agente: chiusura delle applicazioni e spegnimento/riavvio ordinato

## 1. Obiettivo

Chiudere un'applicazione del catalogo su richiesta del cliente (shell) o del gestore (`CloseApp`) prima in modo ordinato (`WM_CLOSE` tramite la shell) e poi, se serve, forzato; chiudere tutte le applicazioni del cliente a fine sessione e come passo di pulizia; eseguire `Shutdown` e `Restart` con chiusura ordinata, segnalazione dell'esito e spegnimento tramite le API standard di Windows.

## 2. Requisiti

- Milestone: **M4**, casella 4.
- **AG-10** (chiusura su richiesta dell'overlay o del pannello), **WL-05** (spegnimento e riavvio passano dall'agente: chiusura ordinata delle applicazioni, pulizia, poi spegnimento), **AG-03** (spegni, riavvia), **AG-05** (passo `CloseClientApplications` della pulizia), **AG-11**, **AG-12** (nessuna iniezione: solo `WM_CLOSE` dalla shell e terminazione del processo), **D-20**, **D-22**, **D-26** (riavvio → `AgentRestarted`), **CV-02**, **NF-09**.

## 3. Lato

**Postazione**: `src/Underdome.Agent`, test in `tests/Underdome.Agent.Tests` e `tests/Underdome.Agent.IntegrationTests`.

## 4. Implementatore

**`windows-agent-engineer`**. Dipende da **044** (associazione processi → voci, processi avviati dall'agente), **042** (`closeWindows` nella shell), **038** (processore dei comandi, percorso di pulizia, `IClientAppCloser`).

## 5. Progettazione

### 5.1 Quali processi si chiudono (`Closing/ClosableProcessSelector.cs`)

Solo processi **nella sessione del cliente** che sono:
- associati alla voce richiesta (matcher, 044); per una voce `Launcher` o `App` senza matcher: nome del file del suo `LaunchCommand` se è un eseguibile, oppure i nomi di `Agent:Launch:LauncherProcessNames` per il suo launcher;
- per "chiudi tutto": tutti i processi associati a una qualunque voce del catalogo, i processi dei launcher noti e i processi avviati dall'agente (pid registrati dal 044).
Mai: la shell e i suoi processi WebView2, processi di altre sessioni, processi di Windows. Ciò che resta fuori da questo elenco sparirà con la disconnessione e l'eliminazione del profilo in M6.

### 5.2 Procedura di chiusura (`Closing/AppCloser.cs`, implementa `IClientAppCloser` e `IAppCloseService`)

1. Se la shell è collegata: `closeWindows(OperationId, pid)` (Q73) e attesa di `closeWindowsDone` fino a 2 s.
2. Attesa dell'uscita fino a `Agent:Close:GraceSeconds` (10), controllando con l'elenco dei processi (nessun handle tenuto aperto sui giochi).
3. Processi ancora vivi → `OpenProcess(PROCESS_TERMINATE)` + `TerminateProcess` (Q64). Accesso negato o errore → il processo resta, `Warning`.
4. Esito: tutti chiusi → riuscito; altrimenti `close-failed` con il numero di processi rimasti (mai i loro nomi nell'`ErrorCode`).

Usi:
- **`closeItem` dalla shell** (041): stato `SessionOpen`/`InGame`, voce nel catalogo; risposta `Accepted` **subito** (la chiusura dura fino a ~12 s, oltre la scadenza di 5 s del frontend); il risultato si vede da `GameStopped` e dal primo piano.
- **`CloseApp` dal gestore** (`CloseAppPayload`): stati `SessionOpen`, `InGame`, `Maintenance`; `CommandResult` alla fine (`Succeeded` o `Failed/close-failed`).
- **Fine sessione** (`EndSession` del 038, comando o cliente): chiude tutto (sostituisce l'implementazione provvisoria).
- **Passo di pulizia `CloseClientApplications`** (registrato nel percorso del 038, primo della lista `Agent:Cleanup:Steps`): chiude tutto; processi rimasti → fallimento `apps-still-running` (→ `Blocked`, SC-10).

### 5.3 Spegnimento e riavvio (`Power/PowerCommandHandler.cs`)

- Stati locali ammessi: `Ready`, `Maintenance`, `Blocked` (come il server, piano 011). Altrimenti `Rejected/not-allowed-in-state`. "Termina sessione e spegni" (D-20) lo orchestra il server: all'agente arrivano `EndSession`, `BeginCleanup` e poi `Shutdown`, in quest'ordine.
- Sequenza:
  1. chiusura ordinata di tutte le applicazioni del cliente (5.2);
  2. solo per `Shutdown`: stato locale `Off` e `CleanShutdown = 1` nel journal (al ritorno `AgentStarted`, come vuole il server che porta la postazione in `Off` a `Succeeded`); per `Restart` nessun flag (al ritorno `AgentRestarted`, D-26, piano 011);
  3. abilitazione del privilegio `SeShutdownPrivilege` nel token del servizio (`LookupPrivilegeValueW` + `AdjustTokenPrivileges`);
  4. `InitiateShutdownW(null, null, Agent:Shutdown:DelaySeconds (5), SHUTDOWN_POWEROFF | SHUTDOWN_FORCE_OTHERS [| SHUTDOWN_RESTART], SHTDN_REASON_MAJOR_OTHER | SHTDN_REASON_FLAG_PLANNED)`;
  5. riuscita → `CommandResult(Succeeded)` inviato subito (attesa massima 3 s per l'invio), il servizio aspetta lo spegnimento di Windows; errore → `CleanShutdown` e stato ripristinati, `Failed/shutdown-failed`, `Error` con il codice Win32.
- **Mai sul PC di sviluppo**: in `SessionMode = CurrentUser` le azioni di alimentazione sono **sempre simulate** (log `Warning` "spegnimento simulato", nessuna chiamata a `InitiateShutdownW`), indipendentemente da altre impostazioni; il test di architettura verifica che la chiamata reale sia raggiungibile solo dalla classe usata in `Wts`.
- Spegnimento di Windows non ordinato dall'agente (tasto di accensione, aggiornamenti): nessun flag → al ritorno `AgentRestarted` e, con sessione, buco segnalato (037, TR-06).

### 5.4 Import nativi ammessi (aggiunti)

`kernel32`: `TerminateProcess`; `advapi32`: `InitiateShutdownW`, `AdjustTokenPrivileges`, `LookupPrivilegeValueW`. Il wrapper di `OpenProcess` (040) aggiunge il diritto `Terminate` all'enum chiuso, usabile **solo** da `AppCloser` (verifica nei test di architettura).

## 6. Criteri di accettazione

1. Si chiudono solo processi della sessione del cliente associati alle voci, ai launcher noti o avviati dall'agente; mai la shell, WebView2 o processi di sistema. [AG-10, SC-01]
2. Prima `WM_CLOSE` tramite la shell, poi attesa configurabile, poi terminazione dei soli processi rimasti; esito corretto in ogni caso. [AG-10, AG-11]
3. `closeItem` risponde subito `Accepted`; `CloseApp` risponde all'esito finale. [AG-10, AG-03]
4. Fine sessione e passo di pulizia chiudono tutto; un processo che non si chiude fa fallire la pulizia (`Blocked`). [AG-05, SC-10]
5. `Shutdown`/`Restart` solo da `Ready`, `Maintenance`, `Blocked`; chiusura ordinata prima dello spegnimento; `Shutdown` lascia `CleanShutdown` (al ritorno `AgentStarted`), `Restart` no (al ritorno `AgentRestarted`). [WL-05, D-26]
6. Errore dell'API di spegnimento → `Failed/shutdown-failed` e stato locale ripristinato. [WL-05]
7. In `CurrentUser` nessuna azione di alimentazione reale. [CLAUDE.md regola 6]
8. Import nativi solo dall'elenco; `PROCESS_TERMINATE` solo da `AppCloser`. [AG-11, AG-12]
9. Tempi da configurazione. [NF-09]

## 7. Casi di test

### Automatici (PC di sviluppo)

| Criterio | Tipo | Input | Atteso |
| --- | --- | --- | --- |
| 1 | xUnit `ClosableProcessSelectorTests` | processi: gioco (sessione 1), `steam.exe` (sessione 1), shell, `msedgewebview2.exe` della shell, `explorer.exe`, gioco in sessione 0, pid avviato dall'agente | "chiudi tutto": gioco, `steam.exe`, pid dell'agente; nient'altro. Trait `AG-10` |
| 2 | xUnit `AppCloserTests` (shell, snapshot e terminazione finti, `FakeTimeProvider`) | (a) il processo esce dopo `WM_CLOSE`; (b) non esce; (c) non esce e la terminazione è negata; (d) shell scollegata | (a) nessuna terminazione, riuscito; (b) terminato dopo 10 s, riuscito; (c) `close-failed`; (d) terminazione dopo l'attesa. Trait `AG-10` |
| 3 | xUnit | `closeItem` in `InGame`; `closeItem` in `Ready`; `CloseApp` con esito (b) | `Accepted` immediato; `Rejected/not-allowed-in-state`; `CommandResult(Succeeded)` dopo la chiusura. Trait `AG-10`, `AG-03` |
| 4 | xUnit | `EndSession` del cliente con un gioco aperto; pulizia con un processo che resiste | gioco chiuso; `CleanupFailed(apps-still-running)` → `Blocked`. Trait `AG-05`, `SC-10` |
| 5 | xUnit `PowerCommandHandlerTests` (`IPowerApi` finto) | `Shutdown` in `InGame`; `Shutdown` in `Ready`; `Restart` in `Blocked` | `Rejected`; chiusura app → `CleanShutdown = 1`, stato `Off`, `InitiateShutdown` con `POWEROFF`, `Succeeded`; `InitiateShutdown` con `RESTART`, `CleanShutdown` invariato. Trait `WL-05`, `D-26` |
| 5 | xUnit integrazione (server in memoria, `IPowerApi` finto) | `Shutdown` dal pannello in `Ready`; nuovo avvio dell'agente | server `Off`; al ritorno `AgentStarted` accettato → `Booting` → `Cleaning`. Trait `WL-05` |
| 6 | xUnit | `InitiateShutdown` restituisce errore 5 | `Failed/shutdown-failed`, `CleanShutdown = 0`, stato precedente. Trait `WL-05` |
| 7 | xUnit | modalità `CurrentUser` con `Shutdown` | nessuna chiamata a `IPowerApi` reale, `Warning` "spegnimento simulato", `Succeeded`. Trait `NF-09` |
| 8 | xUnit `ArchitectureTests` | elenco import; chiamanti del diritto `Terminate` | verdi. Trait `AG-11`, `AG-12` |
| 9 | Ispezione (qa) | `appsettings.json` | `Agent:Close:GraceSeconds`, `Agent:Shutdown:DelaySeconds` presenti |
| — | Manuale (qa, PC di sviluppo, `CurrentUser`) | voce `App` del catalogo = Blocco note di Windows; "Avvia" e poi "Chiudi" dalla schermata provvisoria | Blocco note si chiude con `WM_CLOSE` (con testo non salvato compare la richiesta di salvataggio e, dopo 10 s, viene terminato) |

### Collaudo sul PC pilota (con l'utente)

1. Per ciascuno dei 4 giochi: "Chiudi app" dal pannello durante la partita; annotare se si chiude con `WM_CLOSE` o solo con la terminazione, e se l'anticheat segnala qualcosa (AG-10, Q64).
2. "Termina sessione" con un gioco aperto: il gioco si chiude; dopo la chiusura del conto la postazione torna `Ready` (con il consenso del 038).
3. "Spegni" dal pannello con la postazione `Ready`: il PC si spegne entro ~15 s, il pannello mostra `Spenta`; poi accensione con Wake-on-LAN dal pannello → `Online` entro 3 minuti, passaggio da `Avvio` e `Pulizia` a `Ready` (WL-05, WL-03, `pilot-pc-checklist`).
4. "Riavvia" dal pannello: il PC si riavvia, la postazione torna `Ready` passando dalla pulizia.
5. "Termina sessione e spegni" (D-20) con una sessione aperta: conto, pulizia, spegnimento in quest'ordine.

## 8. Vincoli e rischi

- **Anticheat**: `WM_CLOSE` è il messaggio della X della finestra; `TerminateProcess` è quello di Gestione attività. Entrambi standard, ma alcuni anticheat negano `PROCESS_TERMINATE` sui processi protetti: in quel caso la pulizia fallisce e la postazione va in `Blocked` (corretto per SC-10). Da verificare sul pilota.
- **Dati di gioco**: la terminazione forzata può far perdere progressi non salvati; per questo prima `WM_CLOSE` e 10 s di attesa.
- **PC di sviluppo**: lo spegnimento reale è irraggiungibile in `CurrentUser` (regola 6 di CLAUDE.md applicata anche al codice).
- **Manutenzione**: lo spegnimento da `Maintenance` in M4 non esce dagli account di sala (Fase 2, MN-05).
- Revisione `security-reviewer`: sì (terminazione di processi, spegnimento, privilegi del token).

## 9. Fuori ambito

- Disconnessione del cliente ed eliminazione del profilo (M6).
- Overlay "Chiudi gioco" con Select+Start (Fase 2): userà la stessa `closeItem`.
- Spegnimento programmato e comandi di gruppo (già lato server/pannello).

## 10. Domande decise

Nessuna specifica di questo piano. Dipende dalle risposte a Q64 (piano 044) e Q73 (piano 034).

## 11. Stato

`implementato` (2026-12-18, `windows-agent-engineer`). Approvato il 2026-12-15 (proposte consigliate Q61–Q77 approvate in blocco).

Note di implementazione:
- Criteri → codice: 1 `Closing/ClosableProcessSelector.cs` (con elenco chiuso di processi protetti: shell, WebView2, Explorer e processi di sistema, anche se un matcher li nomina); 2 `Closing/AppCloser.cs`; 3 `AppCloser.CloseItemAsync` (pipe) e `Closing/CloseAppCommandHandler.cs`; 4 `AppCloser` come `IClientAppCloser` e `Closing/CloseClientApplicationsStep.cs` (`apps-still-running`); 5–7 `Power/PowerCommandHandler.cs`, `Power/PowerApi.cs`; 8 `Interop/Kernel32.cs`, `Interop/AdvApi32.cs`, `Interop/NativePower.cs`, test di architettura; 9 `Agent:Close:*`, `Agent:Shutdown:DelaySeconds` in `appsettings.json`.
- Scostamenti: `Restart` usa `SHUTDOWN_RESTART | SHUTDOWN_FORCE_OTHERS` senza `SHUTDOWN_POWEROFF` (le due opzioni insieme sono ambigue); i 2 s di attesa di `closeWindowsDone` e l'intervallo di controllo sono configurabili (`Agent:Close:ShellAckTimeoutSeconds` = 2, `Agent:Close:PollIntervalMilliseconds` = 500); il 044 non registrava i pid avviati, aggiunto `Launching/LaunchedProcessRegistry.cs` (pid + nome dell'immagine); il validatore richiede `Cleanup:StepTimeoutSeconds` > `Close:GraceSeconds` + `Close:ShellAckTimeoutSeconds` se c'è `CloseClientApplications`; nessuna attesa esplicita di 3 s per l'invio dell'esito (il ritardo di 5 s di `InitiateShutdownW` lo copre). Il ripristino dopo un errore usa `ILocalStateStore.ForceAsync`.
- Test di integrazione: nomi dei launcher finti nell'harness, perché "chiudi tutto" in `CurrentUser` non tocchi i launcher veri dello sviluppatore.
- File toccati: `src/Underdome.Agent/` `Closing/*` (nuovi), `Power/*` (nuovi), `Interop/NativePower.cs` (nuovo), `Interop/Kernel32.cs`, `Interop/AdvApi32.cs`, `Launching/LaunchedProcessRegistry.cs` (nuovo), `Launching/LaunchService.cs`, `Session/ClientAppCloser.cs`, `Pipes/ShellServices.cs`, `Cleanup/CleanupContracts.cs`, `Cleanup/CleanupRunner.cs`, `Commands/CommandErrorCodes.cs`, `Configuration/AgentOptions.cs`, `Configuration/AgentOptionsValidator.cs`, `Hosting/AgentHostBuilder.cs`, `Hosting/AgentLog.cs`, `Lifecycle/LocalStateStore.cs` (solo commento), `appsettings.json`; test `tests/Underdome.Agent.Tests/` `Closing/*`, `Power/*`, `Support/CloseFakes.cs` (nuovi), `ArchitectureTests.cs`, `NativeApiAllowlist.cs`, `Configuration/AgentOptionsTests.cs`, `Commands/CommandProcessorTests.cs`, `Launching/LaunchServiceTests.cs`, `Pipes/PipeTests.cs`, `Support/LinkFakes.cs`, `Support/AgentTestSupport.cs`, `Support/PipeFakes.cs`; `tests/Underdome.Agent.IntegrationTests/PowerFlowTests.cs` (nuovo), `Support/AgentHarness.cs`.

`testato` (2026-12-18, `qa-engineer`). Verifica indipendente dal piano: criteri 1 `ClosableProcessSelectorTests`; 2–3 `AppCloserTests`; 4 `CloseOnSessionEndAndCleanupTests`; 5–7 `PowerCommandHandlerTests`, `PowerRegistrationTests`, `PowerFlowTests` (nessuna azione di alimentazione reale: `IPowerApi` finto, in `CurrentUser` spegnimento simulato); 8 `ArchitectureTests.TerminateRight_UsedOnlyByAppCloser`, `RealShutdown_ReachableOnlyFromWindowsPowerApi`; 9 `AppSettings_CloseAndShutdown_BoundFromVersionedFile`.

- Scostamenti (`Restart` senza `SHUTDOWN_POWEROFF`, attese configurabili, `LaunchedProcessRegistry`) coerenti con WL-05 e NF-09. Prova manuale con Blocco note non eseguita da qa.
- Suite: `./scripts/ci.ps1` verde (build Release 0 avvisi; xUnit 2 450 passati, 0 falliti, 1 saltato [`PublishedStation_HasOnlyAllowedNativeBinaries_AndNoDrivers`, senza `artifacts/station`]: Domain 740, Agent 303, Agent.IntegrationTests 19, Shell 126, Server 1 262; Vitest 400 [design-system 90, client-ui 65, panel 245]; Pester 202, 0 falliti; PSScriptAnalyzer pulito); `dotnet test Underdome.sln` ripetuto 5 volte di fila: 5 su 5 verdi, ognuna con 2 450 passati, 0 falliti, 1 saltato.
- Da collaudare sul PC pilota: guida `docs/guides/pilot-m4-agent-shell.md` §12 (esiti in `docs/06-collaudo-pilota.md`): voce 8 (Spegni, Wake-on-LAN, Riavvia, Termina sessione e spegni), voci 7a–7d passo 5 ("Chiudi app") e voce 3 (fine sessione con gioco aperto).

**Stato finale: `chiuso` (2026-12-29).** M4 chiusa: QA verificato, revisione di sicurezza approvata con riserve (rilievi rimandati a M6 in `docs/02-piano-di-lavoro.md`), prova generale tablet + PC di Max riuscita (`docs/06-collaudo-pilota.md`).
