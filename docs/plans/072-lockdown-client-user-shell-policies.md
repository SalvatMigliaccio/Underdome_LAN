# 072 – Lockdown: utente cliente, accesso automatico, shell di Winlogon, criteri per le scorciatoie, WebClient, browser

## 1. Obiettivo

Script PowerShell idempotenti, solo per il PC pilota, che preparano la postazione: utente cliente standard con accesso automatico, shell di Winlogon dell'utente al posto di Esplora risorse, criteri e registro che disattivano le scorciatoie di Windows, servizio WebClient disattivato, controllo dei browser installati; più uno script di verifica in sola lettura e uno di rimozione. Chiude la casella AG-06 di M4.

## 2. Requisiti

- Milestone **M6**, casella 1 (utente standard, shell personalizzata, criteri e registro per le scorciatoie) e voci "Shell di Winlogon" e "WebClient" dei rilievi rimandati; casella AG-06 di **M4** (Q68).
- **SC-01**, **SC-02**, **SC-12**, **AG-06**, **AG-13**, **AG-11**, **NF-08**, **NF-09**, **NF-10**, **D-04**, **D-11**, **D-15**.

## 3. Lato

**Postazione**: `scripts/lockdown/`, `scripts/station/` (pacchetto del segnaposto), `scripts/publish-station.ps1`; guida `docs/guides/pilot-m6-lockdown.md` §1, §2, §9.

## 4. Implementatore

**`lockdown-engineer`**. Dipende dal **069** §5.1 (`Underdome.SessionHost`). Il **073** dipende da questo piano (gruppo dei clienti, file di backup, modulo comune). Il collaudo del **071** richiede questo piano installato sul pilota.

## 5. Progettazione

### 5.1 File

| File | Contenuto |
| --- | --- |
| `scripts/lockdown/UnderdomeLockdown.psd1` | Tutti i dati (NF-09): nomi di utente e gruppo, testi (NF-10), percorso del segnaposto relativo a `InstallRoot`, voci di registro (§5.4) con `Req`, servizi, elenco dei browser, cartella di backup |
| `scripts/lockdown/UnderdomeLockdown.psm1` | Funzioni comuni (anche per il 073): controlli iniziali, backup, montaggio dell'hive del profilo predefinito, scrittura idempotente delle voci, segreto LSA. Modulo `.psm1`, quindi fuori dal test di convenzione dei `.ps1` (che resta valido per gli script) |
| `Set-UnderdomeLockdown.ps1` | Applica, idempotente, `SupportsShouldProcess` (ogni modifica con `ShouldProcess`) |
| `Test-UnderdomeLockdown.ps1` | Sola lettura: tabella OK/KO per voce con `Req`, codice di uscita 1 se un KO |
| `Remove-UnderdomeLockdown.ps1` | Ripristina dai backup |
| `tests/*.Tests.ps1` | Pester con Mock |

### 5.2 Controlli iniziali (tutti gli script tranne `Test-` in sola lettura)

PowerShell 7 elevato; `-ConfirmComputerName` obbligatorio e uguale a `$env:COMPUTERNAME`; servizio `Underdome.Agent` installato (il PC di sviluppo non lo ha) e `Agent:SessionMode = Wts` nella configurazione installata. Se uno manca: errore prima di qualunque modifica. Mai eseguito sul PC di sviluppo (regola 6).

### 5.3 Passi di `Set-UnderdomeLockdown.ps1`

Ogni passo legge lo stato attuale e cambia solo ciò che è diverso. Prima di cambiare un valore la prima volta salva quello precedente (o "assente") in `%ProgramData%\Underdome\Lockdown\backup.json` (cartella creata con le regole del 055: proprietario Administrators, DACL protetta SYSTEM + Administrators; nessun segreto nel file).

