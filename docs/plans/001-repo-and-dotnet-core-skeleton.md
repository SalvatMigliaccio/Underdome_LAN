# 001 – Fondamenta del repository e scheletro .NET (Contracts, Domain, Server)

## 1. Obiettivo

Creare le fondamenta comuni del repository (git, file di configurazione della build, convenzioni) e la soluzione `Underdome.sln` con i progetti condivisi e lato server come scheletri compilabili e testati, senza logica applicativa.

## 2. Requisiti

- Milestone: **M1 – Fondamenta del repository** (`docs/02-piano-di-lavoro.md`), caselle 1 (soluzione .NET + `Directory.Build.props`) e, in parte, 3 e 4 (xUnit, build e test verdi).
- Decisioni e requisiti toccati (fondamenta, non funzionalità):
  - **D-03** stack .NET 10;
  - **NF-09** nessun valore di configurazione nel codice (porta del server solo in file di configurazione);
  - **SV-05 / D-25** porta del server configurabile, proposta 5443;
  - regola 5 di `CLAUDE.md` (segreti mai nel repository: `.gitignore`, file `*.example`).
- Struttura imposta da `docs/04-progettazione-tecnica.md` §1 (progetti, target, dipendenze ammesse).

Nessun requisito funzionale viene soddisfatto da questo piano: niente macchina a stati né calcolo dell'importo (M2).

## 3. Lato

**Condiviso** (`Underdome.Contracts`, `Underdome.Domain`) e **server** (`Underdome.Server`), più i file di radice del repository, che valgono per tutti i lati.

## 4. Implementatore

**`server-engineer`**.

Ordine dei piani di M1:

| Ordine | Piano | Implementatore | Dipende da |
| --- | --- | --- | --- |
| 1 | **001** (questo) | `server-engineer` | — |
| 2 | `002-agent-shell-skeleton` | `windows-agent-engineer` | 001 |
| 2 | `003-web-workspace-skeleton` | `frontend-engineer` | 001 (solo file di radice: `.gitignore`, `.editorconfig`, `.gitattributes`) |
| 3 | `004-build-test-scripts` | `lockdown-engineer` | 001, 002, 003 |

002 e 003 possono procedere in parallelo dopo 001.

## 5. Progettazione

### 5.1 Git e file di radice

