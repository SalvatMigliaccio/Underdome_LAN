# scripts/lockdown — CLIENT (postazione), solo PC pilota

Script PowerShell 7 per utente cliente standard, accesso automatico, shell personalizzata, criteri e registro per le scorciatoie, AppLocker/WDAC, pulizia profili e launcher (SC-01..10, AG-06, AG-13).

**Non eseguire mai sul PC di sviluppo.** Ogni script usa `SupportsShouldProcess`/`-WhatIf` e ha test Pester; si esegue solo sul PC pilota, dall'utente o con la sua conferma esplicita (D-15).

## File (piano 072)

| File | Cosa fa |
| --- | --- |
| `UnderdomeLockdown.psd1` | Tutti i dati e i testi (NF-09, NF-10): nome dell'utente e del gruppo, servizio dell'agente, percorso del segnaposto relativo a `-InstallRoot`, voci di registro con `Scope` (`Machine` o `DefaultUser`) e `Req`, Scancode Map, chiavi dei criteri da proteggere, servizi, browser, cartella del backup, messaggi |
| `UnderdomeLockdown.psm1` | Funzioni comuni (riusate dal piano 073): controlli iniziali, backup, montaggio dell'hive del profilo predefinito, scrittura idempotente delle voci, ACL delle chiavi dei criteri, password casuale e segreto LSA. Importarlo non esegue nulla |
| `Set-UnderdomeLockdown.ps1` | Applica il lockdown, idempotente: gruppo `UnderdomeClients` e utente cliente standard, accesso automatico (password casuale nel segreto LSA, `ForceAutoLogon`), shell del cliente = `Underdome.SessionHost.exe` (criterio nell'hive del profilo predefinito), criteri e registro per le scorciatoie, Scancode Map per i tasti Windows, WebClient disattivato, avvisi per i browser e per un profilo del cliente già esistente |
| `Test-UnderdomeLockdown.ps1` | Verifica in sola lettura: tabella `Voce`, `Esito` (OK, KO, AVVISO, INFO, NON VERIFICATO), `Req`, `Dettaglio`; codice di uscita 1 se c'è almeno un KO |
| `Remove-UnderdomeLockdown.ps1` | Ripristina dal backup ogni valore, ACL e tipo d'avvio; `AutoAdminLogon = 0`, segreto LSA cancellato; con `-RemoveClientUser` elimina anche profilo e utente |
| `tests/` | Test Pester: tutto simulato con Mock, file solo in `TestDrive` |

## File (piano 073, AppLocker)

| File | Cosa fa |
| --- | --- |
| `UnderdomeAppLocker.psd1` | Dati e testi (NF-09, NF-10): cartelle scrivibili sotto Windows escluse, strumenti di Windows vietati (browser compresi), cartelle consentite di Program Files (Q126 = A: runtime .NET solo DLL, WebView2, launcher, anticheat), librerie dei giochi (`LibraryFolders`, SC-05), editori consentiti (Discord, Q127 = A), pacchetti Appx consentiti (vuoto), edizioni non supportate (`Core*`), registri ed eventi del rapporto. Valori DA VERIFICARE SUL PC PILOTA con l'Audit |
| `UnderdomeLockdown.psm1` (sezione AppLocker) | `New-UnderdomeAppLockerPolicyXml` (funzione pura: dati + SID del gruppo → XML), convalida del criterio, controllo dei percorsi del cliente, confronto canonico tra criteri, backup e ripristino, lettura e raggruppamento degli eventi. Le sole funzioni che toccano il sistema sono i wrapper `Get-/Set-UdlLocalAppLockerPolicy`, `Invoke-UdlScExe` (solo `config <servizio> start= <tipo>`), `Write-UdlLockdownFile` e `Get-UdlAppLockerEvent` (sola lettura) |
| `Set-UnderdomeAppLocker.ps1 -Mode Audit\|Enforce` | Si ferma su Windows Home; genera e convalida il criterio; se diverso da quello locale salva il precedente (e il tipo d'avvio di AppIDSvc) in `applocker-backup.json` la prima volta, scrive `applocker-policy.xml` e lo applica con `Set-AppLockerPolicy -XmlPolicy` senza `-Merge`; AppIDSvc automatico (`sc.exe config`) e avviato |
| `Get-UnderdomeAppLockerReport.ps1 -Since <data> -OutputPath <cartella>` | Legge i registri `Microsoft-Windows-AppLocker/*` (8003/8004, 8006/8007, 8021/8022) e scrive un CSV raggruppato per raccolta, evento, percorso, editore e utente, con conteggi e suggerimento. Non modifica nulla |
| `Remove-UnderdomeAppLocker.ps1` | Ripristina il criterio salvato (raccolte assenti → `NotConfigured`), o un criterio vuoto senza backup; AppIDSvc al tipo d'avvio salvato; archivia il backup |

Il criterio restringe solo il gruppo `UnderdomeClients` (SID letto sul momento); Administrators può eseguire tutto in ogni raccolta; nessuna regola per Everyone, Users, Authenticated Users, Interactive (SC-03). Il cliente: `%WINDIR%` senza cartelle scrivibili e strumenti vietati, shell e segnaposto, WebView2, launcher, anticheat, librerie, Discord per firma; niente profilo, `%TEMP%`, `ProgramData`, script, MSI, pacchetti Appx non elencati. Vale anche per le DLL.

## Controlli prima di qualunque modifica

`Set-` e `Remove-`: PowerShell 7 come amministratore; `-ConfirmComputerName` obbligatorio e uguale al nome del computer; servizio `Underdome.Agent` installato; `Agent:SessionMode = Wts` in `<InstallRoot>\Agent\appsettings.json` (o in `appsettings.Local.json`, che prevale); hive `HKU\UnderdomeDefault` non già montato. `Set-` controlla anche che l'utente cliente, se esiste, non sia in Administrators e che il segnaposto `<InstallRoot>\SessionHost\Underdome.SessionHost.exe` esista. `Test-` chiede gli stessi controlli tranne `-ConfirmComputerName` (non modifica nulla). Se un controllo fallisce lo script si ferma senza toccare nulla.

## Ordine di esecuzione (sul PC pilota)

1. Installazione di agente, shell e segnaposto con `scripts/station` (piano 046; il pacchetto di `scripts/publish-station.ps1` contiene `SessionHost\`), registrazione con `enroll`, servizio avviato.
2. `Set-UnderdomeLockdown.ps1 -ConfirmComputerName <nome> -RotateClientPassword -WhatIf`: controlla l'elenco delle modifiche. `-RotateClientPassword` serve se l'utente cliente esiste già (creato a mano in Fase 0): lo script non conosce la sua password e ne genera una nuova, che nessuno vedrà. Se l'utente non esiste, lo crea lo script.
3. Lo stesso comando senza `-WhatIf` (chiede conferma per ogni passo: "Sì a tutti" per procedere).
4. Riavvio.
5. `Test-UnderdomeLockdown.ps1 | Format-Table -AutoSize -Wrap`: tutto OK, salvo i browser da trattare (AVVISO per Edge e Internet Explorer fino al piano 073).
6. Piano 073 (AppLocker): `Set-UnderdomeAppLocker.ps1 -ConfirmComputerName <nome> -Mode Audit -WhatIf`, poi senza `-WhatIf`; sessioni di prova per ogni voce del catalogo, launcher e Discord; `Get-UnderdomeAppLockerReport.ps1 -Since <ora dell'Audit> -OutputPath <cartella>`; correzioni di `UnderdomeAppLocker.psd1` e di nuovo `-Mode Audit` finché il rapporto è pulito.
7. Collaudi di 069–072, poi `Set-UnderdomeAppLocker.ps1 -ConfirmComputerName <nome> -Mode Enforce`, riavvio, prove della guida (paragrafo 3.6).

`Set-UnderdomeAppLocker.ps1` richiede gli stessi controlli di `Set-UnderdomeLockdown.ps1` (tranne il segnaposto e l'utente) più: edizione Pro, Enterprise o Education (su Home, `EditionID` `Core*`, si ferma), modulo AppLocker disponibile, servizio AppIDSvc presente, gruppo `UnderdomeClients` esistente (cioè il 072 già applicato). `Get-UnderdomeAppLockerReport.ps1` richiede amministratore, servizio dell'agente e `SessionMode = Wts`, non `-ConfirmComputerName`.

Le esecuzioni successive di `Set-` senza cambiamenti non scrivono nulla (NF-08), anche per AppLocker (confronto canonico del criterio locale con quello generato). Guida passo per passo: [`docs/guides/pilot-m6-lockdown.md`](../../docs/guides/pilot-m6-lockdown.md), paragrafi 1, 2, 3 e 9.

## Backup

`%ProgramData%\Underdome\Lockdown\backup.json`, cartella creata con proprietario Administrators e solo SYSTEM e Administrators in controllo completo (come il piano 055). Per ogni voce cambiata contiene il valore precedente o "assente", salvato la prima volta, prima della modifica; le ACL precedenti delle chiavi dei criteri; il tipo d'avvio precedente di WebClient. Nessun segreto: del valore in chiaro `DefaultPassword` di Winlogon si salva solo che esisteva.

Attenzione: `Uninstall-UnderdomeStation.ps1 -RemoveData` cancella `%ProgramData%\Underdome`, backup compreso. Annullare prima il lockdown.

## Rollback

Ordine: prima AppLocker (073), poi il lockdown (072), poi eventualmente l'agente.

### AppLocker (piano 073)

1. `Remove-UnderdomeAppLocker.ps1 -ConfirmComputerName <nome> -WhatIf`, poi senza `-WhatIf`. Non serve un riavvio (DA VERIFICARE SUL PC PILOTA).
2. Verifica: `Get-AppLockerPolicy -Effective -Xml` senza regole di Underdome, `Get-Service AppIDSvc` col tipo d'avvio di prima.

Backup in `%ProgramData%\Underdome\Lockdown\applocker-backup.json` (criterio locale prima del 073 e tipo d'avvio di AppIDSvc; salvato solo la prima volta, quindi Audit → Enforce non lo sovrascrive); dopo il ripristino diventa `applocker-backup-<data UTC>.json`. Senza backup `Remove-` applica un criterio vuoto e lascia AppIDSvc com'è (a mano: `sc.exe config AppIDSvc start= demand`).

### Lockdown (piano 072)

1. `Remove-UnderdomeLockdown.ps1 -ConfirmComputerName <nome> -WhatIf`, poi senza `-WhatIf`.
2. Riavvio: accesso normale di Windows con Esplora risorse.
3. Facoltativo: per eliminare anche profilo e utente del cliente aggiungi `-RemoveClientUser` al passo 1. Se il profilo è in uso (sessione del cliente aperta) lo script non elimina nulla e lo dice; dopo il riavvio, da amministratore: `Get-CimInstance Win32_UserProfile | Where-Object LocalPath -like '*\Cliente' | Remove-CimInstance` e `Remove-LocalUser Cliente`.

Il backup, dopo un ripristino riuscito, viene rinominato in `backup-<data UTC>.json`: un nuovo `Set-` riparte dallo stato ripristinato. Utente e gruppo `UnderdomeClients` restano, salvo `-RemoveClientUser` (solo l'utente). Prima di disinstallare l'agente (`Uninstall-UnderdomeStation.ps1`) eseguire `Remove-UnderdomeLockdown.ps1`, che richiede il servizio dell'agente installato.

### Rollback senza backup

Se il backup manca (per esempio dopo `-RemoveData`), da PowerShell 7 amministratore:

```powershell
# Accesso automatico
Set-ItemProperty 'HKLM:\SOFTWARE\Microsoft\Windows NT\CurrentVersion\Winlogon' -Name AutoAdminLogon -Value '0'
Remove-ItemProperty 'HKLM:\SOFTWARE\Microsoft\Windows NT\CurrentVersion\Winlogon' -Name ForceAutoLogon -ErrorAction SilentlyContinue
Import-Module .\UnderdomeLockdown.psm1; Clear-LsaDefaultPassword
# Tasti Windows
Remove-ItemProperty 'HKLM:\SYSTEM\CurrentControlSet\Control\Keyboard Layout' -Name 'Scancode Map'
# Shell e criteri nel profilo predefinito
$default = [Environment]::ExpandEnvironmentVariables((Get-ItemProperty 'HKLM:\SOFTWARE\Microsoft\Windows NT\CurrentVersion\ProfileList').Default)
reg.exe load HKU\UnderdomeDefault "$default\NTUSER.DAT"
reg.exe delete "HKU\UnderdomeDefault\Software\Microsoft\Windows\CurrentVersion\Policies\System" /v Shell /f
reg.exe unload HKU\UnderdomeDefault
# WebClient (tipo d'avvio predefinito di Windows)
Set-Service WebClient -StartupType Manual
```

Le altre voci di `UnderdomeLockdown.psd1` (criteri di Ctrl+Alt+Canc, Game Bar, widget, OneDrive, Copilot) restano: non impediscono l'uso normale e si tolgono a mano se serve.

## Test

I test Pester stanno in `scripts/lockdown/tests/` (Pester ≥ 6.0). Si lanciano con tutto il resto da `./scripts/test.ps1`, oppure da soli dalla radice del repository:

```powershell
Invoke-Pester scripts/lockdown -Output Detailed
# oppure con la configurazione del repository (scripts/tests + scripts/lockdown + scripts/station, risultati in TestResults/pester.xml):
Invoke-Pester -Configuration (New-PesterConfiguration -Hashtable (Import-PowerShellDataFile scripts/PesterConfiguration.psd1))
```

Test del piano 073: `AppLockerTestSupport.ps1` (estende il supporto del 072: criterio locale, AppIDSvc, edizione ed eventi simulati, valutazione semplificata delle regole), `UnderdomeAppLockerPolicy.Tests.ps1` (struttura del criterio e cosa può eseguire il cliente; i casi con `Test-AppLockerPolicy` si saltano dove il modulo AppLocker non esiste, come su Windows Home), `Set-`, `Remove-UnderdomeAppLocker.Tests.ps1`, `Get-UnderdomeAppLockerReport.Tests.ps1`.

Regola: **i test analizzano o simulano, non eseguono.** Leggono gli script con l'AST di PowerShell (`[System.Management.Automation.Language.Parser]::ParseFile`) o li provano con `Mock` di cmdlet e registro; nessun test lancia davvero uno script di lockdown fuori dai Mock né modifica utenti, registro, criteri, servizi o segreti LSA su questa macchina (regola 6 di `CLAUDE.md`, D-15). `LockdownTestSupport.ps1` simula il registro con una tabella in memoria e sostituisce con Mock che falliscono le primitive vere (`Set-ItemProperty`, `Remove-ItemProperty`, `Set-Acl`, `reg.exe`, `Get-CimInstance`, compilazione della classe LSA). `LockdownConventions.Tests.ps1` controlla che ogni script di questa cartella dichiari `[CmdletBinding(SupportsShouldProcess)]`, `#Requires -Version 7` e `Set-StrictMode -Version Latest`.
