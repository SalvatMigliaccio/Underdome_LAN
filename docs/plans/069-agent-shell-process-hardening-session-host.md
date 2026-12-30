# 069 – Agente: shell protetta (N-1, N-3, N-4, N-5) e segnaposto della shell di Winlogon

## 1. Obiettivo

Chiudere i rilievi rimandati sulla shell sorvegliata (N-1 descrittore di processo ristretto, N-3 handle di creazione, N-4 terminazione delle shell estranee, N-5 avviso di adozione) e fornire il programma che Winlogon avvierà come shell dell'utente cliente (`Underdome.SessionHost.exe`, Q112), così la regola Q93 resta valida anche dopo il lockdown del piano 072.

## 2. Requisiti

- Milestone **M6**, casella "Rilievi di sicurezza rimandati da M4" (N-1, N-3, N-4, N-5, "Shell di Winlogon dell'utente cliente: conflitto con Q93"); prepara la casella AG-06 di M4 (chiusa dal 072).
- **SC-01**, **AG-06**, **AG-07**, **AG-08**, **AG-11**, **AG-12**, **AG-04**, **NF-09**, **Q93**, **Q67**.

## 3. Lato

**Postazione**: `src/Underdome.Agent`, nuovo progetto `src/Underdome.SessionHost`, test in `tests/Underdome.Agent.Tests` e `tests/Underdome.Agent.IntegrationTests`; guida `docs/guides/pilot-m6-lockdown.md` (§5.6).

## 4. Implementatore

**`windows-agent-engineer`**. Primo piano di M6, nessuna dipendenza. Il **072** (`lockdown-engineer`) dipende da §5.1 (eseguibile e nome del progetto da pacchettizzare e impostare come shell di Winlogon).

Ordine di M6: **069 → 070 → 071** (agente) → **072 → 073** (lockdown); **074** (server) e **075** (pannello) in qualunque momento, il 075 dopo aver fissato i codici di 069 e 071.

## 5. Progettazione

### 5.1 Segnaposto della shell di Winlogon (solo con Q112 = A)

Il problema (054 §8): se Winlogon avviasse `Underdome.Shell.exe` come shell dell'utente, quella copia non passerebbe dal filtro dell'ambiente e con Q93 = A sarebbe trattata come estranea a ogni accesso (terminata, avviso `foreign-shell`, lampo nero).

- Nuovo progetto `src/Underdome.SessionHost/Underdome.SessionHost.csproj`: `net10.0-windows`, `OutputType=WinExe` (nessuna console), nessun riferimento ad altri progetti, nessun pacchetto NuGet, nessuna WPF/WinForms, `InvariantGlobalization`, pubblicazione come la shell (`scripts/publish-station.ps1` lo aggiunge nel 072).
- `Program.Main`: attende per sempre (`Thread.Sleep(Timeout.Infinite)`), nessuna finestra, nessun file, rete, registro, configurazione o log. Muore con il logout.
- L'agente **non** lo riconosce né lo sorveglia: la shell vera resta solo quella avviata dall'agente; Q93 invariata.
- Aggiunto a `Underdome.sln`. Test di architettura nuovo `SessionHostArchitectureTests` (in `Underdome.Agent.Tests`): l'assembly non ha P/Invoke, non referenzia altri assembly del progetto, ha un solo tipo con `Main`.
- Dopo la chiusura la sessione principale aggiorna `docs/04-progettazione-tecnica.md` §1 (tabella dei progetti) e §5.

### 5.2 N-1: descrittore ristretto per processo e thread della shell

- `Interop/NativeSessions.StartProcessAsSessionUser` riceve un parametro facoltativo `ProcessSecurity? security`. Se presente, passa a `CreateProcessAsUserW` due `SECURITY_ATTRIBUTES` (`bInheritHandle = false`) al posto di `IntPtr.Zero` per `lpProcessAttributes` e `lpThreadAttributes`. Nessun import nuovo.
- Nuovo `Shell/ShellProcessSecurity.cs`: costruisce i descrittori con le classi gestite (`RawSecurityDescriptor`, `GetBinaryForm`, memoria fissata per la durata della chiamata), DACL protetta:

