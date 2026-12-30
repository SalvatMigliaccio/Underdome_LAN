# 079 – Lockdown: AppLocker con divieti per editore degli strumenti Microsoft (I-4) e gruppo UnderdomeMaintainers (I-5)

## 1. Obiettivo

Correggere il criterio AppLocker del 073 prima di passare a Enforce: gli strumenti di Windows vietati al cliente si vietano anche per **firma e nome binario originale**, così una copia in una cartella di libreria scrivibile non parte (I-4), con un elenco allineato a LOLBAS e alle regole di blocco consigliate da Microsoft; un gruppo locale `UnderdomeMaintainers`, con dentro l'account del gestore, riceve le regole "tutto", così l'amministratore resta libero anche nella sessione non elevata (I-5).

## 2. Requisiti

- Milestone **M6**, casella 2 (AppLocker) e "Rilievi di sicurezza" (revisione dei piani 069–075: **I-4**, **I-5**, **M-5** solo annotato).
- **SC-02**, **SC-03**, **SC-04**, **SC-05**, **SC-12**, **SC-01**, **AG-11**, **NF-01**, **NF-08**, **NF-09**, **NF-10**, **D-15**, **Q125**, **Q128**.

## 3. Lato

**Postazione**: `scripts/lockdown/` (psd1, modulo, `Set-`/`Remove-UnderdomeAppLocker.ps1`, `Test-UnderdomeLockdown.ps1`, nuovo script di verifica), test Pester; guida `docs/guides/pilot-m6-lockdown.md` §3, §9.

## 4. Implementatore

**`lockdown-engineer`**. Indipendente dai piani 076–078 e 081; prima del **080** (stessi file del modulo e del psd1). Da completare e collaudare in Audit **prima** di `Set-UnderdomeAppLocker -Mode Enforce` sul pilota. Il nome del gruppo deve coincidere con `Agent:ClientGroups:Forbidden` dell'agente (077).

## 5. Progettazione

### 5.1 I-4: regole Deny per editore (dati in `UnderdomeAppLocker.psd1`)

- `MicrosoftPublisherName = 'O=MICROSOFT CORPORATION, L=REDMOND, S=WASHINGTON, C=US'` (DA VERIFICARE sul pilota con `Get-AppLockerFileInformation`).
- `DeniedMicrosoftBinaries`: elenco di `@{ BinaryName = '<NOME ORIGINALE>'; Collections = @('Exe') | @('Dll'); Source = 'Windows' | 'LOLBAS' | 'MS-block' }`. `BinaryName` = nome binario originale (campo `OriginalFilename` della versione, quello che AppLocker confronta), valori iniziali = nome del file in maiuscolo, **tutti DA VERIFICARE** con lo script di §5.3. Contenuto minimo:
  - **Exe, già vietati per percorso** (073): tutti i nomi di `DeniedWindowsTools` e di `DeniedWindowsToolPaths` (cmd, powershell, powershell_ise, pwsh, wscript, cscript, mshta, regedit, regedt32, reg, regsvr32, rundll32, msbuild, installutil, csc, certutil, bitsadmin, taskmgr, explorer, control, mmc, msiexec, schtasks, wmic, forfiles, setx, runas, cmstp, odbcconf, hh, pcalua, presentationhost, wsl, bash, openwith, notepad, write, msedge, iexplore).
  - **Exe, nuovi (LOLBAS e regole di blocco Microsoft)**: Microsoft.Workflow.Compiler, RegAsm, RegSvcs, vbc, jsc, ilasm, AddInProcess, AddInProcess32, AddInUtil, aspnet_compiler, dfsvc, mavinject, curl, tar, certreq, ftp, finger, SyncAppvPublishingServer, ScriptRunner, msdt, cmdl32, esentutl, expand, extrac32, xwizard, regini, resmon, perfmon, msconfig, winrs, InfDefaultInstall, dotnet, csi, rcsi, fsi, fsiAnyCpu, cdb, windbg, kd, ntkd, ntsd, dbghost, dbgsvc, wslconfig, wslhost, lxrun, runscripthelper, texttransform, visualuiaverifynative, wfc, bginfo, kill.
  - **Dll** (regole di blocco Microsoft): System.Management.Automation.dll, Microsoft.Build.dll, Microsoft.Build.Framework.dll, MSBuild.dll, lxssmanager.dll.
