# 044 – Agente: avvio delle voci del catalogo e riconoscimento dei processi di gioco (inizio del tempo)

## 1. Obiettivo

Avviare nella sessione del cliente solo le voci del catalogo, con il loro comando (link del launcher o eseguibile), e riconoscere dall'elenco dei processi quale voce è in esecuzione: il primo processo di una voce `Game` fa partire il tempo (`FirstGameStarted`), anche se il gioco è stato aperto dall'interno di un launcher. Riempire l'heartbeat con l'applicazione in primo piano e la voce in esecuzione, e mandare alla shell avanzamento dell'avvio e primo piano.

## 2. Requisiti

- Milestone: **M4**, casella 3.
- **AG-07** (solo voci del catalogo, con il loro comando), **AG-09** (riconoscimento dal nome e dal percorso del processo), **TR-03** (il tempo parte al primo gioco, launcher e Discord no), **D-07**, **AG-04** (app in primo piano e voce in esecuzione), **AG-11**, **AG-12** (solo elenco processi e sessioni, nessun accesso alla memoria), **TR-04** (eventi in coda offline), **FE-04** (primo piano verso la shell), **NF-03**, **NF-09**, **SC-03** (difesa in profondità: niente interpreti di comandi).

## 3. Lato

**Postazione**: `src/Underdome.Agent`, test in `tests/Underdome.Agent.Tests` e `tests/Underdome.Agent.IntegrationTests`.

## 4. Implementatore

**`windows-agent-engineer`**. Dipende da **039** (catalogo, installati), **040** (avvio come utente, elenco processi), **041** (pipe: `launchItem`, `foregroundReport`), **035** (il server fa partire il tempo solo per voci `Game`).

## 5. Progettazione

### 5.1 Avvio (`Launching/LaunchService.cs`, implementa `ILaunchService` del 041)

`LaunchAsync(Guid catalogItemId)`:
1. Stato locale `SessionOpen` o `InGame`, altrimenti `Rejected/not-allowed-in-state` (la manutenzione è Fase 2).
2. Voce presente nel catalogo in cache e installata (039), altrimenti `unknown-item`/`not-installed`.
3. Un solo avvio in corso per voce: richiesta ripetuta entro `Agent:Launch:DebounceSeconds` (10) → `busy`.
4. Risoluzione del comando (`Launching/LaunchCommandResolver.cs`):
   - **Eseguibile** `X:\…\*.exe` (forma ricontrollata con `LaunchCommandShape`, file esistente): eseguibile + `LaunchArguments`.
   - **Link del launcher** (Q62, proposta A): schema tra `Agent:Launch:AllowedSchemes` (`steam`, `com.epicgames.launcher`, `battlenet`, `riotclient`); comando del gestore letto **solo** da `HKLM\SOFTWARE\Classes\<schema>\shell\open\command` (vista a 64 bit, poi 32 bit) — mai da `HKCU` (un cliente potrebbe registrarvi un proprio gestore). Il valore si divide in eseguibile (assoluto, esistente, non in `Agent:Launch:ForbiddenHandlerExecutables`: `cmd.exe`, `powershell.exe`, `pwsh.exe`, `wscript.exe`, `cscript.exe`, `mshta.exe`, `rundll32.exe`, `regsvr32.exe`, `explorer.exe`) e argomenti; `%1` (con o senza virgolette) sostituito dal link tra virgolette; senza `%1` il link si aggiunge in fondo tra virgolette. I caratteri del link sono già limitati dal server (piano 019) e ricontrollati qui (nessuna virgoletta).
   - Gestore assente o vietato → `Failed/launch-failed` + avviso `launch-handler-invalid` (una volta per schema).
5. `IUserProcessLauncher.StartAsync` (040) nella sessione del cliente → `Accepted`; `launchProgress(Requested)` poi `ProcessStarted`.
6. Avanzamento (`Launching/LaunchTracker.cs`): `LauncherDetected` quando compare un processo del launcher della voce (`Agent:Launch:LauncherProcessNames`, mappa `CatalogLauncher` → nomi, es. `Steam: [steam.exe]`, `Epic: [EpicGamesLauncher.exe]`, `Riot: [RiotClientServices.exe, Riot Client.exe]`, `BattleNet: [Battle.net.exe]`, da verificare sul pilota); `GameDetected` quando il monitor (5.2) riconosce la voce; `TimedOut` dopo `Agent:Launch:TimeoutSeconds` (900) senza gioco (il riconoscimento resta attivo: se il gioco parte dopo, il tempo parte comunque).

