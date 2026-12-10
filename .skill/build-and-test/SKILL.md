---
name: build-and-test
description: Comandi di build e test, struttura dei progetti, convenzioni di codice .NET/React/PowerShell e definizione di "fatto" per Underdome LAN. Usala quando crei progetti, aggiungi dipendenze, esegui build o test, o prima di dichiarare finito un lavoro.
---

# Build, test e convenzioni

## Prerequisiti (macchina di sviluppo Windows)
.NET 10 SDK, Node.js LTS con npm, PowerShell 7, Pester ≥ 6.0, PSScriptAnalyzer, WebView2 Runtime, Git. Controlla con `dotnet --list-sdks`, `node -v`, `pwsh -v`, `Get-Module Pester -ListAvailable`. Se manca qualcosa, dillo all'utente.

## Comandi
```powershell
./scripts/build.ps1     # restore --locked-mode + dotnet build + npm ci (se serve) + lint, typecheck, format:check e build web
./scripts/test.ps1      # dotnet test + npm --prefix web test + PSScriptAnalyzer + Pester (scripts/PesterConfiguration.psd1)
./scripts/ci.ps1        # build.ps1 -Configuration Release, poi test.ps1 -NoBuild: da lanciare prima di ogni commit
./scripts/dev.ps1       # server + vite dev di panel e client-ui, una finestra ciascuno (-Only per uno solo, -WhatIf)
```
Funzioni comuni in `scripts/common.ps1` (`Invoke-Native`, `Assert-Tool`, …). Gli script si fermano al primo errore ed escono con codice ≠ 0; non installano nulla: se manca uno strumento lo dicono.
I temporanei dei test (database, certificati, cartelle) stanno in `.tmp/` nella radice del repository quando si usano `build.ps1`, `test.ps1` e `ci.ps1` (`Use-RepoTempDirectory`; `test.ps1` e `ci.ps1` la svuotano alla fine); i test lanciati da VS Code o con `dotnet test` diretto usano il `%TEMP%` di sistema.

## .NET
- `Directory.Build.props`: `TargetFramework net10.0` (Agent: `net10.0-windows`; Shell: `net10.0-windows` con `UseWPF`), `Nullable enable`, `TreatWarningsAsErrors true`, `AnalysisLevel latest`, `ImplicitUsings enable`.
- Gestione centralizzata delle versioni con `Directory.Packages.props`. Aggiungi pacchetti solo se servono davvero e motivalo nel commit.
- Agente e server con `Microsoft.Extensions.Hosting.WindowsServices`. Configurazione in `appsettings.json` più `appsettings.Local.json` (ignorato da git) e `*.example`.
- EF Core con SQLite e migrazioni versionate. Mai `EnsureCreated` in produzione.
- `TimeProvider` iniettato ovunque serva l'ora.
- Test xUnit con nomi `Metodo_Scenario_Atteso` e `[Trait("Req", "XX-NN")]`.

## Web
- `web/package.json` con workspaces `design-system`, `client-ui`, `panel`. TypeScript `strict`, ESLint, Prettier.
- Vite: `client-ui` produce file statici che la shell carica da disco locale; `panel` produce file statici serviti dal server.
- Test con Vitest + Testing Library. Mock del bridge WebView2 (`window.chrome.webview`) e del client SignalR.

## PowerShell
- Script avanzati con `[CmdletBinding(SupportsShouldProcess)]`, `Set-StrictMode -Version Latest`, test Pester con mock. Mai eseguiti davvero sulla macchina di sviluppo.

## Git
- `.gitignore` per `bin/`, `obj/`, `node_modules/`, `dist/`, `*.db`, `appsettings.Local.json`, `*.user`, segreti.
- I commit li fa l'utente: gli agenti non fanno `git init`, commit o push. Proponi il messaggio di commit con gli ID dei requisiti (skill `requirements-traceability`).

## Definizione di "fatto"
1. `./scripts/build.ps1` senza warning.
2. `./scripts/test.ps1` tutto verde. Riporta i numeri reali.
3. Requisiti coperti citati e piano di lavoro aggiornato.
4. Interfaccia conforme a `underdome-design-system`.
5. Revisione di `security-reviewer` se il lavoro tocca agente, shell, lockdown, protocollo o credenziali.
6. Passi di verifica sul PC pilota annotati, quando servono.
