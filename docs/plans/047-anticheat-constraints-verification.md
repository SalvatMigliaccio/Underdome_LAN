# 047 – Verifica dei vincoli anticheat su agente e shell (AG-11..13) e collaudo M4 sul PC pilota

## 1. Obiettivo

Chiudere M4 con una verifica automatica e permanente che agente e shell usano solo le API ammesse (nessun hook, iniezione, accesso alla memoria, input simulato, finestra sopra i giochi, scorciatoia intercettata nel codice), e con la procedura di collaudo sul PC pilota che prova i 4 giochi con anticheat insieme all'agente e alla shell.

## 2. Requisiti

- Milestone: **M4**, casella 5 ("nessun hook, nessuna iniezione") e collaudo pilota di tutta la milestone.
- **AG-11**, **AG-12**, **AG-13**, **D-05**, **NF-01** (Fortnite, League of Legends, Warzone, Rocket League), **NF-03** (prima misura), **D-15**; collaudo di **AG-01..10**, **TR-03**, **WL-05** secondo i piani 036–046.
- Rimandato dalla revisione M1: "test più severi contro il codice nativo in agente e shell".

## 3. Lato

**Postazione**: `tests/Underdome.Agent.Tests`, `tests/Underdome.Shell.Tests`, documentazione `docs/guides/pilot-m4-agent-shell.md` (sezione collaudo) e `docs/06-collaudo-pilota.md` (modello degli esiti).

## 4. Implementatore

**`windows-agent-engineer`**. Ultimo piano di M4: dipende da **036–046**.

## 5. Progettazione

### 5.1 Elenco chiuso definitivo degli import nativi