- Le eccezioni per percorso del 073 (`DeniedWindowsTools`, `DeniedWindowsToolPaths`) **restano** (doppia difesa); aggiunti alle eccezioni per percorso anche i nuovi nomi Exe presenti in `%WINDIR%`/`%SYSTEM32%`.
- `New-UnderdomeAppLockerPolicyXml`: nelle raccolte Exe e Dll, per ogni voce, una `FilePublisherRule` `Action="Deny"`, `UserOrGroupSid` = gruppo dei clienti, condizione `PublisherName = MicrosoftPublisherName`, `ProductName = '*'`, `BinaryName = <voce>`, `BinaryVersionRange LowSection="*" HighSection="*"`. Nome e descrizione della regola con il piano e `[SC-03, SC-04, SC-05]`; id deterministici come oggi. In AppLocker una Deny prevale sulle Allow: vale anche dentro le librerie (SC-05) e in `%WINDIR%`.

### 5.2 Convalida (`Get-UdlAppLockerPolicyProblem`)

- Una regola `Deny` è ammessa solo se: SID = gruppo dei clienti; `FilePublisherRule`; raccolta Exe o Dll; `PublisherName` uguale a `MicrosoftPublisherName`; `ProductName = '*'`; `BinaryName` non vuoto, senza `*`, presente in `DeniedMicrosoftBinaries` per quella raccolta. Ogni altra `Deny` (altri SID, percorso, editore diverso, `BinaryName = '*'`) è un problema.
- Ogni voce di `DeniedMicrosoftBinaries` deve avere la sua `Deny` nella raccolta indicata: una mancante è un problema.
- Le regole `Allow` per il cliente restano soggette ai controlli di oggi.

### 5.3 Verifica dei nomi sul pilota (`Test-UnderdomeAppLockerDenyList.ps1`, nuovo, sola lettura)

Stessi controlli iniziali di `Test-UnderdomeLockdown` (amministratore, agente, `Wts`) e richiede il modulo AppLocker. Per ogni voce cerca i file con quel nome in `%WINDIR%`, `%WINDIR%\System32`, `%WINDIR%\SysWOW64`, sottocartelle `Microsoft.NET\Framework*\v*` e nei percorsi di `DeniedWindowsToolPaths`; per ciascun file legge `Get-AppLockerFileInformation -Path` e confronta editore e nome binario con il psd1. Tabella `OK` / `KO` (editore o nome diverso, con il valore letto) / `ASSENTE` (nessun file: normale per strumenti non installati); codice di uscita 1 con almeno un `KO`. Nessuna modifica.

### 5.4 I-5: gruppo `UnderdomeMaintainers`