| Oggetto | SYSTEM (`S-1-5-18`) | Cliente (SID della sessione) | OWNER RIGHTS (`S-1-3-4`) |
| --- | --- | --- | --- |
| Processo | `PROCESS_ALL_ACCESS` | `SYNCHRONIZE \| PROCESS_QUERY_LIMITED_INFORMATION` (`0x00101000`) | stesso del cliente |
| Thread | `THREAD_ALL_ACCESS` | `SYNCHRONIZE \| THREAD_QUERY_LIMITED_INFORMATION` (`0x00100800`) | stesso del cliente |

- Solo per la shell (`ShellSupervisor`); le voci del catalogo restano come oggi (giochi e anticheat non si toccano).
- Configurazione `Agent:Shell:RestrictProcessAccess` (bool, predefinito `true`, Q114). Con `false`: `Warning` all'avvio (nuovo EventId nel blocco della shell) e avviso `AgentError` `shell-unrestricted` una volta per avvio dell'agente.
- L'implementatore verifica nel codice di `src/Underdome.Shell` che la shell non apra il proprio processo per PID con diritti oltre quelli concessi (`Process.GetCurrentProcess().MainModule`, `Process.GetProcessById(Environment.ProcessId)` con accessi in lettura della memoria): eventuali usi si sostituiscono con alternative sul pseudo-handle o su `Environment.ProcessPath`.

### 5.3 N-3: sorveglianza sull'handle di creazione; adozione ricontrollata sull'handle

- `LaunchedProcess` acquisisce un `SafeProcessHandle? Handle` (di proprietà del chiamante), valorizzato solo se il chiamante lo chiede (`keepHandle: true`, usato dalla shell). `NativeSessions` non chiude più l'handle del processo in quel caso (il thread sì).
- `IProcessExitWaiter` aggiunge `IProcessExitWatch Watch(SafeProcessHandle handle, int processId)`: attesa con `RegisterWaitForSingleObject` su un `SafeWaitHandle` duplicato dal `SafeProcessHandle` (API gestite, nessun import). Il supervisore pubblica `SupervisedShellProcess.Set(pid)` solo dopo `Watch`, così sparisce l'intervallo tra creazione e apertura del 054.
- **Adozione** (primo controllo, Q93): un solo `Kernel32.OpenProcess(pid, QueryLimitedInformation | Synchronize)` (l'enum chiuso diventa combinabile come `[Flags]`, `Terminate` resta separato e non combinabile, test esistente adattato); sullo **stesso handle**: percorso con `QueryFullProcessImageNameW(handle)`, sessione con `ProcessIdToSessionId(pid)` (affidabile perché l'handle aperto impedisce il riuso del PID), utente con `OpenProcessToken(handle, TOKEN_QUERY)` + `GetTokenInformation(TokenUser)` = SID del cliente. Se uno non torna: non adottata, trattata come estranea (§5.4). Poi `Watch(handle, pid)` e `Set(pid)`.
- Import nuovi in `NativeApiAllowlist`: `kernel32!ProcessIdToSessionId`, `advapi32!OpenProcessToken` (già previsti dal 040, mai aggiunti).

### 5.4 N-4: terminare la shell estranea anche senza sorveglianza

In `TerminateForeignAsync` il tentativo `IProcessTerminator.TryTerminate(pid)` avviene **sempre**, anche se `TryWatch`/`OpenProcess` per la sorveglianza falliscono. Senza handle di attesa l'uscita si verifica con `IProcessSnapshot` ogni 100 ms fino a `ForeignShellExitTimeoutMilliseconds`. Esito nel log (`ForeignShellTerminated` con `watched: true|false`; `ProcessTerminateFailed` se fallisce) e avviso `foreign-shell` come oggi.

### 5.5 N-5: avviso per la shell adottata (Q113 = A)

