# Underdome LAN

Launcher in stile console e gestionale per la sala LAN **Underdome Gamer's Vault**: 11 postazioni Windows (la 11 è un simulatore di guida Fanatec) e un tablet Surface Pro 5 che fa da server di gestione. Sostituisce Pancafè Pro, con un requisito che giustifica tutto il progetto: **i giochi con anticheat (EAC, BattlEye, Vanguard, Ricochet) devono funzionare**.

## Cosa fa

- **Sulla postazione**: un'interfaccia a schermo intero in stile console, usabile col controller, che sostituisce il desktop di Windows e mostra solo le applicazioni decise dal server (giochi, launcher, Discord). Il cliente chiede l'accesso, il gestore lo concede, il tempo parte al primo gioco avviato.
- **Sul tablet**: un pannello web touch in stile Pancafè con la mappa delle postazioni, le richieste di accesso, le sessioni e il conto, il Wake-on-LAN, il catalogo dei giochi e, in Fase 2, gli aggiornamenti dei giochi.
- **Sicurezza**: il cliente è sempre un utente Windows standard, il suo profilo si scarta a ogni sessione e nessun account resta sulla postazione dopo di lui. Niente hook, iniezione, driver o overlay sopra i giochi.

## Architettura

```mermaid
flowchart LR
    subgraph Tablet["Tablet (server)"]
        Panel["Pannello web<br/>React + TS"] --> Server["Server ASP.NET Core<br/>SignalR, SQLite"]
    end
    subgraph PC["Postazione (x 11)"]
        Agent["Agente<br/>servizio SYSTEM"] <-- "named pipe" --> Shell["Shell WPF + WebView2<br/>utente standard"]
        Shell --> UI["Frontend React<br/>10-foot UI"]
    end
    Agent <-- "SignalR su HTTPS, aperto dall'agente" --> Server
    Server -. "Wake-on-LAN" .-> Agent
```

| Parte | Tecnologia | Dove |
| --- | --- | --- |
| Server | ASP.NET Core (.NET 10), SignalR, EF Core + SQLite, servizio di Windows | `src/Underdome.Server` |
| Pannello gestore | React + TypeScript + Vite, servito dal server | `web/panel` |
| Agente postazione | .NET 10 Worker Service, servizio SYSTEM | `src/Underdome.Agent` |
| Shell postazione | .NET 10 WPF + WebView2 a schermo intero | `src/Underdome.Shell` |
| Frontend postazione | React + TypeScript + Vite, 1920×1080, controller | `web/client-ui` |
| Condiviso | Messaggi, macchina a stati, calcolo dell'importo, design system | `src/Underdome.Contracts`, `src/Underdome.Domain`, `web/design-system` |
| Script di sistema | PowerShell 7 + Pester (solo PC pilota) | `scripts/lockdown` |

Dettagli in [docs/04-progettazione-tecnica.md](docs/04-progettazione-tecnica.md).

## Struttura del repository

```
Underdome_LAN/
├─ CLAUDE.md               # istruzioni per Claude Code
├─ .agents/  .skill/       # sorgenti di subagenti e skill (→ .claude/)
├─ src/                    # progetti .NET (Contracts, Domain, Server, Agent, Shell)
├─ tests/                  # test xUnit
├─ web/                    # npm workspaces: design-system, client-ui, panel
├─ scripts/                # build, test, dev, setup-claude; lockdown/ solo PC pilota
├─ installer/              # Fase 2
└─ docs/                   # requisiti, piano, decisioni, progettazione, piani, design
```

Ogni cartella sotto `src/`, `web/`, `scripts/lockdown` e `installer/` ha un README che dice a quale lato appartiene (server, postazione o condiviso) e quali requisiti copre.

## Documentazione

| Documento | Contenuto |
| --- | --- |
| [docs/01-specifica-requisiti.md](docs/01-specifica-requisiti.md) | Requisiti con ID (`TR-02`, `AG-11`, …): la fonte di verità |
| [docs/02-piano-di-lavoro.md](docs/02-piano-di-lavoro.md) | Milestone M0–M8 e stato di avanzamento |
| [docs/03-decisioni.md](docs/03-decisioni.md) | Decisioni prese (D-01…D-25) |
| [docs/04-progettazione-tecnica.md](docs/04-progettazione-tecnica.md) | Modello dei dati, macchina a stati, protocolli, API, calcolo dell'importo |
| [docs/plans/](docs/plans/) | Un piano per ogni funzionalità |
| [docs/design/](docs/design/) | Design system, token CSS e mockup (dal canvas "Mockup UI postazioni – Underdome") |

## Stato

- **M0 – Progettazione tecnica**: chiusa e approvata il 2026-12-09.
- **M1 – Fondamenta del repository**: prossima. Aspetta i prerequisiti sotto.

## Prerequisiti di sviluppo

- .NET 10 SDK
- Node.js LTS con npm
- PowerShell 7 e Pester 5
- WebView2 Runtime
- Git

```powershell
winget install Microsoft.DotNet.SDK.10
```

```powershell
winget install Microsoft.PowerShell
```

```powershell
pwsh -Command "Install-Module Pester -MinimumVersion 5.0 -Scope CurrentUser -Force"
```

## Comandi

Da PowerShell 7 nella radice del repository. Gli script si creano in M1.

```powershell
./scripts/build.ps1    # dotnet build + build web
./scripts/test.ps1     # dotnet test + npm test + Invoke-Pester scripts/lockdown
./scripts/dev.ps1      # server in locale + vite dev per panel e client-ui
```

## Come si lavora

Ogni funzionalità segue lo stesso flusso, con agenti diversi a ogni passo (dettagli in [CLAUDE.md](CLAUDE.md)):

1. **Piano**: `feature-planner` scrive il piano in `docs/plans/`.
2. **Domande**: prima di implementare si chiariscono con l'utente le domande aperte e le scelte libere.
3. **Implementazione**: l'agente indicato nel piano (`server-engineer`, `windows-agent-engineer`, `frontend-engineer` o `lockdown-engineer`).
4. **Test**: `qa-engineer` verifica i criteri di accettazione del piano.
5. **Revisione**: `security-reviewer`, se il lavoro tocca agente, shell, lockdown o rete.

Regole fisse:
- Commit piccoli in inglese, con gli ID dei requisiti: `feat(server): session billing with 30-min minimum [TR-02, TR-04]`.
- Niente configurazione nel codice: postazioni, tariffe e catalogo stanno nel database o nei file di configurazione.
- Importi solo sul server, in centesimi interi; il tempo si ricava dagli eventi di sessione salvati.
- Nessun segreto nel repository: solo file `*.example`.
- **Gli script di `scripts/lockdown/` non si eseguono mai sul PC di sviluppo.** Si provano su un PC pilota, poi su 3 postazioni, poi su tutte e 11.

## Partire con Claude Code

```powershell
git init
```

```powershell
./scripts/setup-claude.ps1
```

Lo script copia `.agents/` e `.skill/` in `.claude/`, dove Claude Code li legge. Rieseguilo dopo ogni modifica a un agente o a una skill, poi riavvia la sessione.