- `UnderdomeLockdown.psd1`: `MaintainerGroupName = 'UnderdomeMaintainers'`, descrizione (≤ 48 caratteri), testi nuovi (NF-10).
- `Set-UnderdomeAppLocker.ps1`, nuovo parametro `-MaintainerUserName <string[]>` (facoltativo). Prima di generare il criterio, ognuno con `ShouldProcess`:
  1. crea il gruppo locale se manca;
  2. aggiunge gli utenti indicati: devono esistere, essere utenti **locali** membri di Administrators, non essere l'utente cliente; altrimenti errore prima di qualunque modifica;
  3. controlli (sola lettura): l'utente cliente **non** deve essere nel gruppo (errore, nessuna modifica); con `-Mode Enforce` il gruppo deve contenere almeno un utente locale abilitato membro di Administrators, altrimenti l'applicazione si ferma con un messaggio che rimanda alla guida §3 (protezione contro il blocco dell'amministratore); con `-Mode Audit` solo un avviso se è vuoto.
- Criterio: per il SID del gruppo (letto sul momento) la stessa regola "tutto" degli amministratori in **ogni** raccolta (`*` per percorso; Appx editore `*`). La convalida accetta regole `*` solo per Administrators e per quel SID; il SID dei manutentori deve essere `S-1-5-21-…`, diverso da quello dei clienti e fuori da `ForbiddenRuleSids`; la regola deve esserci in tutte e cinque le raccolte.
- Perché funziona: un gruppo locale creato da noi non è filtrato da UAC (diversamente da Administrators, che nel token non elevato è *deny-only* e quindi non soddisfa le regole Allow); l'account del gestore lo mantiene anche nella sessione non elevata.
- `Remove-UnderdomeAppLocker.ps1`: il gruppo resta (come il gruppo dei clienti); lo dice in uscita.
- `Test-UnderdomeLockdown.ps1`: righe nuove — gruppo dei manutentori esistente; almeno un membro amministratore abilitato; cliente non membro (`KO` se membro). Tag `SC-02`.

### 5.5 Guida

- §3.1: `-MaintainerUserName <account del gestore>` alla prima esecuzione; `Test-UnderdomeAppLockerDenyList.ps1` e correzione dei nomi nel psd1 prima dell'Audit.
- §3.3, prova in Audit: accesso con l'account del gestore **non** elevato, uso di Esplora risorse, Gestione attività, PowerShell per 5 minuti; il rapporto non deve contenere eventi 8003 per quell'account.
- §3, nuova "Procedura di recupero" (amministratore bloccato in Enforce): (a) entrare con un account membro di `UnderdomeMaintainers`; (b) avvio in modalità provvisoria (Maiusc + Riavvia → Risoluzione dei problemi → Impostazioni di avvio → 4), accesso come amministratore, `Remove-UnderdomeAppLocker.ps1` o `Add-LocalGroupMember UnderdomeMaintainers <account>` — **DA VERIFICARE** sul pilota che AppLocker non si applichi in modalità provvisoria; (c) ultima risorsa: ambiente di ripristino di Windows, prompt dei comandi, cancellazione dei file `C:\Windows\System32\AppLocker\*.AppLocker` — **DA VERIFICARE** sul pilota in Audit prima di contarci.
- §3.6, prove in Enforce: copia di `C:\Windows\System32\cmd.exe` in una cartella di `LibraryFolders` avviata da cliente → bloccata (evento 8004 con la regola Deny per editore); un account amministratore di prova **non** nel gruppo, non elevato → bloccato; un membro del gruppo → libero.
- §9: il gruppo resta dopo la rimozione.

### 5.6 File

- **Modificare**: `scripts/lockdown/{UnderdomeAppLocker.psd1,UnderdomeLockdown.psd1,UnderdomeLockdown.psm1,Set-UnderdomeAppLocker.ps1,Remove-UnderdomeAppLocker.ps1,Test-UnderdomeLockdown.ps1,README.md}`.
- **Creare**: `scripts/lockdown/Test-UnderdomeAppLockerDenyList.ps1`, test Pester `tests/Test-UnderdomeAppLockerDenyList.Tests.ps1`; estendere `UnderdomeAppLockerPolicy.Tests.ps1`, `Set-UnderdomeAppLocker.Tests.ps1`, `Remove-UnderdomeAppLocker.Tests.ps1`, test di `Test-UnderdomeLockdown`, `AppLockerTestSupport.ps1` (valutazione semplificata con precedenza delle Deny per editore e nome binario).
- Skill `pilot-pc-checklist`: la aggiorna la sessione principale dopo il collaudo.

## 6. Criteri di accettazione

1. Il criterio generato contiene, nelle raccolte indicate, una `Deny` per editore Microsoft, prodotto `*` e nome binario per ogni voce di `DeniedMicrosoftBinaries`, solo per il gruppo dei clienti; l'elenco comprende almeno tutti i nomi di §5.1. [SC-03, SC-04]
2. La convalida rifiuta `Deny` con altro SID, altro editore, `BinaryName` vuoto o `*`, per percorso, o fuori elenco, e segnala le `Deny` mancanti. [SC-03]
3. Nella valutazione (semplificata sempre; `Test-AppLockerPolicy` dove disponibile) un file firmato Microsoft con nome binario vietato è negato al cliente anche dentro una cartella di libreria; gli altri casi del 073 restano uguali. [SC-05, SC-04]
4. `Test-UnderdomeAppLockerDenyList.ps1` è in sola lettura e segnala `OK`/`KO`/`ASSENTE` con codice d'uscita 1 su `KO`. [D-15]
5. Gruppo `UnderdomeMaintainers` creato e popolato solo con utenti locali amministratori, mai con il cliente; regole "tutto" per il gruppo in ogni raccolta; con `-Mode Enforce` e gruppo senza amministratori abilitati lo script si ferma prima di applicare. [SC-02, SC-01]
6. `-WhatIf` non modifica nulla; seconda esecuzione identica non scrive nulla; `Remove-` lascia il gruppo e ripristina il criterio. [NF-08, D-15]
7. `Test-UnderdomeLockdown` controlla gruppo, membri e che il cliente non ne faccia parte. [SC-01]
8. Guida §3 con procedura di recupero, prova in Audit e prove in Enforce. [D-15]

## 7. Casi di test

### 7.1 Automatici (Pester, Mock; nessun criterio, gruppo o utente reale)

| Criterio | Input | Atteso |
| --- | --- | --- |
| 1 | `New-UnderdomeAppLockerPolicyXml` con psd1 reale e SID fittizi | per ogni voce una `FilePublisherRule` `Deny` con i quattro campi attesi nella raccolta giusta; nessuna `Deny` per Administrators o manutentori; il psd1 contiene ogni nome di §5.1 (elenco atteso nel test). Tag `SC-03` |
| 2 | XML manomessi: `Deny` per `S-1-5-32-544`; editore `O=ALTRO`; `BinaryName='*'`; `FilePathRule` `Deny`; voce del psd1 senza regola | un problema per ciascuno. Tag `SC-03` |
| 3 | valutazione semplificata: `D:\Games\x\cmd.exe` firmato Microsoft `CMD.EXE`; `D:\Games\x\gioco.exe` non firmato; `D:\Games\x\System.Management.Automation.dll` firmata Microsoft; casi del 073 | `Denied`; `Allowed`; `Denied` (Dll); invariati. Con modulo AppLocker: `Test-AppLockerPolicy` su `C:\Windows\System32\curl.exe` e `esentutl.exe` → `Denied` (saltato altrove con motivo). Tag `SC-05` |
| 4 | Mock `Get-AppLockerFileInformation`: nome uguale; nome diverso (`pwsh.exe` → `PWSH.DLL`); file assente; Mock dei Mock di scrittura | `OK`, `KO` con valore letto e codice 1, `ASSENTE`; nessuna scrittura. Tag `D-15` |
| 5 | Mock gruppi/utenti: gruppo assente + `-MaintainerUserName gestore` (admin); utente non admin; utente = cliente; cliente già nel gruppo; Enforce con gruppo vuoto; Audit con gruppo vuoto | gruppo creato e membro aggiunto; errore ×3 senza modifiche; arresto prima di `Set-AppLockerPolicy`; solo avviso. Criterio con regole `*` per il SID dei manutentori in 5 raccolte. Tag `SC-02` |
| 6 | `-WhatIf`; seconda esecuzione con criterio uguale; `Remove-` | nessun Mock di scrittura; nessuna scrittura; `Remove-LocalGroup` mai chiamato. Tag `NF-08` |
| 7 | Mock: gruppo assente; senza amministratori; cliente membro; tutto corretto | `KO` ×3; `OK`. Tag `SC-01` |
| 8 | Revisione qa | guida §3 | presente |

Convenzioni (`LockdownConventions.Tests.ps1`) e PSScriptAnalyzer verdi sul nuovo script.

### 7.2 Collaudo sul PC pilota (guida §3; esiti in `docs/06-collaudo-pilota.md`)

1. `Test-UnderdomeAppLockerDenyList.ps1`: nessun `KO` (correggere il psd1 finché non è così).
2. `Set-UnderdomeAppLocker -Mode Audit -MaintainerUserName <gestore>`; prova del gestore non elevato (§5.5): nessun 8003 per lui nel rapporto.
3. In Audit, da cliente: copia di `cmd.exe` e di `curl.exe` in una cartella di libreria e avvio da "Apri file" di un launcher → evento 8003 con la regola Deny per editore.
4. Enforce: le stesse prove → 8004; giochi di NF-01 e launcher funzionanti (nessuna regola Deny colpisce componenti dei launcher: se l'Audit ne mostra, annotarli e rivedere la voce).
5. Account amministratore di prova non nel gruppo, non elevato → bloccato; membro → libero; procedura di recupero (b) provata una volta.

## 8. Vincoli e rischi

- **Nomi binari originali**: diversi dal nome del file in alcuni casi (per esempio `pwsh.exe`); per questo lo script di §5.3 e l'Audit. Una voce sbagliata non vieta nulla (fallisce aperta), ma la convalida non lo può sapere: il passo 1 del collaudo è obbligatorio prima di Enforce.
- **Falsi positivi**: un launcher che usa uno strumento vietato (per esempio `curl`, `tar`, `expand` negli aggiornatori) nella sessione del cliente si blocca; l'Audit lo mostra e si decide voce per voce.
- **Account del gestore**: con AppLocker in Enforce un amministratore fuori dal gruppo non elevato non avvia nulla; la procedura di recupero va provata prima di avere clienti.
- **M-5, rischio residuo (solo annotato)**: la regola per editore di Discord (Q127) consente qualunque codice firmato da Discord Inc. in qualunque cartella: Electron con `--inspect`/`ELECTRON_RUN_AS_NODE` (esecuzione di JavaScript arbitrario dentro un processo firmato) e `Update.exe` di Squirrel (avvio di pacchetti) restano possibili. Attenuato da: niente prompt né script per il cliente, profilo usa-e-getta; l'ambiente filtrato dell'agente (054/070) non passa `ELECTRON_RUN_AS_NODE` (verificare che non sia in `UserVariables`). Da rivalutare se il collaudo mostra un modo pratico di sfruttarlo.
- **Anticheat**: solo regole di Windows, nessun hook o driver nostro (AG-11).
- **PC di sviluppo**: Windows Home, niente modulo AppLocker; solo Pester con Mock. Edizione delle postazioni assunta Pro (decisione dell'utente del 073).
- Revisione **`security-reviewer`**: sì.

## 9. Fuori ambito

- Criteri della schermata di accesso, ripristino del lockdown, disinstallazione (080). WDAC. Cambiare la regola di Discord (M-5 solo annotato).

## 10. Domande aperte

Nessuna.

## 11. Stato

`testato` (2026-12-30, `qa-engineer`). Verifica qa: criteri 1–7 coperti dai test Pester esistenti (Mock, nessun criterio, gruppo o utente reale); i 7 casi con Test-AppLockerPolicy sono saltati sul PC di sviluppo (Windows 11 Home, modulo AppLocker assente): prima verifica reale con Test-UnderdomeAppLockerDenyList.ps1 sul pilota. Criterio 8 (guida §3, procedura di recupero) presente.

Prima: `implementato` (2026-12-30, `lockdown-engineer`; approvato il 2026-12-30, decisioni dell'utente sotto).

Nota di implementazione: `Invoke-Pester` su `scripts/lockdown` verde (339 passati, 7 saltati: i casi con `Test-AppLockerPolicy`, assente su Windows Home), PSScriptAnalyzer su `scripts/lockdown` senza rilievi. Scostamenti minori dal par. 5: (1) `DenyListSearchFolders` nel psd1 (dati, NF-09) con, oltre alle cartelle di §5.3, quelle di PowerShell 7, dotnet, Edge e Internet Explorer, altrimenti `pwsh`, `dotnet`, `msedge`, `iexplore` risulterebbero sempre `ASSENTE`; (2) campo facoltativo `FileName` nelle voci di `DeniedMicrosoftBinaries`, per trovare il file quando il nome binario originale corretto differisce dal nome su disco; (3) con `-WhatIf` e gruppo `UnderdomeMaintainers` non ancora creato, `Set-` si ferma dopo l'anteprima del gruppo (avviso) perché il criterio richiede il SID del gruppo; (4) la convalida rifiuta anche le `Deny` con eccezioni o con prodotto diverso da `*`; (5) aggiunte alle eccezioni per percorso anche i compilatori/host di `Microsoft.NET\Framework*\v4.0.30319` (RegAsm, RegSvcs, vbc, jsc, ilasm, AddInProcess*, AddInUtil, aspnet_compiler, Microsoft.Workflow.Compiler, dfsvc); (6) guida §2 e README: le righe di `UnderdomeMaintainers` in `Test-UnderdomeLockdown.ps1` sono KO/NON VERIFICATO finché non si esegue il §3.2.

## Decisioni dell'utente (2026-12-30)

- I-4 (prima di Enforce): regole Deny `FilePublisherCondition` (editore Microsoft, prodotto `*`, `BinaryName` = nome binario originale) per `UnderdomeClients` in Exe e dove serve Dll, elenco allineato a LOLBAS e alle regole di blocco consigliate da Microsoft (almeno i nomi elencati dalla revisione, oltre a quelli già vietati); convalida adattata.
- I-5: gruppo `UnderdomeMaintainers` creato dallo script, con dentro l'account del gestore, con regole "tutto"; procedura di recupero nella guida §3; prova in Audit prima di Enforce.
- M-5: solo annotato come rischio residuo (nessun codice).
- Correggere subito, in M6.

## Rilavoro dopo la revisione delle correzioni (decisione dell'utente, 2026-12-30)

- m1: controllare i membri di `UnderdomeMaintainers` (KO/errore per ogni membro che non sia un utente locale abilitato e amministratore, in particolare gruppi e SID di `ForbiddenRuleSids`) in `Get-UdlMaintainerPlan` con Enforce e in `Test-UnderdomeLockdown`.
- m2: aggiungere ai divieti per editore DNX.EXE, MSXSL.EXE, POWERSHELLCUSTOMHOST.EXE, IEEXEC.EXE, TTDINJECT.EXE, TTTRACER.EXE; nota su `pwsh.exe` (nome originale probabile PWSH.DLL, da correggere con `FileName` dopo la verifica sul pilota).
- Rimandati (decisione dell'utente): m5 (percorso completo di secedit), m7 (nota COM/DLL nel 073), m8 (npm audit fix sviluppo).
- m1, m2 implementati (2026-12-30, `lockdown-engineer`): `Get-UdlMaintainerMemberReport` in `UnderdomeLockdown.psm1` (errore in Enforce, avviso in Audit, riga `Membri ammessi in UnderdomeMaintainers` in `Test-UnderdomeLockdown`); sei voci nuove in `DeniedMicrosoftBinaries` e nota su `pwsh.exe` (psd1 e guida §3.1 punto 7).

- ricontrollo QA m1/m2/m4: verificato (2026-12-30, `qa-engineer`; CI locale `scripts/ci.ps1` verde).

**Stato finale: `chiuso` (2026-12-30).** M6 chiusa nello sviluppo: QA "verificato", revisione di sicurezza approvata (con riserve annotate). Collaudo sul PC pilota: `docs/guides/pilot-m6-lockdown.md`.