1. **Gruppo e utente** (SC-01): gruppo locale `UnderdomeClients` (nome nel psd1); utente `-ClientUserName` (predefinito nel psd1) creato se manca con password casuale di 32 caratteri (`RandomNumberGenerator`, `SecureString`, mai scritta in output, log, trascrizione o file), `PasswordNeverExpires`, `UserMayNotChangePassword`; membro di `Users` e `UnderdomeClients`. Se l'utente è in `Administrators` lo script si ferma con errore (non lo toglie da solo). Utente già esistente: password invariata salvo `-RotateClientPassword`; senza password nota l'accesso automatico non si configura e lo script lo dice.
2. **Accesso automatico** (Q120 = A): password nel segreto LSA `DefaultPassword` con `LsaOpenPolicy`/`LsaStorePrivateData` (C# in `Add-Type` dentro il modulo, solo in questo passo); `Winlogon` `AutoAdminLogon=1`, `DefaultUserName`, `DefaultDomainName` = nome del computer, `ForceAutoLogon=1` (nuovo accesso dopo il logout della pulizia, 071); valore in chiaro `DefaultPassword` eliminato se presente; `AutoLogonCount` eliminato.
3. **Shell dell'utente** (AG-06, Q112 = A): criterio "Interfaccia utente personalizzata" `Software\Microsoft\Windows\CurrentVersion\Policies\System\Shell` = `<InstallRoot>\SessionHost\Underdome.SessionHost.exe` nell'hive del profilo predefinito (Q121 = A); verifica che il segnaposto esista.
4. **Criteri e registro** (§5.4).
5. **Tasti Windows** (Q122 = A): `HKLM\SYSTEM\CurrentControlSet\Control\Keyboard Layout\Scancode Map` che annulla `LWin` (`E05B`) e `RWin` (`E05C`); serve un riavvio.
6. **WebClient**: servizio `WebClient` `Disabled` e fermato (rilievo rimandato).
7. **Browser** (SC-12, Q124 = A): cerca nell'elenco del psd1 (chiavi `App Paths` e `Uninstall`, percorsi noti: Chrome, Firefox, Opera, Brave, Vivaldi, Internet Explorer, Edge): ogni browser trovato è un avviso; Edge è ammesso solo come "bloccato da AppLocker" (lo controlla `Test-` dopo il 073); nessuna disinstallazione automatica.
8. **Profilo esistente del cliente**: se esiste, lo script lo segnala; si elimina alla prima pulizia (071, riavvio → Avvio → Pulizia).

Messaggio finale: riavvio necessario.

### 5.4 Voci di criteri e registro (valori di partenza da verificare sul pilota)

Nel psd1, ognuna con `Scope` (`Machine` | `DefaultUser`), percorso, nome, tipo, valore, `Req`. `DefaultUser` = `C:\Users\Default\NTUSER.DAT` montato con `reg.exe load HKU\UnderdomeDefault …` e smontato in `finally` (Q121 = A): vale per ogni profilo creato dopo, cioè per ogni sessione del cliente (071).

| Funzione | Voci | Req |
| --- | --- | --- |
| Ctrl+Alt+Canc | `DefaultUser` `…\Policies\System`: `DisableTaskMgr=1`, `DisableLockWorkstation=1`, `DisableChangePassword=1`; `…\Policies\Explorer`: `NoLogoff=1`, `NoClose=1`; `Machine` `…\Policies\System`: `HideFastUserSwitching=0` (Q123 = A) | AG-13 |
| Strumenti | `DefaultUser`: `…\Policies\System\DisableRegistryTools=1`, `Software\Policies\Microsoft\Windows\System\DisableCMD=1`, `…\Policies\Explorer\NoControlPanel=1` (anche Impostazioni), `NoRun=1`, `NoWinKeys=1` | AG-13, SC-03 |
| Accessibilità | `DefaultUser` `Control Panel\Accessibility\StickyKeys\Flags=506`, `ToggleKeys\Flags=58`, `Keyboard Response\Flags=122` (scorciatoie disattivate) | AG-13 |
| Game Bar e tasto Xbox | `Machine` `Software\Policies\Microsoft\Windows\GameDVR\AllowGameDVR=0`; `DefaultUser` `Software\Microsoft\GameBar\UseNexusForGameBarEnabled=0`, `System\GameConfigStore\GameDVR_Enabled=0` | AG-13, SC-12 |
| Contenuti web di Windows | `Machine` widget (`Software\Policies\Microsoft\Dsh\AllowNewsAndInterests=0`), `CloudContent\DisableWindowsConsumerFeatures=1`, OneDrive (`Software\Policies\Microsoft\Windows\OneDrive\DisableFileSyncNGSC=1`); `DefaultUser` Copilot (`Software\Policies\Microsoft\Windows\WindowsCopilot\TurnOffWindowsCopilot=1`), voce `OneDriveSetup` tolta da `…\CurrentVersion\Run` | SC-12 |
| Primo accesso rapido | `Machine` `…\Policies\System\EnableFirstLogonAnimation=0`, `Software\Policies\Microsoft\Windows\OOBE\DisablePrivacyExperience=1` | AG-05 |

Dopo la scrittura nell'hive predefinito lo script verifica che le chiavi `Policies` siano in sola lettura per `Users` (lettura dell'ACL); se no, la ripristina (SC-01).

