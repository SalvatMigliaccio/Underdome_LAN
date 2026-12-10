# 002 – Scheletro di agente e shell (Underdome.Agent, Underdome.Shell, Underdome.Agent.Tests)

## 1. Obiettivo

Aggiungere a `Underdome.sln` i progetti lato postazione (agente, shell e test dell'agente) come scheletri compilabili e testati, senza alcuna logica, P/Invoke o installazione di servizi.

## 2. Requisiti

- Milestone: **M1 – Fondamenta del repository**, caselle 1, 3 e 4 (parte postazione).
- **D-03** (stack .NET 10, Worker Service per l'agente, WPF per la shell).
- **AG-11, AG-12** solo come vincolo: lo scheletro non deve contenere nulla che li violi (nessun hook, nessun P/Invoke).
- **SC-01** solo come vincolo: nessun manifest che chieda privilegi di amministratore alla shell.
- Struttura e target da `docs/04-progettazione-tecnica.md` §1.

Nessun requisito funzionale soddisfatto (AG-01..10 sono M4).

## 3. Lato

**Postazione** (client): `src/Underdome.Agent`, `src/Underdome.Shell`, `tests/Underdome.Agent.Tests`.

## 4. Implementatore

**`windows-agent-engineer`**. Dipende dal piano **001** (soluzione, `Directory.Build.props`, `Directory.Packages.props`, `Contracts`, `Domain`). Può procedere in parallelo al piano 003.

## 5. Progettazione

### 5.1 Progetti

| Progetto | Percorso | SDK | Target | Riferimenti |
| --- | --- | --- | --- | --- |
| `Underdome.Agent` | `src/Underdome.Agent/Underdome.Agent.csproj` | `Microsoft.NET.Sdk.Worker` | `net10.0-windows` | `Contracts`, `Domain` |
| `Underdome.Shell` | `src/Underdome.Shell/Underdome.Shell.csproj` | `Microsoft.NET.Sdk` con `UseWPF=true`, `OutputType=WinExe` | `net10.0-windows` | `Contracts` |
| `Underdome.Agent.Tests` | `tests/Underdome.Agent.Tests/Underdome.Agent.Tests.csproj` | `Microsoft.NET.Sdk` | `net10.0-windows` | `Agent` |

- Il target si sovrascrive nel `.csproj` (`<TargetFramework>net10.0-windows</TargetFramework>`), non in `Directory.Build.props`.
- Aggiunti alla soluzione nelle cartelle `src` e `tests` già create da 001.
- Pacchetti (versioni centralizzate in `Directory.Packages.props`, già dichiarate da 001): `Microsoft.Extensions.Hosting.WindowsServices` per l'agente (secondo **Q11**); `xunit.v3`, `xunit.runner.visualstudio`, `Microsoft.NET.Test.Sdk` per i test. **Nessun** pacchetto WebView2 in M1 (Q11).

### 5.2 Contenuto minimo

`Underdome.Agent`:
- `Program.cs`: `Host.CreateApplicationBuilder(args)`, `builder.Services.AddWindowsService(o => o.ServiceName = …)` con il nome del servizio letto dalla configurazione (`Agent:ServiceName` in `appsettings.json`, valore `Underdome.Agent`), `builder.Build().Run()`. **Nessun** `BackgroundService`/`Worker` registrato (il template Worker ne crea uno: va rimosso).
- `AssemblyMarker.cs`: `namespace Underdome.Agent; public static class AssemblyMarker;`.
- `appsettings.json`: `Logging` e `Agent:ServiceName`. Nessun indirizzo del server, porta, impronta o token.
- `appsettings.Local.json.example`: come nel piano 001.
- Nessun file `[DllImport]`/`[LibraryImport]`, nessun `NativeMethods`.

`Underdome.Shell`:
- `App.xaml` / `App.xaml.cs` con `StartupUri="MainWindow.xaml"`.
- `MainWindow.xaml`: finestra normale (non a schermo intero, non `Topmost`), titolo letto da risorsa (`Properties/Resources.resx`, voce `AppTitle` = `Underdome`) per NF-10, nessun contenuto.
- `AssemblyMarker.cs`: `namespace Underdome.Shell; public static class AssemblyMarker;`.
- **Nessun** `app.manifest` con `requireAdministrator` (se si aggiunge un manifest, `asInvoker`). Nessun P/Invoke, nessun `SetWindowsHookEx`, nessun `RegisterHotKey`.

`Underdome.Agent.Tests/ArchitectureTests.cs` (Trait `Req` su ogni test):
- `AgentAssembly_References_NoServerOrShell` – l'assembly dell'agente non referenzia `Underdome.Server`, `Underdome.Shell`, `Microsoft.AspNetCore*`, `Microsoft.EntityFrameworkCore*`. Trait `D-03`.
- `AgentAssembly_DeclaresNoNativeImports` – nessun metodo dell'assembly dell'agente ha `DllImportAttribute` o `LibraryImportAttribute` (riflessione su tutti i tipi e metodi, inclusi non pubblici). Trait `AG-12`. Questo test è un segnaposto consapevole: in M4 andrà sostituito da un elenco chiuso di API ammesse.

La shell non ha un progetto di test in M1 (§1 prevede solo tre progetti di test).

## 6. Criteri di accettazione

1. `dotnet build Underdome.sln -c Release` e `-c Debug`: 0 errori, 0 warning, con i tre progetti nuovi. [D-03]
2. Target: `Underdome.Agent`, `Underdome.Shell`, `Underdome.Agent.Tests` sono `net10.0-windows`; gli altri progetti restano `net10.0`. [D-03]
3. Riferimenti esattamente come in 5.1: la shell **non** referenzia `Domain`; agente e shell non referenziano `Server`. [D-03]
4. Il progetto dell'agente non contiene alcun `BackgroundService`, P/Invoke o accesso a processi/WTS. [AG-11, AG-12]
5. La shell non chiede privilegi di amministratore (nessun manifest o manifest `asInvoker`), non è a schermo intero né `Topmost`, non contiene hook né `RegisterHotKey`. [SC-01, AG-11]
6. Il nome del servizio dell'agente viene dalla configurazione, non è scritto nel codice. [NF-09]
7. `dotnet run --project src/Underdome.Agent` parte come console e si chiude con Ctrl+C senza errori; non installa nulla. [D-03]
8. `dotnet run --project src/Underdome.Shell` apre una finestra vuota con titolo `Underdome` da risorse, e si chiude normalmente. [D-03, NF-10]
9. `dotnet test Underdome.sln` esegue anche i due test di `Underdome.Agent.Tests` e passano; ognuno ha `Trait("Req", …)`. [D-03, AG-12]
10. Nessun pacchetto aggiunto oltre a quelli elencati in 5.1. [D-03]

## 7. Casi di test

| Criterio | Tipo | Input | Atteso |
| --- | --- | --- | --- |
| 1 | Comando (qa) | `dotnet build Underdome.sln -c Release` | 0 warning, 0 errori |
| 2, 3 | Ispezione (qa) | `.csproj` dei tre progetti | Target e riferimenti come in 5.1 |
| 3 | xUnit | `AgentAssembly_References_NoServerOrShell` | Verde |
| 4 | xUnit + ispezione | `AgentAssembly_DeclaresNoNativeImports`; `Grep "DllImport|LibraryImport|SetWindowsHookEx|BackgroundService" src/Underdome.Agent src/Underdome.Shell` | Test verde; nessuna occorrenza |
| 5 | Ispezione (qa) | `Grep "requireAdministrator|Topmost|WindowState=\"Maximized\"|RegisterHotKey" src/Underdome.Shell` | Nessuna occorrenza |
| 6 | Ispezione (qa) | `Grep "Underdome.Agent\"" src/Underdome.Agent/*.cs` | Il nome compare solo in `appsettings.json` |
| 7 | Manuale (qa, PC di sviluppo) | `dotnet run --project src/Underdome.Agent`, poi Ctrl+C | Log di avvio dell'host, chiusura pulita, codice 0; nessun servizio creato (`Get-Service Underdome*` vuoto) |
| 8 | Manuale (qa, PC di sviluppo) | `dotnet run --project src/Underdome.Shell` | Finestra normale "Underdome", chiusura con la X |
| 9 | xUnit | `dotnet test Underdome.sln` | Test di 001 + 2 test dell'agente, tutti verdi |
| 10 | Ispezione (qa) | `Directory.Packages.props`, `.csproj` | Solo i pacchetti previsti |

Casi obbligatori di `billing-rules`: non applicabili.

## 8. Vincoli e rischi

- **Anticheat (AG-11..13)**: nello scheletro nessun hook, iniezione, driver, overlay, `ReadProcessMemory`. Il test sui P/Invoke impedisce che ne entrino per sbaglio prima di M4.
- **Privilegi (SC-01)**: la shell resta un'app da utente standard. **Non** installare l'agente come servizio sul PC di sviluppo (`sc.exe`, `New-Service`): l'installazione è M4 e si fa solo con l'utente.
- **Configurazione (NF-09)**: nessun indirizzo del server, porta o impronta del certificato nel codice o in `appsettings.json` versionato.
- **Segreti**: nessun token di postazione, nemmeno di esempio con un valore realistico.
- **WPF e analyzer**: il codice generato da XAML può far scattare regole di analisi; non silenziarle in blocco. Un `NoWarn` limitato al progetto shell è ammesso solo con commento e va segnalato nel rapporto.
- Nessuna verifica sul PC pilota in questo piano.

## 9. Fuori ambito

- WebView2, schermo intero, sostituzione di explorer (AG-06), riavvio della shell (AG-08), named pipe (§5), journal locale, connessione al server, P/Invoke ammessi: tutto M4.
- Installazione del servizio e installer (M4, Fase 2).
- Progetto di test per la shell.

## 10. Domande decise

Approvate dall'utente il 2026-12-09 così come proposte.

| # | Domanda | Decisione |
| --- | --- | --- |
| Q11 | Quanto "vero" deve essere lo scheletro di agente e shell? | Agente: SDK Worker + `Microsoft.Extensions.Hosting.WindowsServices` già registrato (innocuo da console), nessun worker. Shell: WPF con finestra vuota, **senza** pacchetto WebView2 (entra in M4, quando serve davvero e si può verificare la versione del runtime sul PC pilota). |

Domande trasversali (Q01..Q10, Q25) nel piano 001.

## 11. Stato

`approvato` (2026-12-09)

`implementato, in attesa di qa-engineer` (2026-12-09, `windows-agent-engineer`). Note di implementazione:
- titolo della finestra impostato nel code-behind (`Title = Properties.Resources.AppTitle`) invece che con `x:Static` nello XAML: la classe delle risorse è generata in `obj/` durante la build e non è visibile alla prima passata del compilatore XAML;
- `NeutralLanguage=it-IT` nel progetto shell (genera `NeutralResourcesLanguageAttribute`, regola CA1824) al posto di un `NoWarn`;
- nessun `NoWarn` aggiunto ai progetti di prodotto; nel progetto di test solo `CA1707`, come in 001.

`verificato` (2026-12-10, `qa-engineer`); criterio 8 da provare a mano. Esito per criterio:
- 1: build Release e Debug con 0 avvisi e 0 errori.
- 2, 3: Agent, Shell e Agent.Tests sono `net10.0-windows`, gli altri progetti `net10.0`; la shell referenzia solo `Contracts`; nessun riferimento a `Server`.
- 4: test `AgentAssembly_DeclaresNoNativeImports` verde; nessun `DllImport`, `LibraryImport`, `SetWindowsHookEx` o `BackgroundService` nel codice di agente e shell (compaiono solo nei commenti).
- 5: nessun manifest (quindi `asInvoker` predefinito); nessun `Topmost`, `Maximized`, `WindowStyle="None"` o `RegisterHotKey`.
- 6: `Underdome.Agent` compare solo in `appsettings.json` (`Agent:ServiceName`), non nei `.cs` sorgente.
- 7: `dotnet run --project src/Underdome.Agent` mostra i log dell'host; un CTRL_C_EVENT vero porta a "Application is shutting down..." e all'uscita con codice 0; `Get-Service Underdome*` vuoto prima e dopo.
- 8: **da provare a mano (utente)**: la shell WPF non è stata avviata.
- 9: 2 test di `Underdome.Agent.Tests` verdi, con `Trait("Req", …)` (`D-03`, `AG-12`).
- 10: nessun pacchetto oltre `Microsoft.Extensions.Hosting.WindowsServices` e quelli di test.

- 2026-12-10, prova manuale dell'utente (criterio 8): `dotnet run --project src/Underdome.Shell` apre la finestra "Underdome" vuota, come previsto. Chiusura con la X da confermare.

**Stato finale: `chiuso` (2026-12-10).** CI locale verde nel repository e su un clone pulito (`ci.ps1`: 6 xUnit, 20 Vitest, 52 Pester, PSScriptAnalyzer senza problemi).
