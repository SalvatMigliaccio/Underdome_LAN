# 028 – Ambiente di test locale end-to-end (`scripts/dev.ps1` e guida comandi di avvio)

## 1. Obiettivo

Estendere `scripts/dev.ps1` (con i relativi test Pester e controllo PSScriptAnalyzer) e redigere una guida operativa concisa in `docs/guides/local-dev-panel.md` così che l'utente possa avviare e testare in locale sul proprio PC Windows l'intero pannello M3 in tempo reale — server HTTPS, pannello Vite con proxy dev, operatore Admin di sviluppo e uno o più `FakeAgent` interattivi — con comandi chiari e ripetibili, senza mai salvare segreti o PIN nel repository.

## 2. Requisiti

- Milestone: **M3 – Pannello MVP** (richiesta esplicita dell'utente per l'ambiente di test locale di tutta M3).
- **D-03** (stack .NET + Vite + PowerShell 7), **NF-09** (nessuna porta, percorso di prodotto o PIN scritto nello script), **SC-13** / **SC-14** (solo HTTPS verso il server, nessun PIN o token in chiaro negli script/argomenti di processo, certificato dev verificato), regola 5 `CLAUDE.md` (nessun segreto nel repo).

## 3. Lato

**Strumenti del repository** (`scripts/dev.ps1`, `scripts/tests/Scripts.Tests.ps1`, `docs/guides/local-dev-panel.md`).

## 4. Implementatore

**`lockdown-engineer`** (unico agente con competenza PowerShell 7 + Pester + PSScriptAnalyzer, coerente con piano `004`). Dipende da **016**, **020**, **021** e **023**–**027**. Non richiede revisione `security-reviewer` dedicata (rientra nel contesto finale M3).

## 5. Progettazione

### 5.1 Estensione di `scripts/dev.ps1`

Mantenere piena retrocompatibilità con `./scripts/dev.ps1`, `./scripts/dev.ps1 -Only Server|Panel|Client`, e `./scripts/dev.ps1 -WhatIf` (testati in `scripts/tests/Scripts.Tests.ps1`), e aggiungere:

- Nuovo valore in `-Only`: **`PanelTest`** (avvia `Server` + `Panel`, omettendo `client-ui` che arriva in M5).
- Nuovo parametro opzionale **`-FakeAgents <int[]>`** (es. `-FakeAgents 1,2,7`, validato `1..99` senza duplicati):
  - Dopo aver verificato che il server sia raggiungibile su `/health` (URL letto da `src/Underdome.Server/appsettings.Development.json`, mai hardcoded nello script, `NF-09`) — o stampando il comando pronto se usato con `-WhatIf`:
    1. Per ogni numero di postazione `<n>` indicato, verifica se esiste il token cache locale `%LOCALAPPDATA%\Underdome\FakeAgent.Dev\station-<n>.dpapi`.
    2. Se manca, esegue `dotnet run --project src/Underdome.Server --no-build -- admin enrollment-code --station <n>` (in `Development` non richiede UAC se Q44 è approvato, oppure cattura il codice `XXXX-XXXX` in memoria senza loggarlo su file) e avvia una finestra PowerShell dedicata `Underdome dev - FakeAgent PC <n>` con:
       `dotnet run --project tools/Underdome.FakeAgent -- --server <urlDaConfig> --code <codice> --mac 02-00-00-00-00-<nn> --trust-dev-certificate --token-file <percorsoDpapi>`
    3. Se il file `.dpapi` esiste già, avvia direttamente `FakeAgent` con `--token-file` (zero rigenerazione codici al secondo avvio!).
    - *Sicurezza*: il codice monouso `XXXX-XXXX` passa solo al processo locale appena avviato e scade comunque appena consumato (1 utilizzo); nessun token o PIN viene mai stampato né scritto su file in chiaro.