### 5.5 Pacchetto del segnaposto (`scripts/publish-station.ps1`, `scripts/station/`)

`publish-station.ps1` pubblica `Underdome.SessionHost` in `artifacts/station/SessionHost\` come la shell. `UnderdomeStation.psd1`: componente `SessionHost`, `SessionHostExecutable`. `Install-` lo copia con la stessa ACL della shell (Users RX) e lo richiede nel pacchetto; `Uninstall-` lo rimuove. Test del 046 aggiornati.

### 5.6 Rimozione e verifica

- `Remove-UnderdomeLockdown.ps1 -ConfirmComputerName …`: per ogni voce del backup ripristina il valore precedente o elimina quella creata; `AutoAdminLogon=0`, segreto LSA cancellato (`LsaStorePrivateData` con valore nullo), voci dell'hive predefinito ripristinate, `Scancode Map` ripristinata, WebClient al tipo d'avvio precedente. Utente e gruppo restano; con `-RemoveClientUser` si eliminano anche utente e profilo (`Win32_UserProfile`). Riavvio richiesto.
- `Test-UnderdomeLockdown.ps1`: controlla ogni voce del psd1, utente (esiste, non amministratore, nel gruppo), accesso automatico (senza leggere il segreto: solo presenza), segnaposto, WebClient, browser; tabella con `Req`.
- **Accesso dell'amministratore** dopo il lockdown (Q123 = A): Ctrl+Alt+Canc → "Cambia utente" resta disponibile; la sessione del cliente resta aperta e l'agente non vede la sessione del cliente (040).
- `scripts/lockdown/README.md`: file, ordine, rollback.

### 5.7 Guida

`docs/guides/pilot-m6-lockdown.md` §1 (ordine: installazione 046 → `Set-UnderdomeLockdown -WhatIf` → senza `-WhatIf` → riavvio → `Test-UnderdomeLockdown` → 073 in Audit → collaudi → 073 in Enforce), §2 (passi di §7.2), §9 (rimozione). Crea il file con lo scheletro del 069 §5.6 se non esiste.

## 6. Criteri di accettazione

1. Ogni script `.ps1` rispetta le convenzioni (`SupportsShouldProcess`, `#Requires -Version 7`, `Set-StrictMode -Version Latest`) e con `-WhatIf` non modifica nulla. [D-15]
2. Senza amministratore, con `-ConfirmComputerName` sbagliato, senza servizio dell'agente o con `SessionMode` diverso da `Wts`: errore prima di qualunque modifica. [D-15]
3. Una seconda esecuzione senza cambiamenti non scrive nulla. [NF-08]
4. Utente cliente standard nel gruppo `UnderdomeClients`; se è amministratore lo script si ferma. [SC-01, D-04]
5. La password del cliente non compare mai in output, log, file o parametri di comandi esterni; sta solo nel segreto LSA. [SC-01, regola 5 di CLAUDE.md] (Q120)
6. Accesso automatico configurato con `ForceAutoLogon`; nessuna password in chiaro nel registro. [AG-05]
7. Shell dell'utente cliente = segnaposto, tramite l'hive del profilo predefinito; nessuna modifica all'`HKCU` di chi esegue lo script. [AG-06] (Q112, Q121)
8. Tutte le voci di §5.4 presenti nel psd1 con `Req`, scritte nell'ambito giusto; `Scancode Map` per i tasti Windows. [AG-13] (Q122, Q123)
9. WebClient disattivato e fermo. [SC-12, rilievo rimandato]
10. I browser trovati sono segnalati da `Set-` e `Test-`. [SC-12] (Q124)
11. `Remove-` riporta ogni valore a quello salvato nel backup; utente rimosso solo con `-RemoveClientUser`. [NF-08]
12. Il pacchetto e l'installazione comprendono `SessionHost`. [NF-08]
13. Sul pilota: nessun `explorer.exe` nella sessione del cliente, niente desktop, barra o Start; le scorciatoie di AG-13 non portano a nulla. [AG-06, AG-13]

## 7. Casi di test

### 7.1 Automatici (Pester, tutto con Mock; nessun registro, utente, servizio o LSA reale; file solo in `TestDrive`)

