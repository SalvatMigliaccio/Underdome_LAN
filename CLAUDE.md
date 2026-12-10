# CLAUDE.md – Underdome LAN

Istruzioni per Claude Code su questo repository. Leggile tutte prima di iniziare qualsiasi lavoro.

## Cos'è il progetto

Sostituto di Pancafè Pro per la sala LAN "Underdome Gamer's Vault" di Max: 11 postazioni Windows (la 11 è un simulatore di guida Fanatec) e un tablet Surface Pro 5 (Windows 11) che fa da server di gestione.

- **Postazione**: un'interfaccia a schermo intero in stile SteamOS/console, usabile col controller, che sostituisce il desktop di Windows e mostra solo le app decise dal server (giochi, launcher, Discord).
- **Gestione**: pannello web sul tablet in stile Pancafè, con mappa delle postazioni, richieste di accesso, sessioni e conto, Wake-on-LAN, catalogo giochi e aggiornamenti dei giochi.
- **Vincolo che giustifica tutto il progetto**: i giochi con anticheat (EAC, BattlEye, Vanguard, Ricochet) devono funzionare, cosa che Pancafè impedisce.

## Leggi prima di lavorare

1. `docs/01-specifica-requisiti.md`: requisiti con ID (`AG-07`, `TR-03`, …). È la fonte di verità.
2. `docs/02-piano-di-lavoro.md`: milestone in ordine. Lavora sulla prima milestone non chiusa.
3. `docs/03-decisioni.md`: decisioni già prese. Non cambiarle senza chiedere.
4. `docs/design/`: design system, token CSS e mockup di riferimento. I mockup vengono dal canvas "Mockup UI postazioni – Underdome" (chat "Sala Lan Max", link in `docs/design/mockup/README.md`): prima di un lavoro di interfaccia controlla che le copie locali siano allineate al canvas.

## Regole non negoziabili

1. **Anticheat (AG-11..13).** Nell'agente e nella shell non usare mai hook globali (`SetWindowsHookEx`), iniezione nei processi, driver, `ReadProcessMemory`/`WriteProcessMemory` sui giochi, né overlay disegnati sopra i giochi. Sono ammesse solo API standard: servizi, WTS, elenco processi, finestra in primo piano. Le scorciatoie di Windows si bloccano con criteri e registro (script di lockdown), mai nel codice.
2. **Il cliente non è mai amministratore (SC-01).** Agente = servizio SYSTEM; shell = utente standard. Ciò che richiede privilegi passa dall'agente, tramite comandi validati.
3. **Niente configurazione nel codice (NF-09).** Numero di postazioni, tariffe, minimo di fatturazione, catalogo, percorsi, porte: tutto da database o file di configurazione.
4. **Soldi e tempo.** Gli importi si calcolano solo sul server, in centesimi interi (`long`) o `decimal`, mai con `double`. Il tempo si ricava dagli eventi di sessione salvati (TR-04), mai da un contatore in memoria. Le regole sono nella skill `billing-rules`.
5. **Segreti.** Credenziali degli account di sala, token delle postazioni e PIN non vanno mai nel repository né nei log. Sul server stanno cifrati (DPAPI), nel repository solo file `*.example`.
6. **Il PC di sviluppo non si blinda.** Gli script in `scripts/lockdown/` cambiano utenti, shell e criteri di Windows. Non eseguirli mai su questa macchina. Si scrivono con `-WhatIf`/`SupportsShouldProcess` e test Pester, e si eseguono solo sul PC pilota, dall'utente o con la sua conferma esplicita.
7. **Rollout.** Tutto ciò che gira sulle postazioni si prova prima su un solo PC pilota, poi su 3, poi su 11 (D-15).
8. **Tracciabilità.** Ogni funzionalità, test e commit cita gli ID dei requisiti che soddisfa (skill `requirements-traceability`).
9. **Decisioni.** Se un requisito o una decisione sembra sbagliato o impossibile, fermati e chiedi. Non cambiare comportamento in silenzio.

## Stack

| Parte | Tecnologia |
| --- | --- |
| Agente | C# .NET 10, Worker Service come servizio di Windows |
| Shell | C# .NET 10, WPF + WebView2 a schermo intero |
| Server | ASP.NET Core (.NET 10), SignalR, EF Core + SQLite, servizio di Windows |
| Logica condivisa | `Underdome.Domain` (macchina a stati, calcolo importo: codice puro e testato) |
| Frontend postazione e pannello | React + TypeScript + Vite, npm workspaces |
| Script di sistema | PowerShell 7 + Pester |
| Test | xUnit (.NET), Vitest + Testing Library (web), Pester (PowerShell) |

## Struttura del repository (da creare in M1)