All'adozione del primo controllo: `ReportAlert(AgentError, "shell-adopted", <testo italiano dalle risorse>)`, al più uno per avvio dell'agente, più un `Information` nel log. La vita di una shell adottata è comunque limitata alla sessione del cliente: il logout della pulizia (071) la chiude.

### 5.6 Guida M6

Se `docs/guides/pilot-m6-lockdown.md` non esiste, crearla con questo scheletro (ogni piano scrive solo la propria sezione; esiti in `docs/06-collaudo-pilota.md`):

1. Prerequisiti e ordine di esecuzione (072) · 2. Lockdown: utente, accesso automatico, shell, scorciatoie (072) · 3. AppLocker: audit, rapporto, applicazione (073) · 4. Shell protetta e adozione (069) · 5. Ambiente dal profilo (070) · 6. Profilo usa-e-getta e pulizia dei launcher, test SC-09 (071) · 7. Avvisi nel pannello (075) · 8. Riprova pulizia con comandi scaduti (074) · 9. Rimozione del lockdown (072, 073).

Questo piano scrive la §4 con i passi di §7.2.

### 5.7 File

- **Creare**: `src/Underdome.SessionHost/{Underdome.SessionHost.csproj,Program.cs}`, `src/Underdome.Agent/Shell/ShellProcessSecurity.cs`, test nuovi.
- **Modificare**: `Interop/{NativeSessions,Kernel32,AdvApi32}.cs`, `Launching/UserProcessLauncher.cs`, `Processes/ProcessSnapshot.cs`, `Shell/ShellSupervisor.cs`, `Configuration/{AgentOptions,AgentOptionsValidator}.cs`, `Hosting/AgentLog.cs`, `appsettings.json`, `Underdome.sln`; test `NativeApiAllowlist`, `ArchitectureTests`, `ShellSupervisorTests`, `UserProcessLauncherTests`.

## 6. Criteri di accettazione

1. `Underdome.SessionHost.exe` esiste, non apre finestre, non ha P/Invoke né riferimenti ad altri progetti e resta in esecuzione finché non viene terminato. [AG-06, AG-11] (Q112 = A)
2. In `Wts` la shell nasce con DACL protetta di processo e thread esattamente come in tabella §5.2; le voci del catalogo nascono senza descrittore. Con `RestrictProcessAccess = false` niente descrittore, `Warning` e avviso `shell-unrestricted`. [SC-01, AG-07] (Q114)
3. Il PID della shell avviata si pubblica solo dopo una sorveglianza costruita sull'handle di creazione; nessuna riapertura per PID. [SC-01]
4. L'adozione al primo controllo apre il processo una volta sola e verifica percorso, sessione e utente su quell'handle; un controllo fallito → shell estranea. [SC-01, Q93]
5. Una shell estranea non sorvegliabile viene comunque terminata (tentativo registrato) e sostituita entro `ForeignShellExitTimeoutMilliseconds` + `RestartDelayMilliseconds`. [SC-01, AG-08]
6. Ogni adozione produce un solo avviso `shell-adopted` per avvio dell'agente. [AG-04] (Q113 = A)
7. Import nativi: solo l'elenco aggiornato (`ProcessIdToSessionId`, `OpenProcessToken` in più); `OpenProcess` solo dal wrapper con diritti chiusi; nessun `MainModule`/`Modules`/`PROCESS_VM_*` in agente e shell. [AG-11, AG-12]
8. Riavvio della shell entro 3 s invariato. [AG-08]
9. Guida §4 scritta con comandi ed esiti attesi. [D-15]

## 7. Casi di test

### 7.1 Automatici