| Criterio | Input | Atteso |
| --- | --- | --- |
| 1 | `LockdownConventions.Tests.ps1` (esistente) sui nuovi `.ps1`; `Set-` con `-WhatIf` e Mock | convenzioni verdi; nessun Mock di scrittura chiamato. Trait/Tag `D-15` |
| 2 | Mock: non amministratore; nome del computer diverso; servizio assente; `SessionMode=CurrentUser` | eccezione, zero chiamate a `Set-ItemProperty`, `New-LocalUser`, `Set-Service`, `reg.exe`. Tag `D-15` |
| 3 | Mock di lettura che restituiscono già i valori attesi | nessuna scrittura, nessun backup nuovo. Tag `NF-08` |
| 4 | utente assente; utente presente in `Administrators` | creato con le opzioni e i gruppi giusti; errore senza modifiche al gruppo. Tag `SC-01` |
| 5 | AST di tutti gli script e del modulo | la variabile della password non compare in `Write-*`, `Out-*`, `Set-Content`, `Add-Content`, `ConvertTo-Json`, `Start-Transcript`, né come argomento di `& reg.exe`/`net.exe`; `Set-LsaDefaultPassword` chiamato una volta con una `SecureString`. Tag `SC-01` |
| 6 | Mock del registro | `AutoAdminLogon=1`, `ForceAutoLogon=1`, `DefaultPassword` eliminato. Tag `AG-05` |
| 7 | Mock di `reg.exe load/unload`; AST | voce `Shell` scritta sotto `HKU\UnderdomeDefault`; `unload` chiamato anche se una scrittura fallisce; nessun letterale `HKCU:` negli script. Tag `AG-06` |
| 8 | psd1 | ogni voce di §5.4 presente, `Req` non vuoto e nel formato `XX-NN`, tipo valido; `Scancode Map` binaria attesa. Tag `AG-13` |
| 9 | Mock di `Get-Service`/`Set-Service`/`Stop-Service` | `WebClient` `Disabled` e fermato. Tag `SC-12` |
| 10 | Mock di chiavi `App Paths`/`Uninstall` con Chrome | avviso con il nome; `Test-` KO. Tag `SC-12` |
| 11 | backup finto con valori precedenti e voci "assenti" | ripristino o eliminazione voce per voce; segreto LSA cancellato; `Remove-LocalUser` solo con `-RemoveClientUser`. Tag `NF-08` |
| 12 | test del 046 aggiornati | `SessionHost` richiesto, copiato con ACL Users RX, rimosso alla disinstallazione. Tag `NF-08` |

### 7.2 Collaudo sul PC pilota (con l'utente; guida §2)

1. `Set-UnderdomeLockdown.ps1 -ConfirmComputerName <nome> -WhatIf`, poi senza; riavvio; `Test-UnderdomeLockdown.ps1` tutto OK (salvo i browser da trattare).
2. Avvio: il cliente entra da solo, schermo nero breve, poi la schermata di blocco della shell; da amministratore ("Cambia utente"): nella sessione del cliente `Underdome.SessionHost.exe`, una `Underdome.Shell.exe`, nessun `explorer.exe` (AG-06).
3. Prove di fuga (voce 10 di `docs/06`): Win, Win+R, Win+L, Win+G, tasto Xbox del controller, Ctrl+Shift+Esc, Alt+Tab, Maiusc ×5, Ctrl+Alt+Canc (solo "Cambia utente" e annulla; niente Blocca, Disconnetti, Gestione attività, Cambia password, Arresta) → nessuna porta a desktop, prompt o Impostazioni (AG-13).
4. `Get-Service WebClient` → `Disabled`, `Stopped`.
5. Fine sessione (con il 071): logout e nuovo accesso automatico senza intervento.
6. Fortnite, LoL, Warzone, Rocket League partono dalla home con il lockdown attivo (NF-01, AG-11).
7. `Remove-UnderdomeLockdown.ps1` → riavvio → accesso normale con Esplora risorse; poi riapplicare.

AG-06 si spunta in M4 quando i passi 2 e 3 sono riusciti.

## 8. Vincoli e rischi