```
Underdome_LAN/
├─ CLAUDE.md
├─ .agents/  .skill/                # sorgenti di subagenti e skill (→ .claude/ con setup-claude.ps1)
├─ Underdome.sln
├─ Directory.Build.props            # net10.0, Nullable, TreatWarningsAsErrors, analyzers
├─ src/
│  ├─ Underdome.Contracts/          # DTO e messaggi agente↔server↔shell
│  ├─ Underdome.Domain/             # stati postazione, sessioni, calcolo importo
│  ├─ Underdome.Server/             # API, hub SignalR, EF Core, WoL, backup, serve il pannello
│  ├─ Underdome.Agent/              # servizio postazione
│  └─ Underdome.Shell/              # host WPF + WebView2 per web/client-ui
├─ tests/
│  ├─ Underdome.Domain.Tests/
│  ├─ Underdome.Server.Tests/
│  └─ Underdome.Agent.Tests/
├─ web/
│  ├─ package.json                  # npm workspaces
│  ├─ design-system/                # token e componenti da docs/design
│  ├─ client-ui/                    # frontend postazione (1920×1080, controller)
│  └─ panel/                        # pannello gestore (tablet, touch)
├─ scripts/
│  ├─ setup-claude.ps1              # copia .agents/ e .skill/ in .claude/
│  ├─ build.ps1  test.ps1  dev.ps1
│  └─ lockdown/                     # PowerShell + Pester, solo PC pilota
├─ installer/                       # Fase 2
└─ docs/
```

## Comandi

Su Windows, da PowerShell 7 nella radice del repository. Gli script vanno creati in M1. Finché non esistono, usa i comandi diretti.

```powershell
./scripts/build.ps1          # dotnet build + npm run build (web)
./scripts/test.ps1           # dotnet test + npm test + Invoke-Pester scripts/lockdown
./scripts/dev.ps1            # server in locale + vite dev per panel e client-ui

dotnet build Underdome.sln -c Debug
dotnet test Underdome.sln
cd web; npm install; npm run build; npm test
Invoke-Pester scripts/lockdown -Output Detailed
```

Prerequisiti: .NET 10 SDK, Node.js LTS, PowerShell 7, WebView2 Runtime. Se manca qualcosa, dillo all'utente invece di installarlo in silenzio.

## Come lavorare

1. Apri `docs/02-piano-di-lavoro.md` e prendi la prima milestone non chiusa. La M0 (progettazione tecnica) va fatta e approvata dall'utente prima di scrivere codice applicativo.
2. Ogni funzionalità segue il **flusso piano → implementazione → test** (sezione sotto): la pianifica un agente, la implementa un altro, la testa un terzo.
3. Per la logica di dominio (stati, calcolo importo, riconciliazione) i casi di test si fissano nel piano e i test si scrivono prima del codice.
4. Esegui `./scripts/test.ps1`. Non dichiarare finito nulla con test rossi o non eseguiti.
5. Prima di chiudere una funzionalità o una milestone che tocca agente, shell, lockdown o rete, fai passare il lavoro dal subagente `security-reviewer`.
6. Aggiorna le caselle del piano di lavoro e, se cambia qualcosa di architetturale, `docs/04-progettazione-tecnica.md`.
7. Commit piccoli, messaggio in inglese, con gli ID requisito: `feat(server): session billing with 30-min minimum [TR-02, TR-04]`. Li fa l'utente: tu proponi solo il messaggio.

## Flusso di una funzionalità: piano → implementazione → test

Ogni volta che si implementa una funzionalità lavorano tre agenti diversi, in quest'ordine. La sessione principale coordina e non salta passaggi; non pianifica, implementa e testa da sola la stessa funzionalità.

1. **Piano – `feature-planner`.** Scrive `docs/plans/NNN-slug.md`: requisiti, lato (server/postazione/condiviso), un solo implementatore, progettazione, criteri di accettazione, casi di test, rischi. Non scrive codice. Se ci sono domande aperte, la sessione principale le porta all'utente prima di andare avanti. Il piano passa da `bozza` ad `approvato`; se tocca decisioni, requisiti o sicurezza, lo approva l'utente.
   **Domande all'utente prima di implementare.** Prima del passo 2 la sessione principale porta all'utente, sempre, le domande del caso: le domande aperte del piano, le scelte di comportamento o di interfaccia lasciate libere, i valori predefiniti. Si implementa solo dopo le risposte, che vanno scritte nel piano.
