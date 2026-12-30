# 040 – Agente: sessione del cliente, avvio di processi come utente e supervisione della shell

## 1. Obiettivo

Far riconoscere all'agente la sessione Windows del cliente, dargli un modo sicuro e standard per avviare programmi **come utente cliente** in quella sessione (usato per la shell qui e per le voci del catalogo nel piano 044), e tenere sempre in vita la shell: se si chiude o va in crash, l'agente la riavvia entro 3 secondi.

## 2. Requisiti

- Milestone: **M4**, casella 2 (shell, riavvio entro 3 s).
- **AG-08** (riavvio della shell entro 3 s), **AG-06** (solo la parte dell'agente: la shell è sempre presente nella sessione del cliente; la registrazione come shell di Windows è M6, Q68), **SC-01** (la shell gira come utente standard, mai con il token di SYSTEM), **AG-11**, **AG-12** (solo API di servizi, sessioni WTS, elenco processi), **AG-04** (problemi segnalati), **NF-03**, **NF-09**.

## 3. Lato

**Postazione**: `src/Underdome.Agent`, test in `tests/Underdome.Agent.Tests` e `tests/Underdome.Agent.IntegrationTests`, nuovo eseguibile di prova `tests/Underdome.Agent.TestApp`.

## 4. Implementatore

**`windows-agent-engineer`**. Dipende da **036** (modalità `Wts`/`CurrentUser`, `ClientUserName`) e **037** (avvisi). La shell vera arriva con il **042**: qui si supervisiona qualunque eseguibile indicato in `Agent:Shell:ExecutablePath` (nei test, `Underdome.Agent.TestApp`).

## 5. Progettazione

### 5.1 Sessione del cliente (`Session/ClientSessionTracker.cs`, `IClientSessionTracker`)

- `Wts`: ogni `Agent:Session:PollIntervalMilliseconds` (1000) legge la sessione della console attiva (`WTSGetActiveConsoleSessionId`) e il suo utente (`WTSQuerySessionInformation` con `WTSUserName` e `WTSDomainName`); è la **sessione del cliente** solo se l'utente è `Agent:ClientUserName` sul computer locale (dominio = nome del computer). Un amministratore collegato alla console non è il cliente: niente shell.
- `CurrentUser` (sviluppo): la sessione del processo dell'agente e l'utente corrente.
- Espone `Current` (`ClientSession(SessionId, UserSid, UserName)` o `null`) e l'evento `Changed`. SID dell'utente dal token (`GetTokenInformation(TokenUser)`) o da `ClientAccountResolver` (039).

### 5.2 Avvio di processi come utente (`Launching/IUserProcessLauncher`)

```csharp
Task<LaunchedProcess> StartAsync(ClientSession session, string executablePath, string? arguments,
                                 string? workingDirectory, CancellationToken ct);
public sealed record LaunchedProcess(int ProcessId, DateTimeOffset StartedAt);
```
- `WtsUserProcessLauncher` (`Wts`): `WTSQueryUserToken(sessionId)` → `DuplicateTokenEx` (token primario) → `CreateEnvironmentBlock(token, inherit: false)` → `CreateProcessAsUserW` con `lpDesktop = "winsta0\default"`, `CREATE_UNICODE_ENVIRONMENT`, cartella di lavoro = cartella dell'eseguibile se non indicata; chiude tutti gli handle (`SafeHandle`). Il processo gira con il token **dell'utente cliente** (utente standard, integrità media): mai con quello dell'agente (SC-01).
- `CurrentUserProcessLauncher` (sviluppo): `Process.Start` con `UseShellExecute = false`.
- `Launching/CommandLine.cs`: costruzione della riga di comando con le regole di quoting di Windows (`CommandLineToArgvW`), percorso sempre tra virgolette; nessuna shell intermedia (`cmd.exe`, `powershell.exe` mai usati).
- Nessun job object, nessuna modifica al processo avviato dopo la creazione.

### 5.3 Elenco dei processi (`Processes/IProcessSnapshot`)

- `IReadOnlyList<ProcessEntry> Capture()` con `ProcessEntry(int ProcessId, string ImageName, int SessionId)`: da `Process.GetProcesses()` (nome e sessione senza aprire i processi). `ImageName` = `ProcessName + ".exe"`.
- `string? TryGetImagePath(int processId)`: `OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION)` + `QueryFullProcessImageNameW`; accesso negato → `null` (mai eccezioni). **Vietati** `Process.MainModule`, `Process.Modules` e qualunque diritto diverso da `PROCESS_QUERY_LIMITED_INFORMATION` e `SYNCHRONIZE` in questo componente (AG-11: `MainModule` apre il processo con `PROCESS_VM_READ`).
- Riusato dal piano 044 per il riconoscimento dei giochi.

### 5.4 Supervisione della shell (`Shell/ShellSupervisor.cs`, `BackgroundService`)

- Quando c'è una sessione del cliente e nessuna shell in esecuzione **in quella sessione** (processo con percorso uguale, senza distinzione di maiuscole, ad `Agent:Shell:ExecutablePath` e `SessionId` uguale) → la avvia con `IUserProcessLauncher`, senza argomenti.
- Se la trova già in esecuzione (per esempio avviata da Windows come shell dell'utente, in M6) la **adotta**: la segue senza avviarne un'altra.
- Attesa dell'uscita con `Process.GetProcessById(pid).WaitForExitAsync` (diritti `SYNCHRONIZE`; è un processo nostro). All'uscita, se la sessione del cliente è ancora la stessa e l'agente non si sta fermando → nuovo avvio dopo `Agent:Shell:RestartDelayMilliseconds` (500). Log `Information` con i millisecondi tra uscita e nuovo avvio (misura di AG-08 sul pilota).
- **Ciclo di crash**: più di `Agent:Shell:CrashLoopThreshold` (5) uscite in `Agent:Shell:CrashLoopWindowSeconds` (60) → `ReportAlert(AgentError, "shell-crash-loop")` una volta per finestra; si continua a riavviare con ritardo `Agent:Shell:CrashLoopDelayMilliseconds` (2000), sempre sotto i 3 s.
- Sessione chiusa (logout) → nessun riavvio; nuova sessione del cliente → nuovo avvio.
- Arresto del servizio → nessun riavvio e nessuna chiusura forzata della shell.
- Avvio fallito (`CreateProcessAsUser` in errore) → `Error` con il codice Win32, avviso `shell-start-failed`, nuovo tentativo dopo 2 s.

### 5.5 Import nativi ammessi (aggiunti a `NativeApiAllowlist`)

`kernel32`: `WTSGetActiveConsoleSessionId`, `ProcessIdToSessionId`, `OpenProcess`, `QueryFullProcessImageNameW`, `CloseHandle`; `wtsapi32`: `WTSQueryUserToken`, `WTSQuerySessionInformationW`, `WTSFreeMemory`; `advapi32`: `DuplicateTokenEx`, `CreateProcessAsUserW`, `GetTokenInformation`, `OpenProcessToken`; `userenv`: `CreateEnvironmentBlock`, `DestroyEnvironmentBlock`. Tutti in `Interop/`, con `LibraryImport` e `SafeHandle`. Un test verifica che `OpenProcess` sia chiamato solo tramite un wrapper che accetta un enum chiuso di diritti (`QueryLimitedInformation`, `Synchronize`; il `Terminate` lo aggiunge il 045).

### 5.6 Eseguibile di prova

`tests/Underdome.Agent.TestApp` (console `net10.0-windows`, non distribuito): resta in attesa finché non riceve un segnale su un file indicato come argomento, oppure esce con un codice dato. Serve ai test di supervisione e di avvio in modalità `CurrentUser`.

## 6. Criteri di accettazione

1. In `Wts` la sessione del cliente è riconosciuta solo per l'utente configurato; in `CurrentUser` è la sessione corrente. [AG-06]
2. L'avvio come utente usa il token dell'utente della sessione, il desktop `winsta0\default` e l'ambiente dell'utente; nessuna shell intermedia. [SC-01, AG-12]
3. Una shell assente viene avviata; una già presente nella sessione viene adottata senza duplicati. [AG-06, AG-08]
4. Dopo la chiusura o il crash della shell, un nuovo processo parte entro 3 s (misurato e registrato). [AG-08]
5. Il ciclo di crash genera un solo avviso per finestra e i riavvii continuano. [AG-08, AG-04]
6. Logout o arresto dell'agente non provocano riavvii. [AG-08]
7. Nessun accesso ai processi oltre `PROCESS_QUERY_LIMITED_INFORMATION` e `SYNCHRONIZE`; nessun uso di `MainModule`/`Modules`; import nativi solo dall'elenco. [AG-11, AG-12]
8. Ritardi, soglie e percorsi da configurazione. [NF-09]

## 7. Casi di test

### Automatici (PC di sviluppo)

| Criterio | Tipo | Input | Atteso |
| --- | --- | --- | --- |
| 1 | xUnit `ClientSessionTrackerTests` (`IWtsApi` finto) | console con utente `Cliente`; con `Admin`; nessuna sessione | sessione / `null` / `null`. Trait `AG-06` |
| 2 | xUnit `CommandLineTests` `[Theory]` | percorso con spazi; argomenti con virgolette e `\` finali | stringa che `CommandLineToArgvW` riporta agli stessi argomenti (verifica con l'API reale nel test). Trait `AG-12` |
| 2 | Ispezione (qa) | `Grep "cmd.exe\|powershell\|UseShellExecute = true" src/Underdome.Agent` | nessuna occorrenza |
| 3 | xUnit `ShellSupervisorTests` (launcher e snapshot finti, `FakeTimeProvider`) | shell assente; shell già presente con lo stesso percorso nella sessione | un avvio; nessun avvio e pid adottato. Trait `AG-08` |
| 4 | xUnit | uscita della shell | nuovo avvio dopo 500 ms simulati. Trait `AG-08` |
| 4 | xUnit integrazione (`CurrentUser`, `Underdome.Agent.TestApp` reale) | il test fa uscire il processo 3 volte | ogni volta un nuovo processo entro 3 s (cronometro reale; tolleranza: il test fallisce oltre i 3 s). Trait `AG-08` |
| 5 | xUnit | 7 uscite in 40 s simulati | un solo avviso `shell-crash-loop`, 7 riavvii. Trait `AG-04` |
| 6 | xUnit | sessione diventa `null`; poi `StopAsync` del servizio | nessun riavvio. Trait `AG-08` |
| 7 | xUnit `ArchitectureTests` + ispezione | `NativeApiAllowlist`; `Grep "MainModule\|\.Modules\b\|PROCESS_VM_\|PROCESS_ALL_ACCESS" src/Underdome.Agent` | verde; nessuna occorrenza. Trait `AG-11`, `AG-12` |
| 8 | xUnit `AgentOptionsTests` | `RestartDelayMilliseconds = 4000` | configurazione rifiutata (oltre il limite di AG-08), codice 3. Trait `NF-09` |

### Collaudo sul PC pilota (con l'utente, dopo 046 e 042)

1. Accesso con l'utente cliente standard (in M4 con Esplora risorse ancora presente): la shell parte da sola a schermo intero.
2. Da un account amministratore (Gestione attività con "Mostra processi di tutti gli utenti") terminare `Underdome.Shell.exe`: la shell ricompare; nel Visualizzatore eventi il tempo tra uscita e riavvio è ≤ 3000 ms. Ripetere 3 volte e annotare i tempi (AG-08, `pilot-pc-checklist`).
3. Terminare la shell 6 volte in un minuto: il pannello mostra l'avviso `shell-crash-loop`.
4. Accesso con un utente amministratore alla console: la shell **non** parte.
5. Gestione attività → Dettagli → colonna "Elevato" della shell: **No**; utente = cliente (SC-01).

## 8. Vincoli e rischi

- **Anticheat**: si usano solo sessioni WTS, token dell'utente e avvio di processi; nessun hook, nessuna iniezione, nessun accesso alla memoria. L'apertura di processi è limitata a `QUERY_LIMITED_INFORMATION`/`SYNCHRONIZE` e qui riguarda solo la shell.
- **PC di sviluppo**: la parte `Wts` (token, `CreateProcessAsUser`) non si può provare senza SYSTEM; resta coperta da test con API finte e dal collaudo sul pilota.
- **Tempi**: i test con cronometro reale possono essere instabili su macchine lente; se succede, si segnala invece di allargare la soglia.
- **Doppia shell in M6**: quando Windows avvierà la shell come shell dell'utente, l'adozione evita doppioni; la shell ha comunque un mutex di istanza singola (042).
- Revisione `security-reviewer`: sì (token, avvio di processi come utente).

## 9. Fuori ambito

- Registrazione della shell al posto di Esplora risorse, accesso automatico del cliente, profilo usa-e-getta (M6).
- Named pipe e messaggi (041); finestra e WebView2 (042).

## 10. Domande decise

| # | Domanda | Proposta consigliata | Alternative |
| --- | --- | --- | --- |
| Q67 | **Cosa significa "la riavvia entro 3 secondi" (AG-08).** Riavviare il processo entro 3 s è sicuro; avere di nuovo l'interfaccia visibile entro 3 s dipende anche dal caricamento di WebView2 e del frontend (di solito 1–2 s in più). | Misurare AG-08 come **nuovo processo della shell avviato entro 3 s** dalla chiusura (ritardo configurato 500 ms); in più, obiettivo non vincolante "interfaccia di nuovo visibile entro 5 s", misurato sul PC pilota. Nel frattempo lo schermo è nero (niente desktop: non c'è Esplora risorse, M6). | (B) Interfaccia visibile entro 3 s: servirebbe tenere pronta una seconda shell nascosta, con il doppio della memoria (NF-03) e più complessità. |
| Q68 | **Registrazione della shell come shell di Windows (AG-06).** Far partire la shell al posto di Esplora risorse richiede criteri e registro per l'utente cliente: è lavoro di script di lockdown, da eseguire solo sul PC pilota. | In M4 l'agente **avvia e sorveglia** la shell nella sessione del cliente (anche con Esplora risorse presente); la sostituzione di Esplora risorse, l'accesso automatico del cliente e il profilo usa-e-getta restano in **M6** (piano di `lockdown-engineer`). AG-06 si spunta solo a fine M6. | (B) Anticipare in M4 un piccolo script (con `-WhatIf` e Pester) che imposta la shell per l'utente cliente sul PC pilota, per provare subito "niente desktop". |

## 11. Stato

`approvato` (2026-12-15). L'utente ha approvato in blocco tutte le proposte consigliate delle domande aperte Q61–Q77.

`implementato` (2026-12-15, `windows-agent-engineer`). `dotnet build Underdome.sln -c Debug`: 0 avvisi, 0 errori; `dotnet test Underdome.sln`: Domain 731, Agent 120 (prima 92), Agent.IntegrationTests 12 (prima 11), Server 1130, tutti verdi (test dell'agente ripetuti 4 volte senza instabilita'; nessun processo di prova lasciato in esecuzione).

Note e scostamenti:
- **Solo `CurrentUser` sul PC di sviluppo (Q70)**: `CreateProcessAsUserW`, `WTSQueryUserToken` e `GetTokenInformation` non sono mai stati eseguiti (servono SYSTEM); la parte `Wts` e' coperta da test con `IWtsApi` finto e dal collaudo sul pilota. Il test reale (`ShellSupervisorProcessTests`) usa `CurrentUserProcessLauncher` (`Process.Start`, `UseShellExecute = false`), `ProcessSnapshot` con `QueryFullProcessImageNameW` reale e `ProcessExitWaiter`: 3 uccisioni del processo di prova, ogni volta un nuovo processo entro 3 s.
- **Import nativi**: aggiunte all'elenco chiuso solo le 12 voci usate; `ProcessIdToSessionId` e `OpenProcessToken` (ammessi dal piano) non servono e restano fuori. Tutti gli import in `Interop/` con `LibraryImport` e `SafeKernelHandle`; `OpenProcess` e' privato e raggiungibile solo da `Kernel32.OpenProcess(int, ProcessAccessRight)` con l'enum chiuso `QueryLimitedInformation`/`Synchronize` (test `OpenProcess_OnlyThroughWrapperWithClosedRights`). Aggiunti anche i test `AgentAssembly_NativeImports_ArePresentAndDetected` e `AgentAssembly_ForbiddenNativeApis_NeverImported`. `AllowUnsafeBlocks` attivato nell'agente (richiesto da `LibraryImport`; puntatori solo in `Interop/`) e nel progetto di test (per `CommandLineToArgvW` nel test della riga di comando).
- **SID del cliente**: dal token della sessione (`WTSQueryUserToken` + `GetTokenInformation(TokenUser)`), letto una sola volta per sessione; in `CurrentUser` da `WindowsIdentity`. Nessuna dipendenza da `ClientAccountResolver` (039, sospeso).
- **`CreateProcessAsUserW`**: `lpApplicationName` = percorso completo (nessuna ricerca nel PATH), riga di comando in buffer scrivibile, `bInheritHandles = false`, `CREATE_UNICODE_ENVIRONMENT`, desktop `winsta0\default`, ambiente da `CreateEnvironmentBlock(inherit: false)`; handle di processo e thread chiusi subito.
- **Configurazione nuova**: `Agent:Shell:ExecutablePath` (vuoto = supervisione disattivata, `Warning` 1752; il percorso vero lo scrive l'installazione del 046), `RestartDelayMilliseconds` 500, `CrashLoopThreshold` 5, `CrashLoopWindowSeconds` 60, `CrashLoopDelayMilliseconds` 2000, `StartRetryDelayMilliseconds` 2000 (il piano dice "dopo 2 s": reso configurabile per NF-09), `Agent:Session:PollIntervalMilliseconds` 1000. I due ritardi di riavvio sono limitati a 2500 ms (margine per creare il processo entro i 3 s); il percorso deve essere assoluto e `.exe`.
- **Logout**: prima di ogni riavvio la sessione si rilegge subito (`IClientSessionTracker.Refresh`), cosi' una shell che esce per il logout non viene riavviata nell'attesa del polling.
- **Avvio fallito**: un solo avviso `shell-start-failed` finche' un avvio non riesce (non uno ogni 2 s, per non riempire la coda di 50 avvisi); l'`Error` con il codice Win32 si registra a ogni tentativo.
- **Ciclo di crash**: avviso quando le uscite nella finestra superano la soglia (dalla 6a), al massimo uno per finestra; i riavvii continuano con 2000 ms.
- `tests/Underdome.Agent.TestApp` aggiunto alla soluzione e referenziato da `Underdome.Agent.IntegrationTests` (l'eseguibile viene copiato nell'output dei test); senza argomenti resta in attesa al massimo 10 minuti.

File toccati:
- Creati: `src/Underdome.Agent/Interop/{SafeKernelHandle,Kernel32,WtsApi32,AdvApi32,UserEnv,NativeSessions}.cs`, `Session/ClientSessionTracker.cs`, `Launching/UserProcessLauncher.cs`, `Processes/ProcessSnapshot.cs`, `Shell/ShellSupervisor.cs`; `tests/Underdome.Agent.TestApp/{Underdome.Agent.TestApp.csproj,Program.cs,packages.lock.json}`; test: `tests/Underdome.Agent.Tests/Support/ShellFakes.cs`, `Shell/ShellSupervisorTests.cs`, `Session/ClientSessionTrackerTests.cs`, `Launching/CommandLineTests.cs`, `tests/Underdome.Agent.IntegrationTests/ShellSupervisorProcessTests.cs`.
- Modificati: `src/Underdome.Agent/Underdome.Agent.csproj` (`AllowUnsafeBlocks`), `Configuration/{AgentOptions,AgentOptionsValidator}.cs`, `Hosting/{AgentHostBuilder,AgentLog}.cs`, `appsettings.json` (sezioni `Shell`, `Session`), `appsettings.Local.json.example`; `Underdome.sln`; test: `NativeApiAllowlist.cs`, `ArchitectureTests.cs`, `Configuration/AgentOptionsTests.cs`, `Support/{LinkFakes,AgentTestSupport}.cs`, `Underdome.Agent.Tests.csproj`, `tests/Underdome.Agent.IntegrationTests/{Underdome.Agent.IntegrationTests.csproj,Support/AgentHarness.cs}`.

`testato` (2026-12-18, `qa-engineer`). Verifica indipendente dal piano: criteri 1 `ClientSessionTrackerTests`; 2 `CommandLineTests` (con `CommandLineToArgvW` reale) e ispezione (nessun `cmd.exe`/`powershell`/`UseShellExecute = true` nel codice di avvio; `powershell` compare solo nell'elenco degli interpreti vietati); 3–6 `ShellSupervisorTests`; 4 anche `ShellSupervisorProcessTests` (processo reale, cronometro reale, 3 s); 7 `ArchitectureTests` e ispezione (nessun `MainModule`/`Modules`/`PROCESS_VM_`/`PROCESS_ALL_ACCESS`); 8 `AgentOptionsTests.Validator_ShellSettingsBeyondLimits_Fail`.

- Instabilità di `ShellSupervisorProcessTests` (2026-12-18, qa): causa trovata. Il test falliva con `alerts.Count = 1` perché Windows negava `CreateProcess` del TestApp (Win32 5, "Accesso negato", vedi log `ShellStartFailed` catturato) in circa 1 esecuzione su 3, anche senza il carico dei test del server; il supervisore reagiva come da piano (Error, `shell-start-failed`, nuovo tentativo dopo 2 s), e se capitava in un riavvio misurato si superavano i 3 s. Non riprodotto lanciando lo stesso eseguibile da PowerShell o da un altro eseguibile .NET (0 su ~300 avvii): condizione dell'ambiente del PC di sviluppo, non del codice del supervisore. Correzione nel test (nessuna tolleranza sul tempo): log del supervisore catturati e riportati nei messaggi d'errore; un ciclo in cui Windows nega l'avvio non è una misura valida e si ripete (al massimo 8 cicli, servono 3 misure valide); ogni misura valida deve stare entro 3 s col cronometro reale **e** con l'`ElapsedMs` registrato dal supervisore (EventId 1754); nessun `shell-crash-loop` e nessun avviso senza un avvio fallito registrato. Collezione `TestAppProcessesGroup` con `DisableParallelization = true` (gira senza le altre collezioni dell'assembly). Rischio per il pilota: la shell non è firmata; se Windows/antivirus nega un avvio, il riavvio passa da 500 + 2000 ms e AG-08 è al limite. Aggiunta una voce "da collaudare" in `pilot-pc-checklist` e nella voce 5 della guida e di `docs/06`.
- Suite: `./scripts/ci.ps1` verde (build Release 0 avvisi; xUnit 2 450 passati, 0 falliti, 1 saltato [`PublishedStation_HasOnlyAllowedNativeBinaries_AndNoDrivers`, senza `artifacts/station`]: Domain 740, Agent 303, Agent.IntegrationTests 19, Shell 126, Server 1 262; Vitest 400 [design-system 90, client-ui 65, panel 245]; Pester 202, 0 falliti; PSScriptAnalyzer pulito); `dotnet test Underdome.sln` ripetuto 5 volte di fila: 5 su 5 verdi, ognuna con 2 450 passati, 0 falliti, 1 saltato.
- Da collaudare sul PC pilota: guida `docs/guides/pilot-m4-agent-shell.md` §12 (esiti in `docs/06-collaudo-pilota.md`): voce 5 (3 misure con `ElapsedMs` dell'evento 1754, nessun evento 1753; 6 uccisioni in un minuto → `shell-crash-loop`) e i passi 4–5 del piano (amministratore alla console: la shell non parte; "Elevato" = No).

**Stato finale: `chiuso` (2026-12-29).** M4 chiusa: QA verificato, revisione di sicurezza approvata con riserve (rilievi rimandati a M6 in `docs/02-piano-di-lavoro.md`), prova generale tablet + PC di Max riuscita (`docs/06-collaudo-pilota.md`).