- Nuovo switch opzionale **`-EnsureAdmin`** (attivo automaticamente quando si usa `-Only PanelTest` senza `-WhatIf`, disattivabile):
  - Esegue `dotnet run --project src/Underdome.Server -- admin operators` (dopo che il server ha creato/migrato il DB dev).
  - Se non c'è ancora nessun operatore `Admin`, chiede all'utente in modo sicuro `Read-Host -AsSecureString` il PIN (6–8 cifre) e il nome (default `DevAdmin`) e lo passa su **stdin** (`--pin-stdin`) a `admin create-operator`, senza mai scriverlo negli argomenti di processo né sullo schermo!
- Stampa finale chiara e leggibile in console con:
  - URL pannello Vite dev (letto da `web/panel/vite.config.ts` o messaggio di Vite, es. `http://localhost:5174`) e URL server HTTPS (letto da `appsettings.Development.json`, es. `https://localhost:5443`).
  - Promemoria rapido dei comandi nelle finestre `FakeAgent`: `req` (richiedi accesso), `game` (avvia gioco e fai partire il tempo), `staff` (chiama staff), `gap 10` (simula buco), `end` (termina sessione), `clean-fail` (simula pulizia fallita).
- Rispetta `SupportsShouldProcess` (`-WhatIf` non lancia processi, non tocca file, non chiama `Read-Host`).
- Rispetta tutte le regole di `PSScriptAnalyzerSettings.psd1` (zero warning/errori).

### 5.2 Guida operativa locale `docs/guides/local-dev-panel.md`

Breve guida pratica (max 1 pagina) per l'utente con i comandi copia-incolla esatti:
1. **Prerequisito una tantum certificato dev HTTPS**: `dotnet dev-certs https --trust` (se non già fidato sul PC di sviluppo).
2. **Build iniziale** (installa dipendenze web e compila .NET): `./scripts/build.ps1 -Configuration Debug`.
3. **Avvio rapido completo (consigliato)**:
   `./scripts/dev.ps1 -Only PanelTest -FakeAgents 1,2,7`
   (al primo avvio chiede nome + PIN del primo Admin in modo nascosto; apre Server HTTPS, Pannello Vite su `http://localhost:5174` con proxy verso `https://localhost:5443`, e 3 finestre interattive `FakeAgent` per PC 01, 02 e 07).
