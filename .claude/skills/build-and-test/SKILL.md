---
name: build-and-test
description: Comandi di build e test, struttura dei progetti, convenzioni di codice .NET/React/PowerShell e definizione di "fatto" per Underdome LAN. Usala quando crei progetti, aggiungi dipendenze, esegui build o test, o prima di dichiarare finito un lavoro.
---

# Build, test e convenzioni

## Prerequisiti (macchina di sviluppo Windows)
.NET 10 SDK, Node.js LTS con npm, PowerShell 7, Pester 5, WebView2 Runtime, Git. Controlla con `dotnet --list-sdks`, `node -v`, `pwsh -v`, `Get-Module Pester -ListAvailable`. Se manca qualcosa, dillo all'utente.

## Comandi
```powershell
./scripts/build.ps1     # dotnet build -c Release + npm --prefix web run build
./scripts/test.ps1      # dotnet test + npm --prefix web test -- --run + Invoke-Pester scripts/lockdown
./scripts/dev.ps1       # server su porta di sviluppo + vite dev (panel, client-ui)
```
Gli script devono uscire con codice ≠ 0 al primo errore (`$ErrorActionPreference = 'Stop'` e controllo di `$LASTEXITCODE`).

## .NET
- `Directory.Build.props`: `TargetFramework net10.0` (Shell: `net10.0-windows` con `UseWPF`), `Nullable enable`, `TreatWarningsAsErrors true`, `AnalysisLevel latest`, `ImplicitUsings enable`.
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
- Commit piccoli con gli ID dei requisiti (skill `requirements-traceability`).

## Definizione di "fatto"
1. `./scripts/build.ps1` senza warning.
2. `./scripts/test.ps1` tutto verde. Riporta i numeri reali.
3. Requisiti coperti citati e piano di lavoro aggiornato.
4. Interfaccia conforme a `underdome-design-system`.
5. Revisione di `security-reviewer` se il lavoro tocca agente, shell, lockdown, protocollo o credenziali.
6. Passi di verifica sul PC pilota annotati, quando servono.
