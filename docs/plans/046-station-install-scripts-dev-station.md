# 046 – Script della postazione: installazione di agente e shell sul PC pilota e postazione locale in `dev.ps1`

## 1. Obiettivo

Fornire gli script PowerShell, con `-WhatIf` e test Pester, che installano, aggiornano e disinstallano agente, shell e frontend **sul PC pilota** (servizio SYSTEM ad avvio automatico con riavvio in caso di errore, cartelle e ACL, sorgenti del registro eventi), e aggiungere a `scripts/dev.ps1` una modalità che avvia sul PC di sviluppo agente (console, `CurrentUser`) e shell contro il server locale.

## 2. Requisiti

- Milestone: **M4**, casella 1 (avvio automatico) e prove sul PC pilota di tutte le caselle.
- **AG-01** (parte con Windows prima di qualsiasi accesso e si riavvia da solo se si chiude), **SC-01** (servizio `LocalSystem`, cartelle del programma non scrivibili dal cliente), **NF-08** (installazione ripetibile: anticipo minimo, l'installer vero è Fase 2), **NF-09**, **D-15** (prima un solo PC pilota), **CLAUDE.md** regole 2, 5, 6.

## 3. Lato

**Postazione** (script): `scripts/station/`, `scripts/dev.ps1`, test Pester in `scripts/station/tests/` e accanto a quelli esistenti di `dev.ps1`; guida `docs/guides/pilot-m4-agent-shell.md`.

## 4. Implementatore

**`lockdown-engineer`** (come i piani 004 e 028). Dipende da **036** (percorsi, `enroll`), **040** (percorso della shell), **042** (configurazione della shell), **043** (`dist` del frontend). Nessuna modifica a utenti, shell di Windows o criteri: quelli sono M6.

## 5. Progettazione

### 5.1 `scripts/station/Install-UnderdomeStation.ps1`

`[CmdletBinding(SupportsShouldProcess, ConfirmImpact = 'High')]`, `Set-StrictMode -Version Latest`, `#Requires -RunAsAdministrator` controllato all'inizio con messaggio chiaro (niente elevazione automatica).

Parametri: `-PackagePath` (cartella con `Agent\`, `Shell\`, `ClientUi\` prodotti da `scripts/build.ps1 -Configuration Release` o da un nuovo `scripts/publish-station.ps1`, 5.3), `-ClientUserName` (utente cliente già esistente, creato a mano in Fase 0), `-InstallRoot` (predefinito `$env:ProgramFiles\Underdome`), `-ServiceName` (predefinito `Underdome.Agent`).

Passi (ognuno dietro `ShouldProcess`):
1. Verifica: utente cliente esistente e **non** membro di `Administrators` (altrimenti errore, SC-01); WebView2 Runtime presente (chiave `EdgeUpdate\Clients\{F3017226-…}`), altrimenti avviso (Q75).
2. Servizio già presente → arresto (`Stop-Service`) prima della copia.
3. Copia in `InstallRoot\Agent`, `\Shell`, `\ClientUi` (sostituzione completa, i file `appsettings.Local.json` esistenti si conservano).
4. ACL di `InstallRoot`: `SYSTEM` e `Administrators` controllo completo, `Users` lettura ed esecuzione; ereditarietà disattivata (il cliente non può sostituire i binari).
5. `appsettings.Local.json` dell'agente con `Agent:ClientUserName` (scritto solo se assente; mai segreti). Il consenso `Agent:Cleanup:PartialCleanupAcknowledged` **non** viene mai scritto dallo script: lo aggiunge l'utente a mano sul pilota se vuole (Q69).
6. Servizio: `New-Service -Name $ServiceName -BinaryPathName "<InstallRoot>\Agent\Underdome.Agent.exe" -StartupType Automatic` con account `LocalSystem`; descrizione da risorsa; ripristino con `sc.exe failure <nome> reset= 86400 actions= restart/1000/restart/1000/restart/5000` e `sc.exe failureflag <nome> 1` (riavvio anche quando esce con codice ≠ 0, AG-01). Nessun `delayed-auto`.
7. Sorgenti del registro eventi `Underdome.Agent` e `Underdome.Shell` (`New-EventLog` se assenti).
8. Avvio del servizio solo con `-Start`.
Non esegue `enroll` (richiede il codice monouso: la guida lo indica come passo manuale, Q71). Non tocca la shell di Windows, l'accesso automatico né i criteri (M6).

### 5.2 `Uninstall-UnderdomeStation.ps1`

`SupportsShouldProcess`: arresta e rimuove il servizio, rimuove `InstallRoot`; con `-RemoveData` rimuove anche `%ProgramData%\Underdome` (journal, token, cache), altrimenti li lascia.

### 5.3 `scripts/publish-station.ps1`

`dotnet publish` di agente e shell (`-c Release -r win-x64 --self-contained false`), copia di `web/client-ui/dist`, in `.\artifacts\station\` con la struttura attesa da 5.1. Nessun segreto, nessun indirizzo del server nei file prodotti.

### 5.4 `scripts/dev.ps1 -Only Station`

Nuovo valore di `-Only`: avvia il server locale (se non già attivo, come `PanelTest`), compila `client-ui` (`npm run build` del workspace) e avvia l'agente con `DOTNET_ENVIRONMENT=Development` (`SessionMode = CurrentUser`, `Agent:Shell:ExecutablePath` = shell compilata in Debug, `Shell:ClientUiDirectory` = `web/client-ui/dist`). La prima volta chiede di registrare l'agente di sviluppo: genera il codice con la CLI amministrativa del server (come fa già per il FakeAgent) e lo passa a `enroll` tramite **stdin**, mai come argomento né nei log (piano 033). `-WhatIf` mostra i comandi senza eseguirli.

### 5.5 Guida `docs/guides/pilot-m4-agent-shell.md`

Passi numerati per l'utente sul PC pilota: prerequisiti (Fase 0 fatta, utente cliente standard, WebView2), `publish-station.ps1` sul PC di sviluppo, copia sul pilota, `Install-UnderdomeStation.ps1 -WhatIf` e poi reale, `enroll` da prompt elevato con il codice dal pannello, `appsettings.Local.json` per il consenso alla pulizia parziale (solo pilota), avvio del servizio, raccolta dei log (`Get-WinEvent -ProviderName Underdome.*`), disinstallazione. Rimanda alle prove dei piani 036–045 e al 047.

## 6. Criteri di accettazione

1. Gli script hanno `SupportsShouldProcess`; con `-WhatIf` non modificano nulla (verificato con mock in Pester). [CLAUDE.md regola 6]
2. L'installazione crea un servizio `LocalSystem` ad avvio automatico con riavvio dopo errore e `failureflag` attivo. [AG-01, SC-01]
3. Lo script rifiuta un utente cliente amministratore e non scrive mai segreti né il consenso alla pulizia parziale. [SC-01, Q69]
4. ACL della cartella d'installazione: il cliente legge ed esegue, non scrive. [SC-01]
5. La disinstallazione rimuove servizio e programmi; i dati restano salvo `-RemoveData`. [NF-08]
6. `dev.ps1 -Only Station` avvia server, agente in `CurrentUser` e shell sul PC di sviluppo senza installare servizi né richiedere privilegi, con il codice di registrazione passato solo via stdin. [CLAUDE.md regola 6, regola 5]
7. PSScriptAnalyzer senza problemi; Pester verde. [NF-08]

## 7. Casi di test

### Automatici (PC di sviluppo, solo con mock: gli script non si eseguono davvero)

| Criterio | Tipo | Input | Atteso |
| --- | --- | --- | --- |
| 1 | Pester `Install-UnderdomeStation.Tests.ps1` | `-WhatIf` con mock di `New-Service`, `Copy-Item`, `Set-Acl`, `sc.exe`, `New-EventLog` | nessun mock invocato. `Describe 'AG-01 …'` |
| 2 | Pester | esecuzione con `-Confirm:$false` e mock | `New-Service` con `StartupType Automatic` e percorso giusto; `sc.exe failure … restart/1000…` e `failureflag … 1` |
| 3 | Pester | `Get-LocalGroupMember Administrators` (mock) contiene l'utente cliente | errore, nessuna modifica; `appsettings.Local.json` scritto senza `PartialCleanupAcknowledged`. `Describe 'SC-01 …'` |
| 4 | Pester | ACL calcolata dalla funzione `New-StationAcl` | `Users` `ReadAndExecute`, nessun `Write`, ereditarietà disattivata |
| 5 | Pester `Uninstall-UnderdomeStation.Tests.ps1` | con e senza `-RemoveData` | `%ProgramData%\Underdome` rimossa solo nel secondo caso |
| 6 | Pester (test esistenti di `dev.ps1` estesi) | `-Only Station -WhatIf` | comandi attesi; nessun `New-Service`; codice passato a `enroll` via stdin, assente dalla riga di comando e dal log |
| 7 | Comando (qa) | `./scripts/test.ps1` | PSScriptAnalyzer pulito, Pester verde |

### Collaudo sul PC pilota (con l'utente, secondo la guida 5.5)

1. `Install-UnderdomeStation.ps1 -WhatIf`, poi installazione reale: servizio `Underdome.Agent` presente, `Automatico`, account `LocalSystem` (`Get-CimInstance Win32_Service`).
2. Riavvio del PC senza accesso: il servizio è `Running` prima di qualsiasi accesso (AG-01) e il pannello mostra la postazione `Online`.
3. `Stop-Process -Name Underdome.Agent -Force` da amministratore: il servizio riparte entro pochi secondi (AG-01).
4. `icacls "C:\Program Files\Underdome"`: utenti solo lettura ed esecuzione.
5. Disinstallazione e reinstallazione: stato ripristinato senza nuova registrazione (dati conservati).

## 8. Vincoli e rischi

- **PC di sviluppo**: gli script di installazione non si eseguono mai qui (solo Pester con mock); `dev.ps1 -Only Station` non installa nulla.
- **Installer vero** (WiX/MSIX, aggiornamento automatico con ritorno alla versione precedente) resta Fase 2 (NF-07, NF-08): questi script sono il ponte per il pilota.
- **Segreti**: nessun token, codice o PIN negli script, negli argomenti o nei log.
- Revisione `security-reviewer`: sì (servizio SYSTEM, ACL).

## 9. Fuori ambito

- Utente cliente, shell di Windows, accesso automatico, criteri, AppLocker, profilo usa-e-getta (M6).
- Rollout su 3 e 11 postazioni (M7, M8).

## 10. Domande decise

| # | Domanda | Proposta consigliata | Alternative |
| --- | --- | --- | --- |
| Q77 | **Come si installa agente e shell sul PC pilota in M4**, visto che l'installer è previsto in Fase 2 (NF-08)? | Script PowerShell `Install-UnderdomeStation.ps1` / `Uninstall-…` con `-WhatIf` e Pester, eseguiti **da te** sul pilota da prompt elevato seguendo una guida; servizio `LocalSystem` automatico con riavvio dopo errore. | (B) Installazione a mano con comandi elencati nella guida (meno ripetibile). (C) Anticipare l'installer WiX/MSIX in M4 (più lavoro, decisione di Fase 2). |

## 11. Stato

`approvato` (2026-12-15). L'utente ha approvato in blocco tutte le proposte consigliate delle domande aperte Q61–Q77.

`implementato` (2026-12-15, `lockdown-engineer`). Nessuno script è stato eseguito su questa macchina: verifiche solo con Pester (Mock di servizi, `sc.exe`, `Set-Acl`, utenti, gruppi, registro eventi, processi e rete; file copiati solo in `TestDrive`) e PSScriptAnalyzer. Note di implementazione e scostamenti:
- **Amministratore**: al posto di `#Requires -RunAsAdministrator` (che bloccherebbe lo script prima di qualunque messaggio e renderebbe impossibili i test con Mock) la prima istruzione è `Test-IsAdministrator` con messaggio chiaro, senza elevazione automatica; lo verifica `StationConventions.Tests.ps1`.
- **Registro eventi**: in PowerShell 7 `New-EventLog` esiste solo tramite la compatibilità con Windows PowerShell; si usa `[System.Diagnostics.EventLog]::CreateEventSource/SourceExists` dietro `ShouldProcess`. La disinstallazione rimuove anche le due sorgenti (rollback completo; gli eventi scritti restano).
- **NF-09**: nomi di cartelle ed eseguibili, testi del servizio (NF-10), azioni di ripristino, sorgenti e chiavi WebView2 in `scripts/station/UnderdomeStation.psd1`; `-ServiceName` per default da `Agent:ServiceName` del pacchetto (`Underdome.Agent`), avviso se diverso.
- **Configurazione**: `Agent\appsettings.Local.json` (solo se assente) contiene `Agent:ClientUserName` **e** `Agent:Shell:ExecutablePath` (il piano 040 assegna al 046 la scrittura del percorso). La shell non legge `appsettings.Local.json`: se `-InstallRoot` è diverso da `%ProgramFiles%\Underdome`, lo script allinea `Shell:AgentExecutablePath` e `Shell:ClientUiDirectory` nell'`appsettings.json` installato della shell. Un `appsettings.Local.json` presente nel pacchetto viene scartato.
- **Utente cliente**: confronto con il gruppo Administrators per SID `S-1-5-32-544` (indipendente dalla lingua), poi per nome; se i membri non si leggono lo script si ferma (fail-closed). ACL con soli SID noti.
- **Sicurezza aggiunta**: `-InstallRoot` e `-DataRoot` rifiutano percorsi relativi, radici di unità e cartelle di sistema; una cartella esistente non vuota senza il marcatore `.underdome-station` non si usa; la disinstallazione cancella l'intera cartella solo con il marcatore (altrimenti solo `Agent`, `Shell`, `ClientUi`). Servizio esistente con altro eseguibile o account diverso da `LocalSystem`: errore. Percorso del servizio tra virgolette.
- **`publish-station.ps1`**: toglie dal pacchetto `appsettings.Local.json` e `appsettings.Development.json`, si ferma su file di segreti e se `VITE_MEDIA_ORIGIN` non coincide con `Shell:MediaHost`; `artifacts/` aggiunto a `.gitignore`. DA VERIFICARE: `-r win-x64` può aggiornare i `packages.lock.json`.
- **`dev.ps1 -Only Station`**: nuovo parametro `-StationNumber` (serve solo alla prima registrazione, per `admin enrollment-code --station`); l'agente gira dall'eseguibile Debug (trovato sotto `bin/Debug` senza scrivere il framework) con `--Agent:Shell:ExecutablePath=…` e `--Agent:Tls:TrustDevelopmentCertificate=true` come argomenti dell'host; `DOTNET_ENVIRONMENT=Development` e `Shell__ClientUiDirectory` solo nell'ambiente della finestra (`Start-Process -Environment`), che la shell eredita. Il server si avvia solo se `/health` non risponde già. `enroll` riceve il codice solo su stdin (`Invoke-DevAgentEnroll`). La variabile del ciclo dei FakeAgent è stata rinominata (`$fakeAgentNumber`) perché in PowerShell coincideva con `$StationNumber`.
- `scripts/test.ps1` e `scripts/PesterConfiguration.psd1` includono `scripts/station`.

File toccati: `scripts/station/{Install-UnderdomeStation.ps1,Uninstall-UnderdomeStation.ps1,UnderdomeStation.psd1,README.md}` (nuovi), `scripts/station/tests/{Install-UnderdomeStation.Tests.ps1,Uninstall-UnderdomeStation.Tests.ps1,StationConventions.Tests.ps1,StationTestSupport.ps1}` (nuovi), `scripts/publish-station.ps1` (nuovo), `scripts/dev.ps1`, `scripts/tests/Scripts.Tests.ps1`, `scripts/test.ps1`, `scripts/PesterConfiguration.psd1`, `.gitignore`, `docs/guides/pilot-m4-agent-shell.md` (nuova), `docs/guides/local-dev-panel.md`, `.skill/pilot-pc-checklist/SKILL.md`.

`testato` (2026-12-18, `qa-engineer`). Verifica indipendente dal piano: criteri 1–5 Pester `Install-UnderdomeStation.Tests.ps1`, `Uninstall-UnderdomeStation.Tests.ps1`, `StationConventions.Tests.ps1` (solo Mock e `TestDrive`, nessuno script eseguito davvero); 6 `scripts/tests/Scripts.Tests.ps1` (`dev.ps1 -Only Station`: nessun servizio, codice solo su stdin); 7 PSScriptAnalyzer pulito e Pester 202 verdi.

- Scostamenti (`Test-IsAdministrator` al posto di `#Requires -RunAsAdministrator`, sorgenti del registro eventi via .NET, percorso della shell in `appsettings.Local.json`) coerenti con la regola 6 e NF-09. Restano "DA VERIFICARE" in `pilot-pc-checklist`.
- Suite: `./scripts/ci.ps1` verde (build Release 0 avvisi; xUnit 2 450 passati, 0 falliti, 1 saltato [`PublishedStation_HasOnlyAllowedNativeBinaries_AndNoDrivers`, senza `artifacts/station`]: Domain 740, Agent 303, Agent.IntegrationTests 19, Shell 126, Server 1 262; Vitest 400 [design-system 90, client-ui 65, panel 245]; Pester 202, 0 falliti; PSScriptAnalyzer pulito); `dotnet test Underdome.sln` ripetuto 5 volte di fila: 5 su 5 verdi, ognuna con 2 450 passati, 0 falliti, 1 saltato.
- Da collaudare sul PC pilota: guida `docs/guides/pilot-m4-agent-shell.md` §12 (esiti in `docs/06-collaudo-pilota.md`): voce 1 e guida paragrafi 4, 7, 8, 11.

**Stato finale: `chiuso` (2026-12-29).** M4 chiusa: QA verificato, revisione di sicurezza approvata con riserve (rilievi rimandati a M6 in `docs/02-piano-di-lavoro.md`), prova generale tablet + PC di Max riuscita (`docs/06-collaudo-pilota.md`).