`NativeApiAllowlist` di agente e shell fissati come unione esatta di quanto dichiarato nei piani 040, 041, 042, 045 (nessuna voce in più). Ogni voce con commento `// Req: AG-12` e il piano che la giustifica. Test: un import non in elenco **o** una voce in elenco non più usata fanno fallire il test (l'elenco resta minimo).

### 5.2 Scansione del sorgente (`tests/Underdome.Agent.Tests/ForbiddenApiSourceScanTests.cs`)

Test xUnit che legge tutti i `.cs` e `.xaml` sotto `src/Underdome.Agent` e `src/Underdome.Shell` (escludendo `obj/`, `bin/`) e fallisce se compare uno di questi testi (fuori dai commenti `// Req:` che li citano come divieto): `SetWindowsHookEx`, `SetWinEventHook`, `RegisterHotKey`, `RegisterRawInputDevices`, `ReadProcessMemory`, `WriteProcessMemory`, `VirtualAllocEx`, `VirtualProtectEx`, `CreateRemoteThread`, `NtCreateThreadEx`, `QueueUserAPC`, `SetThreadContext`, `DebugActiveProcess`, `LoadLibrary`, `SendInput`, `keybd_event`, `mouse_event`, `DeviceIoControl`, `.MainModule`, `.Modules`, `PROCESS_VM_`, `PROCESS_ALL_ACCESS`, `PROCESS_CREATE_THREAD`, `Topmost="True"`, `Topmost = true`, `WS_EX_TOPMOST`, `HWND_TOPMOST`, `SetWindowPos`, `SetParent`, `SetWindowLong`, `CreateService`, `sc.exe`. Elenco in un file di dati del test, con il motivo per ogni voce. Anche i riferimenti a pacchetti NuGet vengono confrontati con un elenco ammesso (`Microsoft.Extensions.*`, `Microsoft.AspNetCore.SignalR.Client`, `Microsoft.Data.Sqlite`, `System.Security.Cryptography.ProtectedData`, `Microsoft.Web.WebView2`).

### 5.3 Verifiche sui binari pubblicati

Test che esamina gli assembly prodotti da `publish-station.ps1` (se presenti in `artifacts/station`, altrimenti saltato con messaggio): nessun file `.sys`, nessun driver, nessun DLL nativo oltre a `e_sqlite3.dll` e a quelli del pacchetto WebView2 (`WebView2Loader.dll`) — elenco chiuso.

### 5.4 Procedura di collaudo M4 (sezione della guida e modello in `docs/06-collaudo-pilota.md`)

Tabella da compilare dall'utente (data, versione, esito, note) con, in ordine:
1. Installazione e avvio senza accesso (046).
2. Registrazione (036), collegamento, cavo staccato 2 min (037).
3. Richiesta di accesso, accettazione, fine sessione, conto, pulizia con consenso (038).
4. Catalogo e installati (039).
5. Shell: schermo intero, non elevata, riavvio ≤ 3 s misurato 3 volte, ciclo di crash (040, 042).
6. Pipe: client estraneo rifiutato (041).
7. Per **ciascuno** dei 4 giochi: avvio dalla shell, tempo che parte solo al gioco, partita completa **senza espulsioni né avvisi dell'anticheat**, chiusura dal pannello, esito di `QueryFullProcessImageName` e di `PROCESS_TERMINATE` (044, 045, Q64).
8. Spegni, Wake-on-LAN, Riavvia, Termina sessione e spegni (045).
9. CPU e memoria di agente e shell durante una partita (NF-03, prima misura; quella definitiva in M7).
10. Prove di fuga **non** in M4 (Win, Ctrl+Alt+Canc, AppLocker): annotate come "rimandate a M6".
Esito "passato" solo con tutte le voci verdi, come da `pilot-pc-checklist`; altrimenti problema con l'ID del requisito e nessuna estensione a 3 postazioni.

## 6. Criteri di accettazione

1. Gli import nativi di agente e shell coincidono esattamente con gli elenchi chiusi. [AG-12]
2. La scansione del sorgente non trova nessuna API o proprietà vietata; aggiungerne una fa fallire la suite. [AG-11, AG-13]
3. Solo pacchetti e DLL native ammessi; nessun driver. [AG-11, D-05]
4. La guida di collaudo M4 è completa e il modello degli esiti è pronto in `docs/06-collaudo-pilota.md`. [NF-01, D-15]
5. `./scripts/ci.ps1` verde. [AG-11..13]

## 7. Casi di test

### Automatici (PC di sviluppo)

| Criterio | Tipo | Input | Atteso |
| --- | --- | --- | --- |
| 1 | xUnit `ArchitectureTests` (agente e shell) | assembly compilati | verdi. Trait `AG-12` |
| 1 | xUnit (prova di regressione del test) | assembly di prova del test con un `LibraryImport("user32", "SetWindowsHookExW")` | il controllo lo segnala (verifica che il test funzioni). Trait `AG-11` |
| 2 | xUnit `ForbiddenApiSourceScanTests` | sorgenti reali; file temporaneo di prova con `Topmost = true` passato alla funzione di scansione | nessuna violazione; violazione trovata. Trait `AG-11`, `AG-13` |
| 3 | xUnit | `.csproj` di agente e shell; `artifacts/station` se presente | solo pacchetti e DLL ammessi. Trait `D-05` |
| 5 | Comando (qa) | `./scripts/ci.ps1` | verde |

### Collaudo sul PC pilota

La procedura di 5.4, eseguita dall'utente; gli esiti si scrivono in `docs/06-collaudo-pilota.md`.

## 8. Vincoli e rischi

- I test statici non provano che un anticheat accetti l'agente: lo prova solo la partita completa sul pilota (NF-01). Se un anticheat reagisce, si apre un problema con `AG-11` e si torna al piano coinvolto.
- La scansione per testo può dare falsi positivi nei commenti: le eccezioni ammesse sono solo righe di commento `// Req: AG-1x`.
- Revisione `security-reviewer`: sì, è la revisione finale di M4 su tutti i piani 034–047.

## 9. Fuori ambito

- Blocco delle scorciatoie di Windows con criteri e registro, AppLocker, prove di fuga (M6).
- Misure definitive NF-01..04 su 3 postazioni (M7).

## 10. Domande decise

Nessuna specifica di questo piano.

## 11. Stato

`approvato` (2026-12-15). L'utente ha approvato in blocco tutte le proposte consigliate delle domande aperte Q61–Q77.

`implementato` (2026-12-18, `windows-agent-engineer`).

Note di implementazione:
- **5.1** Gli elenchi chiusi coincidono esattamente con gli import: agente 19 voci (piani 040, 041, 045), shell 10 voci (piano 042), ognuna con `// Req: AG-12` e il piano. Lettura degli import condivisa in `NativeImportInspector` (file collegato anche nei test della shell); nuovi test "voce non più usata" per agente e shell e prova di regressione con la sonda `ForbiddenImportProbe` (`LibraryImport("user32", EntryPoint = "SetWindowsHookExW")`, solo nell'assembly dei test, mai chiamata).
- **5.2** Scansione di `.cs` e `.xaml` di agente e shell con i 32 testi del piano più `AddHook(` (consolidato dal vecchio test della shell, piano 042, par. 5.9), in `Architecture/anticheat-constraints.json` con il motivo per ogni voce. Consolidamento: tolti `AgentSources_NeverReadProcessModulesOrMemory` (agente) e `ShellSources_NoHotKeysHooksOrSimulatedInput` (shell), ora coperti dalla scansione; restano i controlli specifici (Topmost con espressione regolare e attributi di `MainWindow.xaml`, chiamanti di `OpenProcess`/`PostMessageW`, uso di `Terminate`, spegnimento). Unica occorrenza trovata: un commento di documentazione in `src/Underdome.Shell/Interop/NativeProcesses.cs:10` che citava `Process.MainModule` come divieto (non codice): riformulato senza cambiare il codice.
- **5.2** Pacchetti: `PackageReference` di agente, shell e progetti riferiti (Contracts, Domain) più `Directory.Build.props`/`Directory.Packages.props` confrontati con i 5 modelli ammessi.
- **5.3** DLL pubblicate: `artifacts/station` (o la variabile `UNDERDOME_STATION_ARTIFACTS`); prova saltata con messaggio se assente. Nativi riconosciuti dall'intestazione PE (assenza di metadati .NET): DLL solo `e_sqlite3.dll` e `WebView2Loader.dll`, eseguibili nativi solo gli apphost `Underdome.Agent.exe` e `Underdome.Shell.exe` (aggiunti all'elenco chiuso perché nativi per costruzione), nessun `.sys`/`.inf`/`.cat`. Verificato su una pubblicazione `-r win-x64` nella cartella temporanea: verde; i `packages.lock.json` modificati dalla pubblicazione sono stati ripristinati.
- **5.4** Procedura in `docs/guides/pilot-m4-agent-shell.md`, paragrafo 12; modello degli esiti in `docs/06-collaudo-pilota.md` (nuovo).
- Suite: build 0 avvisi. `dotnet test Underdome.sln` con tutti i progetti in parallelo: verdi tutti tranne il test d'integrazione temporizzato `ShellSupervisorProcessTests.RealShellKilledThreeTimes_NewProcessWithinThreeSecondsEachTime` (budget reale di 3 s, fallito in 2 giri su 2 sotto il carico dei test del server; verde da solo). File non toccato da questo piano e già modificato nell'area di lavoro: da guardare per `qa-engineer`.

File toccati: `tests/Underdome.Agent.Tests/ArchitectureTests.cs`, `tests/Underdome.Agent.Tests/NativeApiAllowlist.cs`, `tests/Underdome.Agent.Tests/ForbiddenApiSourceScanTests.cs` (nuovo), `tests/Underdome.Agent.Tests/Architecture/NativeImportInspector.cs` (nuovo), `tests/Underdome.Agent.Tests/Architecture/AnticheatConstraints.cs` (nuovo), `tests/Underdome.Agent.Tests/Architecture/ForbiddenImportProbe.cs` (nuovo), `tests/Underdome.Agent.Tests/Architecture/anticheat-constraints.json` (nuovo), `tests/Underdome.Agent.Tests/Underdome.Agent.Tests.csproj`, `tests/Underdome.Shell.Tests/ShellArchitectureTests.cs`, `tests/Underdome.Shell.Tests/NativeApiAllowlist.cs`, `tests/Underdome.Shell.Tests/Underdome.Shell.Tests.csproj`, `src/Underdome.Shell/Interop/NativeProcesses.cs` (solo commento), `docs/guides/pilot-m4-agent-shell.md`, `docs/06-collaudo-pilota.md` (nuovo).

`testato` (2026-12-18, `qa-engineer`). Verifica indipendente dal piano: criterio 1 `ArchitectureTests`/`ShellArchitectureTests` (elenchi chiusi esatti, voci non più usate, prova di regressione `NativeImportCheck_FlagsForbiddenHookImport_InProbeAssembly`); 2 `ForbiddenApiSourceScanTests` (sorgenti reali puliti, file temporaneo con `Topmost = true` segnalato); 3 `StationProjects_ReferenceOnlyAllowedPackages`, `PublishedStation_…` (saltato senza `artifacts/station`, da rieseguire dopo `publish-station.ps1`); 4 guida §12 e `docs/06-collaudo-pilota.md` presenti; 5 `./scripts/ci.ps1` verde.

- Il test temporizzato segnalato dall'implementatore (`ShellSupervisorProcessTests`) è stato analizzato e corretto da qa: vedi piano 040, Stato. La modifica di `src/Underdome.Shell/Interop/NativeProcesses.cs:10` è solo un commento (correzione banale ammessa).
- Suite: `./scripts/ci.ps1` verde (build Release 0 avvisi; xUnit 2 450 passati, 0 falliti, 1 saltato [`PublishedStation_HasOnlyAllowedNativeBinaries_AndNoDrivers`, senza `artifacts/station`]: Domain 740, Agent 303, Agent.IntegrationTests 19, Shell 126, Server 1 262; Vitest 400 [design-system 90, client-ui 65, panel 245]; Pester 202, 0 falliti; PSScriptAnalyzer pulito); `dotnet test Underdome.sln` ripetuto 5 volte di fila: 5 su 5 verdi, ognuna con 2 450 passati, 0 falliti, 1 saltato.
- Da collaudare sul PC pilota: guida `docs/guides/pilot-m4-agent-shell.md` §12 (esiti in `docs/06-collaudo-pilota.md`): l'intero paragrafo 12 della guida, voci 1–9 (la 10 rimandata a M6), esiti in `docs/06-collaudo-pilota.md`.

**Stato finale: `chiuso` (2026-12-29).** M4 chiusa: QA verificato, revisione di sicurezza approvata con riserve (rilievi rimandati a M6 in `docs/02-piano-di-lavoro.md`), prova generale tablet + PC di Max riuscita (`docs/06-collaudo-pilota.md`).