| Criterio | Tipo | Input | Atteso |
| --- | --- | --- | --- |
| 1 | xUnit `SessionHostArchitectureTests` | assembly `Underdome.SessionHost` | nessun `DllImport`/`LibraryImport`, riferimenti solo BCL, `OutputType` WinExe. Trait `AG-11` |
| 1 | xUnit integrazione (processo reale) | avvio di `Underdome.SessionHost.exe`, attesa 2 s, `Kill` | ancora vivo dopo 2 s, nessuna finestra (`MainWindowHandle == 0`). Trait `AG-06` |
| 2 | xUnit `ShellProcessSecurityTests` | SID cliente fittizio | SDDL del descrittore di processo e thread uguale all'atteso (ACE, maschere, `P` protetta), forma binaria valida (round-trip con `RawSecurityDescriptor`). Trait `SC-01` |
| 2 | xUnit `UserProcessLauncherTests` (API nativa finta) | avvio della shell; avvio di una voce del catalogo; opzione `false` | descrittore passato solo alla shell; con `false` nessun descrittore, `Warning`, avviso `shell-unrestricted` una volta. Trait `SC-01`, `NF-09` |
| 3 | xUnit `ShellSupervisorTests` (fake) | avvio riuscito con handle | `Watch(handle)` prima di `Set(pid)`; nessuna chiamata `TryWatch(pid)`. Trait `SC-01` |
| 4 | xUnit | adozione: percorso diverso sull'handle; sessione diversa; SID diverso; tutto giusto | primi tre: terminata come estranea; ultimo: adottata, un solo `OpenProcess`. Trait `SC-01` |
| 5 | xUnit | estranea con `TryWatch` nullo e terminazione riuscita; poi terminazione fallita | `TryTerminate` chiamato in entrambi; uscita rilevata dallo snapshot; nel secondo `ProcessTerminateFailed` e avvio della propria dopo l'attesa. Trait `AG-08` |
| 6 | xUnit | due adozioni nello stesso avvio (sessione che cambia) | un solo `shell-adopted`. Trait `AG-04` |
| 7 | xUnit `ArchitectureTests`, `ForbiddenApiSourceScanTests` | assembly e sorgenti di agente e shell | elenco aggiornato verde, nessuna API vietata. Trait `AG-11`, `AG-12` |
| 8 | xUnit integrazione esistente `ShellSupervisorProcessTests` | come nel 040 | verde. Trait `AG-08` |
| 9 | Revisione qa | guida §4 | presente |

Casi `billing-rules`: non applicabili.

### 7.2 Collaudo sul PC pilota (con l'utente, prima che AppLocker sia in Enforce)

1. Process Explorer **non** elevato avviato dal cliente (da un prompt aperto prima del lockdown, o con `runas /user:<cliente>` da amministratore): proprietà di `Underdome.Shell.exe` → Threads e Memory "Access denied", "Kill Process" negato.
2. Process Explorer elevato: scheda Security della shell = SYSTEM controllo completo; cliente e OWNER RIGHTS solo Synchronize e Query limited information.
3. WebView2 funziona: schermata di blocco, home, avvio di un gioco, navigazione col controller (AG-07). Se WebView2 non parte: annotare l'errore, impostare `RestrictProcessAccess = false` in `appsettings.Local.json`, verificare l'avviso `shell-unrestricted` e riportare il caso (rilavoro del piano).
4. `Restart-Service Underdome.Agent` con la shell aperta: la shell resta, avviso `shell-adopted` sul pannello (dopo il 075 con testo dedicato).
5. Chiusura della shell da amministratore: nuovo processo entro 3 s (`ShellRestarted`, EventId 1754).
6. Dopo il 072: accesso automatico del cliente → in Gestione attività (da amministratore) `Underdome.SessionHost.exe` e una sola `Underdome.Shell.exe` nella sessione del cliente, nessun `explorer.exe`, nessun avviso `foreign-shell`.

## 8. Vincoli e rischi