2. **Implementazione – l'implementatore indicato nel piano** (`server-engineer`, `windows-agent-engineer`, `frontend-engineer` o `lockdown-engineer`). Lavora solo dal piano approvato e non ne esce. Stato: `implementato`.
3. **Test – `qa-engineer`.** Indipendente dall'implementatore: verifica ogni criterio di accettazione del piano, scrive i test mancanti, esegue l'intera suite e non tocca il codice applicativo. Se qualcosa fallisce, il rapporto torna all'implementatore (passo 2) e poi di nuovo a `qa-engineer`, finché l'esito è "verificato". Stato: `testato`.
4. **Revisione – `security-reviewer`**, se il piano tocca agente, shell, lockdown, rete, autenticazione o credenziali. I problemi bloccanti tornano al passo 2.
5. **Chiusura.** La sessione principale aggiorna il piano (`chiuso`), le caselle di `docs/02-piano-di-lavoro.md` e propone all'utente il messaggio di commit con i requisiti e il piano. **I commit li fa l'utente**: nessun agente fa `git init`, commit o push.

Un lavoro che tocca più lati si divide in più piani, uno per implementatore, nell'ordine indicato dal pianificatore (di solito prima `Contracts` e `Domain`). Fanno eccezione solo correzioni banali (refusi, una riga di configurazione) e la documentazione.

## Subagenti e skill: dove stanno

I sorgenti sono in `.agents/` (subagenti) e `.skill/` (skill). Claude Code li carica da `.claude/agents/` e `.claude/skills/`, quindi:
- al primo avvio, se `.claude/agents/` o `.claude/skills/` mancano o sono vuote, esegui `./scripts/setup-claude.ps1` e chiedi all'utente di riavviare la sessione di Claude Code, così vengono caricati;
- per modificare un agente o una skill, cambia il file in `.agents/` o `.skill/` e riesegui lo script. Non modificare direttamente le copie in `.claude/`.

## Subagenti (`.agents/` → `.claude/agents/`)

| Agente | Quando usarlo |
| --- | --- |
| `feature-planner` | Primo passo di ogni funzionalità: scrive il piano in `docs/plans/`, non scrive codice |
| `server-engineer` | Server ASP.NET Core, SignalR, EF Core/SQLite, sessioni, conto, Wake-on-LAN, backup |
| `windows-agent-engineer` | Servizio agente, shell WPF/WebView2, WTS, processi, named pipe |
| `frontend-engineer` | `web/client-ui`, `web/panel`, `web/design-system`, gamepad, animazioni |
| `lockdown-engineer` | Script PowerShell: utente cliente, shell, criteri, AppLocker/WDAC, pulizia profili e launcher |
| `security-reviewer` | Revisione in sola lettura contro SC-*, AG-11..13 e SC-13, prima di chiudere milestone sensibili |
| `qa-engineer` | Terzo passo di ogni funzionalità: verifica il piano con i test; copertura dei requisiti, checklist di collaudo sul PC pilota |

## Skill (`.skill/` → `.claude/skills/`)

| Skill | Contenuto |
| --- | --- |
| `requirements-traceability` | Come citare e tracciare gli ID dei requisiti |
| `billing-rules` | Tariffe, minimo, formula, eventi di sessione, casi di test obbligatori |
| `underdome-design-system` | Palette, font, componenti, regole per l'interfaccia 10-foot e per il pannello |
| `launcher-integration` | Comandi di avvio, rilevamento giochi, pulizia sessioni, aggiornamento da riga di comando |
| `build-and-test` | Build, test, convenzioni .NET/web/PowerShell, definizione di "fatto" |
| `pilot-pc-checklist` | Verifiche manuali sul PC pilota (Fase 0 e collaudi) |

## Convenzioni

- **Lingua**: codice, identificatori e commit in inglese; testi visibili agli utenti in italiano, in file di risorse (NF-10); documentazione in italiano.
- **.NET**: nullable attivo, `async` fino in fondo, `ILogger` strutturato (mai segreti nei log), opzioni con `IOptions<T>`, niente `static` mutabile. Logica pura in `Underdome.Domain`, senza dipendenze da infrastruttura.
- **Web**: componenti funzionali con TypeScript `strict`, solo token del design system (niente colori sparsi), navigazione spaziale centralizzata in un unico hook del gamepad.
- **Orari**: salvati in UTC, mostrati in Europe/Rome.

## Cose che puoi fare solo con l'utente

- Qualunque prova con giochi veri, anticheat, Wake-on-LAN e pulizia degli account: serve il PC pilota (skill `pilot-pc-checklist`).
- Esecuzione degli script di lockdown, installazione di servizi, modifiche a utenti e criteri di Windows.
- Configurazione di router, DNS, LanCache: è infrastruttura, rimandata (D-16).
- Account di sala e credenziali: le inserisce l'utente o Max, mai tu.

## Definizione di "fatto"

Una funzionalità è finita quando:
- compila senza warning;
- ha test che coprono i requisiti citati e passano;
- rispetta il design system, se ha interfaccia;
- è passata da `security-reviewer`, se tocca agente, shell, lockdown o rete;
- è spuntata nel piano di lavoro, con i passi di verifica sul PC pilota annotati se servono.