Deciso con **Q01** (2026-12-09): il repository git **esiste già** (con remote su GitHub) e **nessun agente fa commit, `git init` o push**: i commit li fa l'utente.
- `.gitignore` esistente: si estende, non si riscrive. Le copie in `.claude/agents/` e `.claude/skills/` restano tracciate come sono (decide l'utente).
- Licenza **MIT** (Q02): file `LICENSE` nella radice con il testo MIT standard e `Copyright (c) 2026 Underdome LAN contributors`.

File da creare o modificare nella radice:

| File | Contenuto |
| --- | --- |
| `.gitignore` | Estendere quello esistente (non riscriverlo): `*.trx`, `TestResults/` (già presente), `*.tsbuildinfo`, `.vite/`, `*.log`, `testResults.xml` (Pester), `.vscode/` tranne `extensions.json`, `.idea/`, `appsettings.*.Local.json`, `.claude/agents/`, `.claude/skills/`. Mantenere `!*.example` **in fondo** al file, così vince sulle regole precedenti. |
| `.gitattributes` | Secondo **Q03**. Proposta: `* text=auto eol=lf`; `*.sln`, `*.ps1`, `*.psm1`, `*.psd1`, `*.cmd`, `*.bat` con `eol=crlf`; binari (`*.png`, `*.jpg`, `*.ico`, `*.woff2`, `*.db`) `binary`. |
| `.editorconfig` | `root = true`; UTF-8, `insert_final_newline`, `trim_trailing_whitespace`. C#: 4 spazi, namespace con ambito di file (`csharp_style_namespace_declarations = file_scoped:warning`), `var` quando il tipo è evidente, `using` fuori dal namespace, `dotnet_sort_system_directives_first = true`, regole di nomenclatura standard (campi privati `_camelCase`). JSON/YAML/TS/TSX/CSS/MD: 2 spazi. PS1/PSM1/PSD1: 4 spazi. `*.md`: `trim_trailing_whitespace = false`. Le gravità delle regole di stile vanno messe a `warning` solo per quelle elencate qui (con `TreatWarningsAsErrors` diventano errori): non attivare in blocco tutte le regole IDE. |
| `global.json` | Secondo **Q05**. Proposta: `sdk.version = "10.0.405"`, `rollForward = "latestFeature"`, `allowPrerelease = false`. |
| `nuget.config` | Secondo **Q08**. Proposta: `<clear/>` + solo `nuget.org`; `packageSourceMapping` con `*` → `nuget.org`. |
| `Directory.Build.props` | Vedi 5.2. |
| `Directory.Packages.props` | Vedi 5.3. |
| `Underdome.sln` | Vedi 5.4 e **Q04**. |

### 5.2 `Directory.Build.props`

Proprietà comuni a tutti i progetti:

```xml
<TargetFramework>net10.0</TargetFramework>   <!-- Agent, Shell e Agent.Tests lo sovrascrivono (piano 002) -->
<Nullable>enable</Nullable>
<ImplicitUsings>enable</ImplicitUsings>
<TreatWarningsAsErrors>true</TreatWarningsAsErrors>
<AnalysisLevel>latest-recommended</AnalysisLevel>  <!-- vedi Q07 -->
<EnforceCodeStyleInBuild>true</EnforceCodeStyleInBuild>
<Deterministic>true</Deterministic>
<InvariantGlobalization>false</InvariantGlobalization>
<RestorePackagesWithLockFile>true</RestorePackagesWithLockFile>  <!-- vedi Q08 -->
<NuGetAudit>true</NuGetAudit>
<NuGetAuditMode>all</NuGetAuditMode>
<WarningsNotAsErrors>NU1900</WarningsNotAsErrors>  <!-- dati di audit non scaricabili offline: non deve rompere la build -->
<Company>Underdome Gamer's Vault</Company>
<Product>Underdome LAN</Product>
```

Regole:
- `GenerateDocumentationFile` **non** attivo (con `TreatWarningsAsErrors` imporrebbe commenti XML ovunque).
- Nessun `NoWarn` globale. Un `NoWarn` locale è ammesso solo con commento che ne spiega il motivo.
- Per i progetti di test (condizione `'$(IsTestProject)' == 'true'` oppure nome che termina in `.Tests`): `IsPackable=false`.

### 5.3 `Directory.Packages.props`

`ManagePackageVersionsCentrally = true`. Nessun attributo `Version` nei `.csproj`. Pacchetti di questo piano (versioni: ultima stabile alla data di implementazione, fissata nel file e nei lock file):

| Pacchetto | Usato da |
| --- | --- |
| `xunit.v3` | progetti di test (Q06) |
| `xunit.runner.visualstudio` (3.x) | progetti di test |
| `Microsoft.NET.Test.Sdk` | progetti di test |
| `Microsoft.AspNetCore.Mvc.Testing` | `Underdome.Server.Tests`, solo se Q09 = sì |
| `Microsoft.Extensions.Hosting.WindowsServices` | `Underdome.Server` (registrato ma non installato come servizio) e, nel piano 002, `Underdome.Agent` |

Nessun altro pacchetto. Niente FluentAssertions, Moq, coverlet in M1 (Q06).

### 5.4 Soluzione e progetti

`Underdome.sln` (formato secondo **Q04**) con cartelle di soluzione `src` e `tests`. In questo piano si aggiungono:

| Progetto | Percorso | SDK | Riferimenti |
| --- | --- | --- | --- |
| `Underdome.Contracts` | `src/Underdome.Contracts/Underdome.Contracts.csproj` | `Microsoft.NET.Sdk` (libreria) | — |
| `Underdome.Domain` | `src/Underdome.Domain/Underdome.Domain.csproj` | `Microsoft.NET.Sdk` (libreria) | `Contracts` |
| `Underdome.Server` | `src/Underdome.Server/Underdome.Server.csproj` | `Microsoft.NET.Sdk.Web` | `Contracts`, `Domain` |
| `Underdome.Domain.Tests` | `tests/Underdome.Domain.Tests/…` | `Microsoft.NET.Sdk` | `Domain`, `Contracts` |
| `Underdome.Server.Tests` | `tests/Underdome.Server.Tests/…` | `Microsoft.NET.Sdk` | `Server` |

I `README.md` esistenti nelle cartelle restano dove sono.

Contenuto minimo (niente logica applicativa):
- `Underdome.Contracts/AssemblyMarker.cs`: `namespace Underdome.Contracts; public static class AssemblyMarker;` (serve solo ai test per raggiungere l'assembly). Nessun DTO.
- `Underdome.Domain/AssemblyMarker.cs`: idem, `namespace Underdome.Domain`. Non serve usare tipi di `Contracts`: i test di dipendenza (5.5) controllano solo i riferimenti **vietati**.
- `Underdome.Server/Program.cs`:
  - se **Q09 = sì**: `WebApplication.CreateBuilder(args)`, `builder.Host.UseWindowsService()` (o `builder.Services.AddWindowsService()`), un solo endpoint `GET /health` → `200` con corpo `ok` (testo, nessun dato interno), `public partial class Program;` per `WebApplicationFactory`. Nessun database, SignalR, autenticazione, file statici.
  - se **Q09 = no**: stesso host senza endpoint.
- `Underdome.Server/appsettings.json`: solo `Logging`. **Nessuna** porta qui.
- `Underdome.Server/appsettings.Development.json`: `Kestrel:Endpoints:Https:Url = "https://localhost:5443"` (D-25, NF-09; vedi **Q10** per il certificato di sviluppo).
- `Underdome.Server/appsettings.Local.json.example`: file vuoto commentato (`{}` con chiave `"_comment"`) che mostra dove vanno le impostazioni locali non versionate. Caricato in `Program.cs` con `builder.Configuration.AddJsonFile("appsettings.Local.json", optional: true, reloadOnChange: false)`.
- `Underdome.Server/Properties/launchSettings.json`: un solo profilo `Underdome.Server` con `ASPNETCORE_ENVIRONMENT=Development`, **senza** `applicationUrl` (la porta viene da `appsettings.Development.json`), `launchBrowser=false`.

### 5.5 Test segnaposto

Ogni test con `[Trait("Req", "…")]` e nome `Metodo_Scenario_Atteso`.

`Underdome.Domain.Tests/ArchitectureTests.cs`:
- `DomainAssembly_References_OnlyContractsAndFramework` – `typeof(Underdome.Domain.AssemblyMarker).Assembly.GetReferencedAssemblies()` non contiene nomi che iniziano con `Underdome.Server`, `Underdome.Agent`, `Underdome.Shell`, `Microsoft.AspNetCore`, `Microsoft.EntityFrameworkCore`, `Microsoft.Extensions.Hosting`. Trait `D-03`.
- `ContractsAssembly_References_NoUnderdomeAssembly` – l'assembly di `Contracts` non referenzia alcun assembly `Underdome.*`. Trait `D-03`.

`Underdome.Server.Tests/ArchitectureTests.cs`:
- `ServerAssembly_References_NoClientAssembly` – l'assembly del server non referenzia `Underdome.Agent` né `Underdome.Shell` (§1: server e client non si referenziano mai). Trait `D-03`.

`Underdome.Server.Tests/HealthEndpointTests.cs` (solo se Q09 = sì):
- `GetHealth_WhenHostStarts_Returns200Ok` – `WebApplicationFactory<Program>`, `GET /health` → 200, corpo `ok`. Trait `D-03` (non `SV-01`, che riguarda il servizio di Windows e non è coperto qui).

Nota: in assenza di riferimenti effettivi nel codice IL un `ProjectReference` non appare in `GetReferencedAssemblies()`; per questo i test verificano solo i riferimenti vietati, non quelli obbligatori.

## 6. Criteri di accettazione

1. `dotnet build Underdome.sln -c Release` termina con 0 errori e 0 warning. [D-03]
2. `dotnet build Underdome.sln -c Debug` idem. [D-03]
3. La soluzione contiene, dopo questo piano, esattamente `Underdome.Contracts`, `Underdome.Domain`, `Underdome.Server`, `Underdome.Domain.Tests`, `Underdome.Server.Tests`, nelle cartelle di soluzione `src` e `tests`. [D-03]
4. I riferimenti tra progetti sono esattamente quelli della tabella 5.4 (§1 di `04-progettazione-tecnica.md`). [D-03]
5. `Directory.Build.props` contiene le proprietà di 5.2; nessun `.csproj` ripete `Nullable`, `TreatWarningsAsErrors`, `AnalysisLevel` o `ImplicitUsings`. [D-03]
6. `Directory.Packages.props` gestisce tutte le versioni; nessun `PackageReference` ha l'attributo `Version`; nessun pacchetto oltre a quelli di 5.3. [D-03]
7. Un warning introdotto apposta (es. variabile non usata in `Underdome.Domain`) fa fallire la build; rimosso, la build torna verde. [D-03]
8. `dotnet test Underdome.sln` esegue tutti i test di 5.5 e passano; ognuno ha un `Trait("Req", …)`. [D-03]
9. La porta 5443 compare solo in `appsettings.Development.json` (nessun numero di porta in `.cs` né in `launchSettings.json`). [NF-09, D-25]
10. Se Q09 = sì: con `dotnet run --project src/Underdome.Server` e certificato di sviluppo valido, `GET https://localhost:5443/health` risponde 200 `ok`. [D-25]
11. `.gitignore` esclude `bin/`, `obj/`, `node_modules/`, `dist/`, `*.db*`, `appsettings.Local.json`, `appsettings.*.Local.json`, `*.pfx`, `.env*`, `.claude/agents/`, `.claude/skills/`, `.claude/settings.local.json`, e **non** esclude `appsettings.Local.json.example`. [regola 5 CLAUDE.md]
12. `global.json`, `nuget.config`, `.editorconfig`, `.gitattributes` presenti con il contenuto di 5.1 (o quello deciso nelle risposte alle domande). [D-03]
13. Nessun commit fatto dagli agenti (Q01). `git status` dopo build e test non mostra file generati (`bin/`, `obj/`, `node_modules/`, `dist/`, `TestResults/`, `*.db`): sono tutti ignorati. Esiste `LICENSE` MIT (Q02).
14. Nessun segreto, token, PIN o certificato nel repository. [regola 5 CLAUDE.md]

## 7. Casi di test

| Criterio | Tipo | Input | Atteso |
| --- | --- | --- | --- |
| 1, 2 | Comando (qa) | `dotnet build Underdome.sln -c Release` e `-c Debug` | `0 Warning(s)`, `0 Error(s)` |
| 3 | Comando (qa) | `dotnet sln Underdome.sln list` | 5 progetti elencati |
| 4 | Ispezione + xUnit | `.csproj` e `ArchitectureTests` | Riferimenti come in 5.4; test verdi |
| 5, 6 | Ispezione (qa) | `Grep` di `Version=` nei `.csproj`, di `Nullable` fuori da `Directory.Build.props` | Nessuna occorrenza |
| 7 | Manuale (qa) | Aggiunta temporanea di `var unused = 1;` in un metodo di `Underdome.Domain` | Build fallisce con errore (CS0219 trattato come errore); ripristino → verde |
| 8 | xUnit | `dotnet test Underdome.sln` | 3 test (4 con Q09) passati, 0 falliti, 0 saltati |
| 9 | Ispezione (qa) | `Grep "5443"` in `src/` | Solo `appsettings.Development.json` |
| 10 | xUnit + manuale | `HealthEndpointTests`; `Invoke-WebRequest https://localhost:5443/health` | 200 `ok` |
| 11 | Comando (qa) | `git check-ignore -v` su `src/Underdome.Server/appsettings.Local.json`, `x.db`, `a.pfx`, `.claude/agents/x.md`; e su `appsettings.Local.json.example` | Ignorati i primi; il `.example` **non** ignorato |
| 12 | Ispezione (qa) | File di radice | Presenti e coerenti con le risposte |
| 13 | Comando (qa) | `git status --short` dopo build e test; `git log` invariato | Solo file sorgente nuovi o modificati, nessun file generato; nessun commit nuovo |
| 14 | Ispezione (qa) | `Grep -i "password|token|pin|BEGIN CERTIFICATE"` su file tracciati | Nessun valore reale |

Casi obbligatori di `billing-rules`: **non applicabili** (nessun calcolo dell'importo in questo piano; arrivano con il piano di M2).

## 8. Vincoli e rischi

- **NF-09**: nessuna porta, percorso o parametro nel codice. Il fallback in assenza di configurazione è il default di Kestrel, non un valore scritto in `Program.cs`.
- **Segreti**: il certificato di sviluppo di ASP.NET Core sta nell'archivio dell'utente, non nel repository. Fidarsi del certificato (`dotnet dev-certs https --trust`) modifica l'archivio dei certificati dell'utente: lo esegue l'utente, non l'implementatore (Q10).
- **Servizio di Windows**: `UseWindowsService()` è innocuo eseguito da console. **Non** installare il servizio (`sc.exe create`, `New-Service`) sul PC di sviluppo: è M2.
- **NuGetAudit offline**: `NU1900` non deve diventare errore (già in 5.2); vulnerabilità vere (`NU1901..NU1904`) restano errori.
- **Lock file**: `packages.lock.json` per progetto vanno versionati; aggiornare un pacchetto richiede `dotnet restore --force-evaluate`.
- Nessun impatto su anticheat (AG-11..13) né privilegi (SC-01) in questo piano.
- **Discrepanze nei documenti** da sistemare a cura della sessione principale (non di questo piano): `04-progettazione-tecnica.md` §9 dice che mancano .NET 10 e PowerShell 7 e cita Pester 5; la skill `build-and-test` cita Pester 5 e `TargetFramework net10.0` per tutti, mentre §1 indica `net10.0-windows` per l'agente.

## 9. Fuori ambito

- Agente, shell e `Underdome.Agent.Tests` (piano 002); web (piano 003); script `build/test/dev` e Pester (piano 004).
- EF Core, SQLite, migrazioni, SignalR, autenticazione, Wake-on-LAN, backup, macchina a stati, calcolo dell'importo (M2).
- Certificato autogenerato di produzione (D-24), installazione come servizio, installer.
- CI su server remoto (GitHub Actions o simili).

## 10. Domande decise

Risposte dell'utente del 2026-12-09: approvate **tutte le proposte** (Q03..Q25), con due eccezioni: **Q01** (repository già esistente, nessun commit da parte degli agenti) e **Q02** (licenza MIT). Le domande sono numerate per tutta la M1 (Q01..Q25); quelle trasversali stanno qui, le altre nei piani 002–004.

| # | Domanda | Decisione |
| --- | --- | --- |
| Q01 | Git e remote. | Il repository esiste già (remote su GitHub). **Nessun agente fa `git init`, commit o push**: i commit li fa l'utente. |
| Q02 | Licenza. | **MIT**: file `LICENSE` nella radice (`Copyright (c) 2026 Underdome LAN contributors`), `"license": "MIT"` nei `package.json` (che restano `"private": true` per non pubblicarli su npm), `PackageLicenseExpression` MIT in `Directory.Build.props`. |
| Q03 | Fine riga e codifica. | `.gitattributes` con LF per tutto il testo e CRLF per `*.sln`, `*.ps1`, `*.psm1`, `*.psd1`, `*.cmd`, `*.bat`; UTF-8 senza BOM ovunque (anche PowerShell, perché usiamo solo PowerShell 7). |
| Q04 | `.sln` o `.slnx`? Con .NET 10 `dotnet new sln` crea per default il nuovo formato `.slnx`, mentre `CLAUDE.md` e il piano di lavoro dicono `Underdome.sln`. | Restare su `Underdome.sln` classico (`dotnet new sln --format sln`), così non cambia nulla nei documenti. Alternativa: `.slnx` (più leggibile, supportato da VS 2022 17.13+ e .NET 10) aggiornando `CLAUDE.md` e il piano di lavoro. |
| Q05 | `global.json` per fissare l'SDK? | Sì: `10.0.405`, `rollForward: latestFeature` (accetta patch e feature band successive della 10.0, non la 11), niente prerelease. |
| Q06 | Framework e librerie di test .NET. | xUnit **v3** (`xunit.v3`) eseguito con il classico `dotnet test` (VSTest, `xunit.runner.visualstudio`), non ancora Microsoft.Testing.Platform. Asserzioni con `Assert` di xUnit, **niente FluentAssertions** (dalla v8 ha licenza commerciale). Libreria di mock rimandata a M2 (proposta: NSubstitute, non Moq). Copertura del codice rimandata. |
| Q07 | Livello degli analyzer. | Solo analyzer integrati .NET, `AnalysisLevel = latest-recommended` + `EnforceCodeStyleInBuild`. Niente StyleCop/Roslynator/Meziantou in M1. Alternativa più severa: `latest-all` (molto rumoroso, molti `NoWarn` da giustificare). |
| Q08 | Riproducibilità e catena di fornitura NuGet. | Lock file (`packages.lock.json`) versionati e restore in modalità bloccata negli script di CI; `nuget.config` con solo nuget.org e mappatura delle sorgenti; NuGetAudit attivo con vulnerabilità come errori, ma senza far fallire la build offline (`NU1900`). |
| Q09 | Il server scheletro espone già un endpoint `GET /health`? | Sì: un solo endpoint senza dati interni, utile a `dev.ps1` per sapere che il server è su e per avere un test d'integrazione vero con `WebApplicationFactory` (aggiunge `Microsoft.AspNetCore.Mvc.Testing` ai test). Nessun'altra API fino a M2. |
| Q10 | HTTPS in sviluppo: il server in locale usa il certificato di sviluppo di ASP.NET Core su `https://localhost:5443`. Per evitare avvisi va reso attendibile con `dotnet dev-certs https --trust`, che modifica l'archivio certificati del tuo utente. | HTTPS anche in sviluppo (coerente con SC-13 e D-24), solo su `localhost`; il comando `--trust` lo esegui tu una volta. Niente HTTP in chiaro neanche in sviluppo. |
| Q25 | Revisione di `security-reviewer` a fine M1. | Sì, leggera, a chiusura della milestone: verifica di `.gitignore` e segreti, scheletri di agente e shell (nessun hook né P/Invoke), test Pester di `scripts/lockdown` che non toccano il sistema. |

## 11. Stato

`approvato` (2026-12-09) → `implementato` (2026-12-09, `server-engineer`), in attesa di verifica `qa-engineer`.

`verificato` (2026-12-10, `qa-engineer`). Esito per criterio:
- 1, 2: build Release e Debug con 0 avvisi e 0 errori (anche con `./scripts/build.ps1`).
- 3, 4: `dotnet sln list` dà 8 progetti (5 di questo piano + 3 del piano 002) annidati in `src` e `tests`; i riferimenti seguono la tabella 5.4; `ArchitectureTests` verdi.
- 5, 6: nessun `Version=` né proprietà ripetute nei `.csproj`; 5 pacchetti, quelli di 5.3. Unico `NoWarn`: `CA1707` nei progetti di test, con commento.
- 7: prova negativa con `var unused = 1;` in `Underdome.Domain/AssemblyMarker.cs`: errore CS0219 e build fallita; file ripristinato, SHA-256 uguale prima e dopo (`679f6356…a382e`); build di nuovo verde.
- 8: `dotnet test`: 6 test passati, 0 falliti, 0 saltati; tutti con `Trait("Req", …)`.
- 9: `5443` compare solo in `appsettings.Development.json`.
- 10: `GET https://localhost:5443/health` → 200 `ok`; HTTP in chiaro rifiutato. Il certificato di sviluppo c'è ma non è attendibile: `dotnet dev-certs https --trust` lo deve lanciare l'utente (Q10), per la prova si è usato `-SkipCertificateCheck`.
- 11: `git check-ignore` ignora `appsettings.Local.json`, `appsettings.*.Local.json`, `*.db*`, `*.pfx`, `.env*`, `.claude/agents/`, `.claude/skills/`, `.claude/settings.local.json`, `bin/`, `obj/`, `node_modules/`, `dist/`, `TestResults/`; i due `appsettings.Local.json.example` non vengono ignorati.
- 12, 13, 14: i file di radice ci sono e sono coerenti; nessun commit nuovo (HEAD `6f1d276`); dopo build e test `git status` non mostra file generati; `LICENSE` MIT; nessun segreto né certificato.
- Note: in `.gitignore` la riga `*.db-journal` è ripetuta (solo estetica). La richiesta di `security-reviewer` di rifiutare l'avvio senza HTTPS fuori da Development non è un criterio di questo piano e non è implementata (decisione dell'utente).

**Stato finale: `chiuso` (2026-12-10).** CI locale verde nel repository e su un clone pulito (`ci.ps1`: 6 xUnit, 20 Vitest, 52 Pester, PSScriptAnalyzer senza problemi).