- **Anticheat**: nessun hook o iniezione; il descrittore riguarda solo il processo della shell, creato da noi. Giochi e anticheat non cambiano.
- **WebView2 e descrittore**: il processo browser di WebView2 potrebbe aprire il processo ospite con diritti non concessi; per questo l'opzione di §5.2 e il passo 3 del collaudo.
- **Residuo**: gli oggetti creati dalla shell (mutex, processi figli di WebView2) usano la DACL predefinita del token del cliente. Il controllo principale contro il codice del cliente in quei processi è AppLocker sulle DLL (073).
- **Nuovo progetto**: modifica architetturale (tabella dei progetti in `04` §1) da approvare con Q112.
- **PC di sviluppo**: `CreateProcessAsUserW` con descrittore non si prova senza SYSTEM; coperto da test con API finte e dal pilota.
- Revisione **`security-reviewer`**: sì.
- **M-6, rischio residuo (revisione di sicurezza M6, 2026-12-30, solo annotato)**: `Underdome.SessionHost.exe` nasce con la DACL predefinita del cliente, quindi il cliente lo può terminare. Nessun impatto atteso (non fa nulla, la shell vera la avvia e sorveglia l'agente); da confermare sul pilota che Winlogon non reagisca (logout o riavvio della shell di Winlogon) alla sua chiusura. La DACL dei thread della shell vera è corretta dal piano 077 (I-1).

## 9. Fuori ambito

- Impostazione della shell di Winlogon, accesso automatico, pacchettizzazione del segnaposto (072).
- Ambiente dal profilo (070), profilo usa-e-getta (071), AppLocker (073).

## 10. Domande aperte

| # | Domanda | Proposta consigliata | Alternative |
| --- | --- | --- | --- |
| Q112 | **Cosa avvia Winlogon come shell dell'utente cliente, visto che con Q93 l'agente chiude ogni shell che non ha avviato lui?** | **(A) Un segnaposto `Underdome.SessionHost.exe`** che non fa nulla e resta aperto: niente Esplora risorse, niente desktop; la shell vera la avvia sempre l'agente (ambiente filtrato, handle di creazione, descrittore ristretto). Q93 resta com'è. Costo: un progetto minuscolo in più. | **(B) `Underdome.Shell.exe` come shell di Winlogon**, e l'agente adotta la shell trovata in una sessione appena aperta entro N secondi dall'accesso: cambia Q93, la prima copia non ha ambiente filtrato né descrittore ristretto (il profilo però è nuovo). **(C) Un programma di Windows che esce subito** come shell: niente codice nuovo, ma il comportamento di Winlogon senza shell va verificato sul pilota e potrebbe riavviarla di continuo. |
| Q113 | **Shell adottata dopo un riavvio dell'agente (N-5).** | **(A) Avviso `shell-adopted` al pannello**, una volta per avvio dell'agente; la shell adottata muore comunque al logout della pulizia (071). | **(B) Adottare solo se il processo padre non è del cliente**: serve un'API in più (elenco processi con il padre) e il padre spesso non esiste più, quindi è poco affidabile. **(C) Entrambe.** |
| Q114 | **Se il descrittore ristretto (N-1) impedisce a WebView2 di partire sul pilota?** | **(A) Opzione `Agent:Shell:RestrictProcessAccess` (predefinita attiva)**, disattivabile solo da `appsettings.Local.json` con avviso al pannello, finché un rilavoro non trova i diritti minimi. | **(B) Nessuna opzione**: se WebView2 non parte, si corregge il codice prima di andare avanti (pilota fermo nel frattempo). |

## 11. Stato

`testato` (2026-12-30, `qa-engineer`). Verifica qa: criteri 1–8 coperti da test automatici verdi (criterio 9: guida §4 presente); collaudi di §7.2 nella skill `pilot-pc-checklist` (M6 – shell protetta), da collaudare sul PC pilota. Aggiunto da qa: `Underdome.SessionHost.exe` in `allowedNativeExecutables` di `tests/Underdome.Agent.Tests/Architecture/anticheat-constraints.json` (senza, `PublishedStation_HasOnlyAllowedNativeBinaries_AndNoDrivers` falliva sul pacchetto reale) e controllo della DLL del segnaposto nel pacchetto.

Prima: `implementato` (2026-12-30, `windows-agent-engineer`). Approvato il 2026-12-30 dall'utente; risposte nella sezione "Decisioni dell'utente" qui sotto.

Nota d'implementazione:

- **§5.1** `src/Underdome.SessionHost` (WinExe, `InvariantGlobalization`, `StartupHookSupport=false`, nessun riferimento, pacchetto o P/Invoke) aggiunto a `Underdome.sln` nella cartella `src`; riferito da `Underdome.Agent.Tests` e `Underdome.Agent.IntegrationTests` (lock file aggiornati). `publish-station.ps1` non toccato (072). `RepoFiles.StationProjects` include anche `Underdome.SessionHost`, così la scansione delle API vietate e dei pacchetti copre anche il segnaposto.
- **§5.2** `Shell/ShellProcessSecurity.cs` (DACL `D:P(A;;0x1fffff;;;SY)(A;;0x101000;;;<cliente>)(A;;0x101000;;;OW)`, thread `0x100800`); `IUserProcessLauncher.StartShellAsync` (al posto del parametro `keepHandle`: descrittore e handle solo per la shell); `SessionProcessStarter`/`NativeSessions.StartProcessAsSessionUser` ricevono `ProcessSecurity?` e `keepHandle` e passano `SECURITY_ATTRIBUTES` (struttura nuova in `AdvApi32`, nessun import nuovo). `Agent:Shell:RestrictProcessAccess` (predefinita `true`), EventId 1761 `ShellProcessAccessUnrestricted`, avviso `shell-unrestricted` una volta per avvio. Testi degli avvisi in `ShellAlertTexts` (l'agente non ha file `.resx`; stesso schema di `CleanupMessages`). Verifica nel codice della shell: nessun `MainModule`, nessuna apertura del proprio processo oltre `PROCESS_QUERY_LIMITED_INFORMATION` (`ProcessIdToSessionId` sul proprio PID, ripiego su `Process.SessionId` dall'elenco): nessuna modifica a `src/Underdome.Shell`.
- **§5.3** `LaunchedProcess.Handle` (`SafeProcessHandle`); `IProcessExitWaiter.Watch(handle, pid)` con `RegisterWaitForSingleObject` su un `SafeWaitHandle` **non proprietario** dell'handle, tenuto vivo con `DangerousAddRef` (scostamento: non un duplicato, perché `DuplicateHandle` richiederebbe un import). Adozione con `IProcessInspector`/`NativeProcessInspector`: un `OpenProcess(QueryLimitedInformation | Synchronize)` (enum `[Flags]` con `None` rifiutato, `Terminate` non combinabile); `Kernel32.OpenProcess` ora restituisce `SafeProcessHandle`. `ProcessIdToSessionId` e `OpenProcessToken` erano gia' nell'elenco (041): nessuna voce nuova, solo i commenti. In `CurrentUser` la shell porta l'handle di `Process.Start`; solo in `CurrentUser` un avvio senza handle ripiega su `TryWatch(pid)`, in `Wts` vale come uscita. EventId 1762 `ShellAdoptionRejected`.
- **§5.4** terminazione sempre tentata; uscita delle estranee non sorvegliabili controllata nell'elenco ogni 100 ms; `ForeignShellTerminated` con `watched`.
- **§5.5** avviso `shell-adopted` solo per l'adozione al primo controllo, al piu' uno per avvio dell'agente (in `CurrentUser` le adozioni successive non generano avvisi, test esistente invariato).
- **§5.6** guida `docs/guides/pilot-m6-lockdown.md` gia' creata dal 074 con lo scheletro corretto: scritta solo la §4.

## Decisioni dell'utente (2026-12-30)

Q112 = A (segnaposto `Underdome.SessionHost.exe`, Q93 invariata), Q113 = A (avviso `shell-adopted`), Q114 = A (opzione `Agent:Shell:RestrictProcessAccess` attiva di default).

**Stato finale: `chiuso` (2026-12-30).** M6 chiusa nello sviluppo: QA "verificato", revisione di sicurezza approvata (con riserve annotate). Collaudo sul PC pilota: `docs/guides/pilot-m6-lockdown.md`.