- **PC di sviluppo**: controlli iniziali, test solo con Mock, nessun `HKCU:` negli script. Esecuzione solo sul pilota, dall'utente.
- **Hive del profilo predefinito**: vale anche per account creati dopo (per esempio un nuovo amministratore riceverebbe il segnaposto come shell); da annotare nella guida, `Remove-` lo ripristina.
- **Segreto LSA**: chi è amministratore può leggerlo (come con Autologon di Sysinternals): accettato, il cliente non lo è.
- **`ForceAutoLogon`** impedisce di arrivare alla schermata di accesso con il logout; l'amministratore usa "Cambia utente" (Q123).
- **Criteri di Esplora risorse senza Esplora risorse**: alcuni (`NoWinKeys`, `NoRun`) non hanno effetto con il segnaposto; restano come seconda linea. `NoClose`, `NoLogoff`, `DisableCMD` da verificare sul pilota.
- **Anticheat**: solo criteri, registro e servizi (AG-13); `Scancode Map` è una mappatura del driver di tastiera di Windows, non un hook.
- **Edizione di Windows**: criteri via registro validi anche su Home; annotare l'edizione (serve al 073).
- Revisione **`security-reviewer`**: sì.

## 9. Fuori ambito

- AppLocker (073); profilo usa-e-getta e pulizia (071); whitelist DNS (SC-11, D-16); ripristino al riavvio (SC-08); installer di Fase 2 (NF-08 completo).

## 10. Domande aperte