4. **Avvio manuale passo-passo** (se l'utente preferisce terminali singoli):
   - Terminale 1 (Server): `dotnet watch --project src/Underdome.Server run`
   - Bootstrap primo Admin (una volta sola): `dotnet run --project src/Underdome.Server -- admin create-operator --name Max --role Admin`
   - Terminale 2 (Pannello Vite dev con proxy): `npm --prefix web run dev --workspace @underdome/panel`
   - Terminale 3 (Agente simulato): genera codice con `dotnet run --project src/Underdome.Server -- admin enrollment-code --station 7`, poi `dotnet run --project tools/Underdome.FakeAgent -- --server https://localhost:5443 --code <CODICE> --mac 02-00-00-00-00-07 --trust-dev-certificate`
5. **Prova della build di produzione servita dal server (con CSP)**:
   `npm --prefix web run build --workspace @underdome/panel`, imposta `Panel:StaticRoot` in `appsettings.Local.json` (es. percorso a `web/panel/dist`), avvia il server e apri `https://localhost:5443`.
6. **Percorso completo di prova manuale M3** (checklist 5 minuti): login PIN → `req` su PC 07 (suono + Accetta) → `game` (tempo parte) → `Pausa`/`Ripresa` → `Termina` → `Da pagare dopo e pulisci` → tab `CASSA` (`Segna pagato` + `Esporta CSV`) → tab `CATALOGO` (`+ Aggiungi gioco` + immagine) → tab `IMPOSTAZIONI` (tariffa + sveglia WoL) → attesa inattività o `Blocca`.

### 5.3 File da creare / modificare

- Modificare: `scripts/dev.ps1`, `scripts/tests/Scripts.Tests.ps1`.
- Creare: `docs/guides/local-dev-panel.md`.

## 6. Criteri di accettazione

1. `./scripts/dev.ps1 -WhatIf` e `./scripts/dev.ps1 -Only PanelTest -FakeAgents 1,2,7 -WhatIf` completano senza errori e senza avviare alcun processo né leggere da console. [D-03, NF-09]
2. Nessuna porta, nessun PIN e nessun percorso assoluto di prodotto è hardcoded in `scripts/dev.ps1` (l'URL del server viene letto da `src/Underdome.Server/appsettings.Development.json`). [NF-09, regola 5 CLAUDE.md]
3. Il bootstrap `-EnsureAdmin` legge il PIN con `-AsSecureString` e lo passa solo via `--pin-stdin`, mai negli argomenti di processo né su console. [SC-14, regola 5 CLAUDE.md]
4. `scripts/dev.ps1` supera `PSScriptAnalyzer` con 0 Warning/Error e tutti i test Pester esistenti + nuovi in `scripts/tests/Scripts.Tests.ps1` passano. [D-03]
5. `docs/guides/local-dev-panel.md` documenta sia il comando unico (`dev.ps1 -Only PanelTest -FakeAgents ...`) sia i comandi manuali, inclusa la verifica della build SPA con CSP sul server HTTPS. [NF-10]
6. `./scripts/ci.ps1` (build + tutti i test .NET, Vitest, PSScriptAnalyzer, Pester) è completamente verde. [D-03]

## 7. Casi di test

| Criterio | Tipo | Input | Atteso |
| --- | --- | --- | --- |
| 1 | Pester `Scripts.Tests.ps1` | `./scripts/dev.ps1 -WhatIf`; `./scripts/dev.ps1 -Only PanelTest -WhatIf`; `./scripts/dev.ps1 -Only PanelTest -FakeAgents 1,7 -WhatIf` | Exit 0, nessun processo avviato (`ShouldProcess` rispettato), nessun blocco su stdin. |
| 2 | Pester `Scripts.Tests.ps1` | Analisi AST/testo di `scripts/dev.ps1` | Nessuna porta hardcoded (`5443`, `5174`), nessun PIN letterale, lettura URL da `appsettings.Development.json`. Trait `NF-09` |
| 3 | Pester `Scripts.Tests.ps1` | Analisi AST/testo di `scripts/dev.ps1` | Uso di `-AsSecureString` / `--pin-stdin`, mai flag `--pin` in riga di comando. Trait `SC-14` |
| 4 | `./scripts/test.ps1` | PSScriptAnalyzer + Pester su `scripts/` | 0 finding Warning/Error; Pester 100% Passed. |
| 5 | Verifica manuale (`qa-engineer` + utente) | Esecuzione di `./scripts/dev.ps1 -Only PanelTest -FakeAgents 1,7` sul PC di sviluppo | Server HTTPS, Pannello Vite e 2 `FakeAgent` attivi; richiesta `req` su PC 07 compare sul pannello con suono e si accetta con un click. |
| 6 | `./scripts/ci.ps1` | Esecuzione completa CI locale | Verde (xUnit + Vitest + PSScriptAnalyzer + Pester). |

Casi obbligatori di `billing-rules`: non applicabili.

## 8. Vincoli e rischi

- **Regola 6 di `CLAUDE.md`**: `scripts/dev.ps1` non modifica mai utenti, registro, criteri o servizi di Windows; avvia solo processi di sviluppo nella sessione corrente.
- **Readiness race condition**: all'avvio di `dotnet watch`, il server può impiegare alcuni secondi prima di rispondere su `/health` e applicare le migrazioni SQLite; lo script deve attendere `/health` con timeout ragionevole (es. 45 s) prima di invocare `admin operators` o `admin enrollment-code`.
- **Certificato HTTPS dev**: con `Invoke-WebRequest` verso `https://localhost:5443/health` usare `-SkipCertificateCheck` (PowerShell 7) solo perché l'URL è `localhost` in `Development`, oppure verificare il trust dev-certs e avvisare chiaramente l'utente di eseguire `dotnet dev-certs https --trust` se manca.

## 9. Fuori ambito

- Installazione come servizio Windows sul tablet Surface Pro 5 (già coperta in `docs/guides/server-install.md`, da aggiornare brevemente alla chiusura di M3 con `admin create-operator` e `Panel:StaticRoot`).
- Script di lockdown postazioni (`scripts/lockdown/`, M6).

## 10. Stato

`testato` (2026-12-14, qa-engineer; vedi "Riverifica qa-engineer" sotto). `implementato` (2026-12-14). Approvato il 2026-12-11 (l'utente ha approvato in blocco le proposte delle domande aperte Q36–Q53 e confermato l'allineamento dei mockup).

Correzioni `lockdown-engineer` (2026-12-14) sui difetti della verifica del 2026-12-12:
1. Creata la guida `docs/guides/local-dev-panel.md` (criterio 5): prerequisiti, tutte le varianti di `dev.ps1`, primo Admin, prima registrazione `FakeAgent` (Amministratore, D-29) e token DPAPI riusato, cartelle di dati e token, comandi interattivi, dove si leggono URL e porte, comandi manuali, prova della build SPA con CSP, pulizia e problemi frequenti.
2. Con `-WhatIf -FakeAgents …` lo script stampa per ogni postazione il comando `FakeAgent` pronto (segnaposto `<CODICE>` se il token DPAPI manca), senza rete, senza `Read-Host` e senza avviare processi (par. 5.1).
3. Il `FakeAgent` si compila una sola volta (`dotnet build tools/Underdome.FakeAgent`, dentro `ShouldProcess`, dopo `/health`) e le finestre usano `dotnet run … --no-build`.
Nuovi test Pester in `scripts/tests/Scripts.Tests.ps1` per i punti 2 e 3; `dotnet` è sempre simulato con `Mock`.

Nota qa-engineer: `scripts/dev.ps1` risulta già implementato ma lo stato non è stato portato a `implementato`.

### Verifica qa-engineer (2026-12-12) – esito: da correggere

| Criterio | Test | Esito |
| --- | --- | --- |
| 1 – `-WhatIf` senza processi né console | Pester `Piano 028 dev.ps1 …` → contesto "criterio 1" (4 combinazioni, `Start-Process`/`Read-Host`/`Invoke-WebRequest` mai chiamati), "validazione di -FakeAgents" (duplicati, 0, 100) | passato |
| 2 – nessuna porta, PIN o percorso; URL da `appsettings.Development.json` | Pester contesto "criterio 2" + `NF-09 nessuna porta negli script` + "percorsi con lettera di unità"; avvio simulato con token presente (URL `/health` e `--server` letti dalla configurazione, `--token-file` in `LocalApplicationData\Underdome\FakeAgent.Dev`) | passato |
| 3 – PIN con `-AsSecureString` solo via `--pin-stdin` | Pester contesto "criterio 3" (analisi AST/testo) | passato |
| 4 – PSScriptAnalyzer 0 finding, Pester verde | `./scripts/test.ps1` (via `ci.ps1`) | passato |
| 5 – guida `docs/guides/local-dev-panel.md` | – | **fallito**: il file non esiste |
| 6 – `./scripts/ci.ps1` verde | `ci.ps1` | passato |
| Caso di test 5 – prova dal vivo `-Only PanelTest -FakeAgents 1,7` | manuale (utente) | da collaudare sul PC di sviluppo |

Difetti per l'implementatore (`lockdown-engineer`):
1. **Bloccante – criterio 5.** Manca `docs/guides/local-dev-panel.md` (par. 5.2 e 5.3): atteso la guida con comando unico, comandi manuali e verifica della build SPA con CSP; ottenuto: in `docs/guides/` c'è solo `server-install.md`.
2. **Minore – par. 5.1.** Con `-WhatIf -FakeAgents …` lo script non stampa il comando FakeAgent pronto (`scripts/dev.ps1:334`, tutto il blocco è dentro `ShouldProcess`): compare solo il messaggio WhatIf "Avvio in una nuova finestra PowerShell". Allineare il codice o il piano.
3. **Rischio da verificare nel collaudo – `scripts/dev.ps1:353-372`.** Ogni finestra FakeAgent esegue `dotnet run --project tools/Underdome.FakeAgent` (senza `--no-build`) quasi in contemporanea: con più postazioni le build concorrenti dello stesso progetto possono scontrarsi su `obj/`/`bin/`. Valutare una `dotnet build` unica seguita da `--no-build`.
4. **Nota.** I test Pester del piano (par. 5.3) non erano stati aggiunti dall'implementatore; li ha scritti qa-engineer in `scripts/tests/Scripts.Tests.ps1`.

### Riverifica qa-engineer (2026-12-14) – esito: verificato → `testato` (2026-12-14)

I tre difetti della verifica del 2026-12-12 sono corretti. Lo script risultante include anche le modifiche del piano 033 (verificate a parte).

| Criterio | Test | Esito |
| --- | --- | --- |
| 1 – `-WhatIf` senza processi, rete né console | Pester `Piano 028 …` contesto "criterio 1" (4 combinazioni) e "-WhatIf -FakeAgents mostra il comando FakeAgent pronto, con --code-env se il token manca"; `Piano 033 …` "con -WhatIf non genera codici" | passato |
| 2 – nessuna porta, PIN o percorso; URL da `appsettings.Development.json` | Pester contesto "criterio 2", `NF-09 nessuna porta negli script`, "percorsi con lettera di unità" | passato |
| 3 – PIN con `-AsSecureString` solo su `--pin-stdin` | Pester contesto "criterio 3" | passato |
| 4 – PSScriptAnalyzer 0 finding, Pester verde | `ci.ps1` → `test.ps1`: "PSScriptAnalyzer: nessun problema", Pester 124/124 | passato |
| 5 – guida `docs/guides/local-dev-panel.md` | nuovi Pester qa "la guida esiste", "documenta il comando unico, i comandi manuali e la prova della build SPA con CSP" | passato |
| 6 – `ci.ps1` verde | `ci.ps1` (2026-12-14) | passato |
| Rischio 3 – build unica + `--no-build` | Pester "compila il FakeAgent una sola volta prima di aprire le finestre" | passato |
| Caso 5 – prova dal vivo | manuale | da collaudare sul PC di sviluppo |

Test aggiunti da qa-engineer (2026-12-14), `scripts/tests/Scripts.Tests.ps1`, Describe "Verifica qa-engineer piani 028 e 033": esistenza e contenuto della guida; prima registrazione senza elevazione (codice 5 → messaggio D-29, nessuna finestra FakeAgent); output inatteso di `enrollment-code` (errore che non ripete l'output); `-EnsureAdmin` con Admin già attivo (nessun `Read-Host`, nessun `create-operator`).

Osservazione non bloccante (`lockdown-engineer`, documentazione): `docs/guides/local-dev-panel.md:100` (avvio manuale) passa ancora il codice con `--code <CODICE>` sulla riga di comando; dopo il piano 033 si può suggerire `$env:UNDERDOME_FAKEAGENT_ENROLLMENT_CODE = '<CODICE>'` + `--code-env UNDERDOME_FAKEAGENT_ENROLLMENT_CODE`. Il percorso manuale è digitato dall'utente, quindi non è un difetto del criterio 5.

Da collaudare a mano sul PC di sviluppo (utente):
1. PowerShell 7 **come Amministratore**: `./scripts/dev.ps1 -Only PanelTest -FakeAgents 1,7` con token assenti → finestre server, pannello e 2 FakeAgent; creazione del primo Admin con PIN nascosto; nessun errore di compilazione concorrente nelle finestre FakeAgent.
2. `req` su PC 07 → richiesta sul pannello con suono, accettazione con un tocco.
3. Secondo avvio da PowerShell **non** elevato: i FakeAgent riusano il token DPAPI senza chiedere codici.
4. `./scripts/dev.ps1 -Only PanelTest -FakeAgents 1,7 -WhatIf`: nessuna finestra, solo anteprima dei comandi.

**Stato finale: `chiuso` (2026-12-14).** Verificato da `qa-engineer` e approvato da `security-reviewer` (2026-12-14). Prova dal vivo `dev.ps1 -Only PanelTest -FakeAgents 1,7` da eseguire con l'utente.

## Domande decise

Domande trasversali (`Q36`–`Q42`) nel piano `016`; domanda condivisa `Q52` (flusso `FakeAgent` + `scripts/dev.ps1`) nel piano `021`. Nessuna domanda aggiuntiva.