Avviare una voce **non** fa partire il tempo (Q63).

### 5.2 Riconoscimento dei processi (`Processes/ProcessMonitor.cs`, `BackgroundService`)

- Ogni `Agent:Processes:ScanIntervalSeconds` (2), solo con una sessione del cliente: `IProcessSnapshot.Capture()` (040) filtrato sulla **sessione del cliente**.
- Associazione processo → voce (`Processes/CatalogProcessMatcher.cs`, funzione pura sopra `ExecutableMatcher`): prima le voci `Game`, poi `Launcher`/`App`; matcher `FileName` sul nome dell'immagine; se una voce ha matcher di percorso e nessun nome ha corrisposto, percorso con `TryGetImagePath` (solo `PROCESS_QUERY_LIMITED_INFORMATION`, Q64), memorizzato per `(pid, nome)` per non riaprire il processo a ogni giro. Accesso negato → nessuna corrispondenza di percorso, `Debug`.
- **Eventi** (solo in `SessionOpen`/`InGame`, sessione locale nota):
  - una voce `Game` con matcher validi passa da "nessun processo" ad "almeno un processo" → se `TimeStartedAt` locale è vuoto: `FirstGameStarted(GamePayload(SessionId, CatalogItemId, ProcessName))`, trigger locale `FirstGameStarted` → `InGame`, `TimeStartedAt` = ora (nel journal, così dopo un riavvio dell'agente non si rimanda un secondo "primo gioco"); altrimenti `GameStarted`;
  - una voce `Game` resta senza processi per **due** giri consecutivi → `GameStopped` (statistiche);
  - voci `Launcher`/`App`: **nessun evento** (solo heartbeat); il server non le conterebbe comunque (035).
- Fuori sessione (`Ready`, `Cleaning`, `Maintenance`…): nessun evento; un gioco trovato in `Ready` → `Warning` (indica una pulizia incompleta).
- Offline: gli eventi vanno nel journal e partono alla riconnessione (TR-04).

### 5.3 Primo piano e heartbeat (`Processes/ForegroundTracker.cs`, implementa `IForegroundTracker` del 041 e `IRuntimeStatusProvider` del 037)

- Da `foregroundReport(pid)`: se il pid è nella sessione del cliente → voce associata (5.2) o nome dell'immagine (al massimo 64 caratteri); il pid della shell → `Underdome`.
- `ForegroundApp` per l'heartbeat = nome della voce o dell'immagine; `RunningCatalogItemId` = voce `Game` in primo piano, altrimenti la prima voce `Game` in esecuzione, altrimenti la prima voce in esecuzione.
- Alla shell `foregroundChanged(ShellInForeground, GameInForeground, CatalogItemId)` solo quando cambia.

### 5.4 Prestazioni (NF-03)

Un'istantanea ogni 2 s con `Process.GetProcesses()` (oggetti `Process` rilasciati subito), nessuna apertura di processi già associati, nessuna allocazione per processi non cambiati. Obiettivo misurato in M7: CPU media dell'agente < 1 % con un gioco in corso.

## 6. Criteri di accettazione

1. Si avviano solo voci del catalogo, installate, a sessione aperta; tutto il resto è rifiutato con un codice. [AG-07]
2. Un eseguibile parte con i suoi argomenti come utente cliente; un link usa il gestore di `HKLM` con il link al posto di `%1`; gestori in `HKCU`, interpreti di comandi o eseguibili vietati non si usano mai. [AG-07, SC-03, SC-01]
3. Il primo processo di una voce `Game` nella sessione del cliente manda un solo `FirstGameStarted` e porta in `InGame`; gli avvii successivi mandano `GameStarted`; dopo un riavvio dell'agente non si manda un secondo `FirstGameStarted`. [TR-03, AG-09]
4. Launcher e app, anche avviati per primi, non fanno partire il tempo né generano eventi di gioco. [TR-03, D-07]
5. Un gioco avviato dall'interno di un launcher (senza "Avvia" dalla shell) fa partire il tempo. [TR-03]
6. Riconoscimento per nome, percorso completo e cartella; processi di altre sessioni ignorati; nessun accesso ai processi oltre `PROCESS_QUERY_LIMITED_INFORMATION`. [AG-09, AG-11, AG-12]
7. L'avanzamento dell'avvio arriva alla shell (`Requested`, `ProcessStarted`, `LauncherDetected`, `GameDetected`, `TimedOut`, `Failed`). [AG-07]
8. Heartbeat con app in primo piano e voce in esecuzione; `foregroundChanged` alla shell solo quando cambia. [AG-04, FE-04]
9. Offline gli eventi si accodano e il server li applica alla riconnessione con l'orario del primo gioco. [TR-04, AG-02]
10. Intervalli, schemi, nomi dei launcher, eseguibili vietati da configurazione. [NF-09]

## 7. Casi di test

### Automatici (PC di sviluppo)

`T0` = 2026-12-14T15:00:00Z, postazione a 3,00 €/h, minimo 30.

| Criterio | Tipo | Input | Atteso |
| --- | --- | --- | --- |
| 1 | xUnit `LaunchServiceTests` `[Theory]` | stato `Ready`; voce sconosciuta; voce non installata; doppio avvio entro 10 s | `not-allowed-in-state`, `unknown-item`, `not-installed`, `busy`. Trait `AG-07` |
| 2 | xUnit `LaunchCommandResolverTests` (registro finto) | `steam://rungameid/1172470` con gestore `"C:\Program Files (x86)\Steam\steam.exe" -- "%1"`; gestore senza `%1`; gestore `rundll32.exe url.dll,…`; gestore solo in `HKCU`; schema `https://…` | `steam.exe` con `-- "steam://rungameid/1172470"`; link aggiunto in fondo; rifiutato; rifiutato (non letto); rifiutato. Trait `AG-07`, `SC-03` |
| 2 | Ispezione (qa) | `Grep "CurrentUser\|HKEY_CURRENT_USER\|Registry.CurrentUser" src/Underdome.Agent/Launching` | nessuna occorrenza |
| 3 | xUnit `ProcessMonitorTests` (snapshot finto, journal reale) | giro 1 nessun gioco; giro 2 compare `FortniteClient-Win64-Shipping.exe` (2 processi); giro 3 compare `RocketLeague.exe`; riavvio dell'agente con Fortnite ancora aperto | un `FirstGameStarted` (Fortnite) e stato `InGame`; `GameStarted` (Rocket League); dopo il riavvio nessun `FirstGameStarted`. Trait `TR-03` |
| 3 | xUnit | Fortnite sparisce per 1 giro e ricompare; poi sparisce per 2 giri | nessun evento; poi `GameStopped`. Trait `AG-09` |
| 4 | xUnit | compaiono `EpicGamesLauncher.exe` (voce `Launcher`) e `Discord.exe` (voce `App`) | nessun evento; heartbeat con la voce del launcher in esecuzione. Trait `TR-03` |
| 4, 5 | xUnit integrazione (`CurrentUser`, `TestApp` come voce `Game` con matcher del suo nome, server in memoria) | sessione aperta a T0; avvio dalla pipe a T0+5m; il processo compare a T0+10m; chiusura a T0+50m | `FirstGameStarted` a T0+10m sul server; conto 40 min → **200 c** (caso obbligatorio "tempo prima del primo gioco"). Trait `TR-03`, `D-07` |
| 5 | xUnit | il processo del gioco compare senza alcuna `launchItem` | `FirstGameStarted`. Trait `TR-03` |
| 6 | xUnit `CatalogProcessMatcherTests` | voce con cartella `D:\Games\Fortnite\` e processo con percorso illeggibile; processo in sessione 0 con nome corrispondente | nessuna corrispondenza; ignorato. Trait `AG-09` |
| 6 | xUnit `ArchitectureTests` + ispezione | `Grep "MainModule\|\.Modules\b\|ReadProcessMemory\|PROCESS_VM" src/Underdome.Agent` | nessuna occorrenza. Trait `AG-11` |
| 7 | xUnit `LaunchTrackerTests` | avvio → compare `steam.exe` → compare il gioco; secondo caso 901 s senza gioco | `Requested`, `ProcessStarted`, `LauncherDetected`, `GameDetected`; `TimedOut`. Trait `AG-07` |
| 8 | xUnit `ForegroundTrackerTests` | `foregroundReport` pid del gioco, poi della shell, poi di un processo in un'altra sessione | heartbeat con il nome del gioco, poi `Underdome`, poi `null`; `foregroundChanged` due volte. Trait `AG-04` |
| 9 | xUnit integrazione | server scollegato; gioco compare a T0+10m; collegamento a T0+20m; chiusura a T0+70m | `FirstGameStarted` salvato con `OccurredAt` T0+10m; conto 60 min → **300 c**. Trait `TR-04` |
| 10 | Ispezione (qa) | `src/Underdome.Agent/appsettings.json` | schemi, nomi dei launcher, eseguibili vietati e intervalli presenti; nessuno nel codice |

### Collaudo sul PC pilota (con l'utente, NF-01)

Per ciascuno di Fortnite (EAC), League of Legends (Vanguard), Warzone (Ricochet), Rocket League:
1. Dalla schermata provvisoria "Avvia": il launcher si apre; durante login e aggiornamenti il pannello mostra la sessione **senza** tempo partito; all'apertura del gioco il tempo parte (TR-03). Annotare il ritardo tra comparsa del gioco e partenza del tempo (atteso ≤ 2–4 s).
2. Partita completa senza espulsioni né errori dell'anticheat (NF-01, AG-11).
3. Avviare lo stesso gioco dall'interno del launcher, senza "Avvia": il tempo parte lo stesso.
4. Aprire solo Steam o Discord: il tempo non parte.
5. Annotare per ogni gioco il nome reale del processo, il percorso, il gestore del link in `HKLM` e se `QueryFullProcessImageName` sul processo del gioco riesce o è negato (Q64).
6. CPU e memoria dell'agente in Gestione attività durante la partita (NF-03, misura definitiva in M7).

## 8. Vincoli e rischi

- **Anticheat (AG-11..13)**: l'agente non tocca la memoria né i thread dei giochi; legge il nome dall'elenco dei processi senza aprirli e, solo se serve un matcher di percorso, apre il processo con il diritto minimo `PROCESS_QUERY_LIMITED_INFORMATION` (lo stesso di Gestione attività). Alcuni anticheat proteggono il processo e negano anche questo: in quel caso vale solo il nome del file. Da verificare sul pilota (Q64).
- **Gestori dei link**: se un launcher registra il proprio schema solo in `HKCU` il link non si apre; soluzione: usare l'eseguibile del launcher con argomenti come comando della voce. Da verificare sul pilota.
- **Processo padre**: le voci con eseguibile hanno come processo padre l'agente (SYSTEM) anziché Esplora risorse; per i giochi con anticheat si consiglia di avviarli sempre tramite il launcher. Da verificare sul pilota.
- **Ritardo dell'inizio del tempo**: fino a un intervallo di scansione (2 s); a favore del cliente.
- **Nomi d'eseguibile ambigui**: un matcher troppo generico (es. `game.exe`) farebbe partire il tempo con il processo sbagliato; per questo Q65 vieta i caratteri jolly.
- Revisione `security-reviewer`: sì (avvio di processi, registro, accesso ai processi).

## 9. Fuori ambito

- Chiusura delle applicazioni e spegnimento (045).
- Avvio in manutenzione con account di sala e aggiornamenti (Fase 2).
- Statistiche dei giochi più usati (Fase 3).

## 10. Domande decise

| # | Domanda | Proposta consigliata | Alternative |
| --- | --- | --- | --- |
| Q62 | **Chi avvia le voci del catalogo e come si aprono i link dei launcher (`steam://…`).** La progettazione (§5) dice che l'agente avvia con `CreateProcessAsUser`; ma un link non è un eseguibile e va tradotto nel programma registrato per quello schema. | **(A)** L'agente avvia tutto come utente cliente; per i link legge il programma registrato **solo** in `HKLM` (non modificabile dal cliente), rifiuta interpreti di comandi e sostituisce `%1` con il link. Resta la progettazione approvata. | **(B)** L'agente approva la richiesta e manda alla shell il comando da aprire; la shell lo apre come farebbe Esplora risorse (`ShellExecute`): più naturale per i launcher (processo padre = shell), ma usa anche le registrazioni dell'utente (`HKCU`) e cambia §5. |
| Q64 | **Fino a dove l'agente può "guardare" i processi dei giochi.** Per riconoscere un gioco dal percorso, e per chiuderlo (045), bisogna aprire il processo; gli anticheat controllano chi apre i processi dei giochi. | Riconoscimento dal **nome** senza aprire il processo; apertura con il solo diritto `PROCESS_QUERY_LIMITED_INFORMATION` (come Gestione attività) quando un matcher è un percorso o una cartella; `PROCESS_TERMINATE` solo per chiudere un gioco che non si è chiuso da solo dopo `WM_CLOSE` (045). Mai lettura della memoria, moduli o thread. Verifica con i 4 giochi sul pilota. | (B) Solo nome del file, nessuna apertura dei processi dei giochi; per chiuderli solo `WM_CLOSE` (se il gioco non si chiude, resta aperto e la pulizia fallisce). |

## 11. Stato

`approvato` (2026-12-15). L'utente ha approvato in blocco tutte le proposte consigliate delle domande aperte Q61–Q77.

`implementato` (2026-12-15, `windows-agent-engineer`). Note di implementazione:
- Avvio (Q62 = A): `LaunchService` sostituisce il provvisorio del 041; `LaunchCommandResolver` legge il gestore solo con `ILauncherHandlerRegistry` (HKLM, vista 64 poi 32 bit), rifiuta gestori relativi, UNC, con `%`, inesistenti o in `Agent:Launch:ForbiddenHandlerExecutables`; `%1` (con o senza virgolette) diventa il link tra virgolette. `Agent:Launch:AllowedSchemes` può solo restringere l'elenco chiuso di `LaunchCommandShape` (validatore). Un avvio fallito libera subito la voce (niente `busy` dopo un errore).
- Riconoscimento (Q63, Q64): `ProcessMonitor` + `CatalogProcessMatcher`. Ordine: `Game` per nome, `Game` per percorso, poi `Launcher`/`App` per nome e percorso (D-34: un `.exe` sotto la cartella di un gioco conta come gioco anche se ha il nome di un launcher). Percorso solo se un matcher di percorso può decidere, una volta per (pid, nome). Esclusi dal riconoscimento il processo dell'agente e quello della shell collegata alla pipe (`ConnectedShellProcess`, impostato da `ShellPipeServer`).
- Primo gioco: prima l'evento nel journal (con la sessione, in `LocalSessionEvents`), poi `FirstGameStarted` → `InGame` con `TimeStartedAt`. Dopo un riavvio, `TimeStartedAt` o un `FirstGameStarted` della sessione nel journal bastano a non mandarne un secondo; se lo stato era rimasto indietro (crash tra evento e stato) si ricompone dall'evento. Una sessione nuova con un gioco già aperto manda `FirstGameStarted`.
- Primo piano: `ForegroundTracker` (anche `IRuntimeStatusProvider`); un pid di un'altra sessione o non ancora visto dal monitor non genera `foregroundChanged` (heartbeat senza app); nessuna notifica prima del primo `foregroundReport`; il pid si riesamina dopo ogni giro.
- Il test d'integrazione del criterio 4-5 chiama `ILaunchService` (lo stesso servizio della pipe, già coperta dai test del 041) e nasconde il TestApp dall'elenco dei processi fino a T0+10m con un decoratore di `IProcessSnapshot`.
- Ispezione del criterio 2: il test `LaunchingSources_NeverReadUserRegistry` cerca `HKEY_CURRENT_USER`, `Registry.CurrentUser`, `RegistryHive.CurrentUser`, `HKCU`; la parola `CurrentUser` da sola compare già in `Launching/UserProcessLauncher.cs` (classe `CurrentUserProcessLauncher` del 040, modalità di sviluppo) e non riguarda il registro.

File toccati: `src/Underdome.Agent/Launching/{LaunchCommandResolver,LaunchService,LaunchTracker}.cs` (nuovi), `src/Underdome.Agent/Processes/{CatalogProcessMatcher,ProcessMonitor,ForegroundTracker,RunningProcessView}.cs` (nuovi), `Configuration/AgentOptions.cs`, `Configuration/AgentOptionsValidator.cs`, `appsettings.json`, `Hosting/AgentHostBuilder.cs`, `Hosting/AgentLog.cs` (EventId 1901-1916), `Pipes/ShellServices.cs` (tolti i provvisori di avvio e primo piano), `Pipes/ShellPipeServer.cs`, `Pipes/ShellNotifier.cs`, `Shell/ShellNotifications.cs` (`IShellNotifier.Send`), `Connection/HeartbeatSender.cs` (solo commenti). Test: `tests/Underdome.Agent.Tests/{Launching/LaunchCommandResolverTests,Launching/LaunchServiceTests,Processes/ProcessMonitorTests,Processes/CatalogProcessMatcherTests,Processes/ForegroundTrackerTests,Support/ProcessFakes}.cs` (nuovi), `ArchitectureTests.cs`, `Configuration/AgentOptionsTests.cs`, `Pipes/PipeTests.cs`, `Support/{LinkFakes,AgentTestSupport,CommandFakes,PipeFakes}.cs`; `tests/Underdome.Agent.IntegrationTests/GameFlowTests.cs` (nuovo), `Support/AgentHarness.cs`.

`testato` (2026-12-18, `qa-engineer`). Verifica indipendente dal piano: criteri 1–2 `LaunchServiceTests`, `LaunchCommandResolverTests` (ispezione: nessuna lettura di `HKCU` in `Launching`, test `LaunchingSources_NeverReadUserRegistry`); 3–5 `ProcessMonitorTests` e `GameFlowTests` (200 c); 6 `CatalogProcessMatcherTests`, `ArchitectureTests`; 7 `LaunchServiceTests` (Requested, ProcessStarted, LauncherDetected, GameDetected, TimedOut, Failed: il caso `LaunchTrackerTests` del piano è coperto qui); 8 `ForegroundTrackerTests`; 9 `ProcessMonitorTests.Offline_…` e `GameFlowTests.OfflineGame…_Bill300Cents`; 10 `AppSettings_LaunchAndProcesses_BoundFromVersionedFile`.

- Modifica di qa a `GameFlowTests` (solo configurazione del test): `Agent:Processes:ScanIntervalSeconds` = 30 invece di 2, perché il test chiama `ScanAsync` nei momenti che contano e con 2 s ogni passo di 10 s simulati faceva 5 elenchi reali dei processi (1–2 minuti per test sotto carico, a rischio delle attese di 15 s). Il riconoscimento periodico resta coperto da `ProcessMonitorTests`.
- Suite: `./scripts/ci.ps1` verde (build Release 0 avvisi; xUnit 2 450 passati, 0 falliti, 1 saltato [`PublishedStation_HasOnlyAllowedNativeBinaries_AndNoDrivers`, senza `artifacts/station`]: Domain 740, Agent 303, Agent.IntegrationTests 19, Shell 126, Server 1 262; Vitest 400 [design-system 90, client-ui 65, panel 245]; Pester 202, 0 falliti; PSScriptAnalyzer pulito); `dotnet test Underdome.sln` ripetuto 5 volte di fila: 5 su 5 verdi, ognuna con 2 450 passati, 0 falliti, 1 saltato.
- Da collaudare sul PC pilota: guida `docs/guides/pilot-m4-agent-shell.md` §12 (esiti in `docs/06-collaudo-pilota.md`): voci 7a–7d (tutti i passi, compreso il ritardo tempo/gioco e l'esito di `QueryFullProcessImageName`, Q64) e voce 9.

**Stato finale: `chiuso` (2026-12-29).** M4 chiusa: QA verificato, revisione di sicurezza approvata con riserve (rilievi rimandati a M6 in `docs/02-piano-di-lavoro.md`), prova generale tablet + PC di Max riuscita (`docs/06-collaudo-pilota.md`).