| # | Domanda | Proposta consigliata | Alternative |
| --- | --- | --- | --- |
| Q120 | **Password dell'utente cliente per l'accesso automatico.** | **(A) Casuale, generata dallo script, mai mostrata**, conservata solo nel segreto LSA di Windows (come Autologon di Sysinternals); nessuno la conosce né serve conoscerla. | **(B) Password vuota**: più semplice; Windows blocca già gli accessi di rete con password vuota, ma chiunque alla console può entrare come cliente da "Cambia utente". **(C) Autologon di Sysinternals** al posto del codice nello script: strumento esterno da scaricare sul pilota. |
| Q121 | **Dove si scrivono i criteri per l'utente cliente, visto che il suo profilo si ricrea a ogni sessione?** | **(A) Nell'hive del profilo predefinito di Windows** (`C:\Users\Default\NTUSER.DAT`), da cui nasce ogni nuovo profilo; criteri di macchina in `HKLM`. Nessuno strumento esterno, funziona anche su Home. | **(B) Criteri locali per utente con LGPO.exe** (Microsoft): riapplicati a ogni accesso, ma strumento esterno e solo su Pro o superiore. **(C) L'agente li scrive all'accesso**: arriverebbe dopo Winlogon, quindi troppo tardi per la shell. |
| Q122 | **Tasti Windows (AG-13).** | **(A) Disattivati per tutta la macchina con `Scancode Map`** nel registro (anche per l'amministratore alla console; riavvio richiesto; `Remove-` li riattiva). | **(B) Solo criteri**: senza Esplora risorse il tasto Windows da solo non apre nulla, ma alcune combinazioni dipendono da altri componenti e vanno chiuse una per una. |
| Q123 | **Come entra l'amministratore sulla postazione dopo il lockdown?** | **(A) Ctrl+Alt+Canc → "Cambia utente" resta attivo**: il cliente vede la schermata di accesso ma non conosce password; la sua sessione resta aperta. | **(B) "Cambia utente" nascosto**: l'amministratore entra solo togliendo l'accesso automatico da remoto o con l'avvio in modalità provvisoria; più chiuso, molto più scomodo. |
| Q124 | **Browser e Microsoft Edge (SC-12).** | **(A) Lo script segnala i browser installati**, Edge resta installato (in Italia si potrebbe disinstallare, ma WebView2 è un componente separato) ed è bloccato per il cliente da AppLocker (073); gli altri browser si disinstallano a mano. | **(B) Disinstallare Edge** con lo script, oltre al blocco: meno superficie, ma gli aggiornamenti di Windows possono reinstallarlo. **(C) Solo il blocco AppLocker**, senza controllo. |

## 11. Stato

`testato` (2026-12-30, `qa-engineer`). Verifica qa: criteri 1–12 coperti dai test Pester con Mock (nessuno script eseguito fuori dai Mock); criterio 13 da collaudare sul PC pilota (skill `pilot-pc-checklist`, M6 – lockdown). Aggiunto da qa: test Pester su `publish-station.ps1` (segnaposto `SessionHost` pubblicato e ripulito dai file locali).

Prima: `implementato` (2026-12-30, `lockdown-engineer`). Approvato il 2026-12-30 dall'utente; risposte nella sezione "Decisioni dell'utente" qui sotto.

Nota d'implementazione:

- **File.** `scripts/lockdown/UnderdomeLockdown.psd1` (dati e testi, NF-09/NF-10), `UnderdomeLockdown.psm1` (funzioni comuni con prefisso `Udl`, più `Set-/Clear-/Test-LsaDefaultPassword`; le funzioni che cambiano lo stato ricevono il `$PSCmdlet` dello script e chiamano il suo `ShouldProcess`, così `-WhatIf`/`-Confirm` valgono anche nel modulo), `Set-`, `Test-`, `Remove-UnderdomeLockdown.ps1`, test in `scripts/lockdown/tests/` (`LockdownTestSupport.ps1` con registro finto in memoria e Mock che falliscono sulle primitive vere). `scripts/station`: componente `SessionHost` nel psd1, richiesto nel pacchetto, copiato e rimosso; `scripts/publish-station.ps1` pubblica `src/Underdome.SessionHost` in `SessionHost\`. README di `scripts/lockdown` e `scripts/station`, guida §1, §2, §9 (parte 072), skill `pilot-pc-checklist` (sezione M6).
- **Scostamenti e scelte non scritte nel piano.** (1) `Test-` controlla anche amministratore, servizio dell'agente e `SessionMode` (non `-ConfirmComputerName`): serve l'amministratore per montare l'hive e per il segreto LSA, e così non gira sul PC di sviluppo. (2) Edge e Internet Explorer (su Windows 11 `iexplore.exe` esiste sempre) sono `AVVISO` in `Test-`, non `KO`, finché il 073 non controlla il blocco AppLocker; gli altri browser sono `KO`. (3) `Remove-`, dopo un ripristino riuscito, rinomina il backup in `backup-<data UTC>.json`, così un nuovo `Set-` riparte dallo stato ripristinato. (4) `AutoAdminLogon` non si ripristina dal backup ma si imposta a `0` (par. 5.6). (5) ACL delle chiavi dei criteri: oltre a SYSTEM, Administrators e Users, sola lettura anche per RESTRICTED e ALL APPLICATION PACKAGES (come le ACL predefinite di Windows); verifica: protetta, proprietario SYSTEM/Administrators, nessun diritto di scrittura per altri SID. (6) Descrizioni di utente e gruppo ridotte a 48 caratteri (limite di Windows, emerso dai metadati dei cmdlet nei test). (7) Se si rifiuta (`-Confirm`) la scrittura del segreto LSA, Winlogon non viene toccato. (8) Il valore in chiaro `DefaultPassword` preesistente viene eliminato e nel backup resta solo "esisteva"; `Remove-` non lo ripristina e lo dice. (9) Senza backup `Remove-` si ferma; i passi manuali sono nel README ("Rollback senza backup").
- **Sul pilota la prima esecuzione richiede `-RotateClientPassword`**: l'utente cliente esiste già (lo richiede `Install-UnderdomeStation.ps1`) e la sua password non è nota allo script.
- **DA VERIFICARE SUL PC PILOTA** (in skill `pilot-pc-checklist`, M6): accesso automatico con la sola password nel segreto LSA; presenza del segreto letta con `LsaOpenSecret`; `reg load/unload` dell'hive predefinito; criterio della shell rispettato da Winlogon; ACL dei criteri nel profilo del cliente creato dal predefinito; effetto di `DisableCMD`, `NoClose`, `NoLogoff` senza Esplora risorse; ricollegamento della sessione del cliente dopo `logoff` dell'amministratore; browser installati per utente non visibili.
- **Verifica locale**: PSScriptAnalyzer come in `scripts/test.ps1` senza risultati; Pester con `scripts/PesterConfiguration.psd1`: 387 passati, 0 falliti (lockdown 123, station 121 con i 6 nuovi test del 046). Nessuno script eseguito fuori dai Mock.

## Decisioni dell'utente (2026-12-30)

Q120 = A (password casuale nel segreto LSA), Q121 = A (hive del profilo predefinito più HKLM), Q122 = A (`Scancode Map` per tutta la macchina), Q123 = A ("Cambia utente" attivo), Q124 = A (segnalazione dei browser, Edge bloccato da AppLocker).

**Stato finale: `chiuso` (2026-12-30).** M6 chiusa nello sviluppo: QA "verificato", revisione di sicurezza approvata (con riserve annotate). Collaudo sul PC pilota: `docs/guides/pilot-m6-lockdown.md`.
