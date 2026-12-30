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
| `Remove-UnderdomeAppLocker.ps1` | Ripristina il criterio salvato (raccolte assenti → `NotConfigured`), o un criterio vuoto senza backup; AppIDSvc al tipo d'avvio salvato; archivia il backup. Il gruppo `UnderdomeMaintainers` resta (lo dice in uscita) |

## Piano 079 (divieti per editore e gruppo dei manutentori)

| File | Cosa fa |
| --- | --- |
| `UnderdomeAppLocker.psd1` | `MicrosoftPublisherName` e `DeniedMicrosoftBinaries`: per ogni strumento Microsoft vietato (quelli del 073 più LOLBAS e regole di blocco consigliate da Microsoft, anche 5 DLL) il nome binario originale e la raccolta (`Exe` o `Dll`). Tutti i nomi DA VERIFICARE SUL PC PILOTA. `DenyListSearchFolders`: dove lo script di verifica cerca i file. I nuovi strumenti di `%SYSTEM32%` e di `Microsoft.NET` sono anche eccezioni per percorso |
| `UnderdomeLockdown.psd1` | `MaintainerGroupName = 'UnderdomeMaintainers'` (stesso nome di `Agent:ClientGroups:Forbidden` dell'agente, piano 077) e descrizione |
| `Set-UnderdomeAppLocker.ps1 -MaintainerUserName <gestore>` | Crea il gruppo `UnderdomeMaintainers` se manca e vi aggiunge gli utenti indicati (solo utenti locali membri di Administrators, mai il cliente); si ferma se il cliente è nel gruppo e, con `-Mode Enforce`, se il gruppo non avrebbe nessun amministratore locale abilitato o se contiene un membro che non è un utente locale abilitato e amministratore (per esempio `Users`, `INTERACTIVE`, `Authenticated Users`, `Everyone`, altri gruppi, account di dominio; rilavoro m1; in Audit avviso). Il criterio dà al gruppo le regole "tutto" in ogni raccolta (valgono anche nella sessione non elevata, a differenza di Administrators) e, al solo gruppo dei clienti, una regola `Deny` per editore Microsoft e nome binario per ogni voce di `DeniedMicrosoftBinaries` (prevale sulle `Allow`, anche nelle librerie). Con `-WhatIf` e gruppo non ancora creato lo script si ferma dopo l'anteprima del gruppo: il criterio richiede il SID del gruppo |
| `Test-UnderdomeAppLockerDenyList.ps1` | Sola lettura: per ogni voce cerca i file e confronta editore e nome binario letti con `Get-AppLockerFileInformation`; tabella `OK` / `KO` (con il valore letto) / `ASSENTE`; codice di uscita 1 con almeno un `KO`. Si esegue prima dell'Audit e si corregge il psd1 (`BinaryName`, più `FileName` se il nome su disco è diverso) finché non ci sono `KO` |
| `Test-UnderdomeLockdown.ps1` | Righe nuove: gruppo `UnderdomeMaintainers` esistente, almeno un amministratore locale abilitato, nessun membro non ammesso (`Membri ammessi in UnderdomeMaintainers`, rilavoro m1), cliente non membro (`KO` finché `Set-UnderdomeAppLocker.ps1 -MaintainerUserName` non è stato eseguito) |

## Piano 080 (schermata di accesso, ripristino e disinstallazione prudenti)

| File | Cosa fa |
| --- | --- |
| `UnderdomeLockdown.psd1` | Cinque voci di macchina nuove (M-3): `ShutdownWithoutLogon = 0` (AG-13), `DontDisplayLastUserName = 1` e `EnumerateLocalUsers = 0` (SC-02), `NoDriveTypeAutoRun = 255` e `NoAutorun = 1` (SC-04); `AccountLockout = @{ LockoutBadCount = 10; LockoutDuration = 10; ResetLockoutCount = 10 }` (minuti, valori predefiniti di Windows 11; SC-02), `SeceditSection`, `SeceditWorkFolderPrefix` e i testi nuovi. `DontDisplayLastUserName` con l'accesso automatico dopo la pulizia: DA VERIFICARE SUL PC PILOTA (guida, paragrafo 2.1) |
| `UnderdomeLockdown.psm1` | Soglia di blocco: lettura con `secedit /export /areas SECURITYPOLICY` e scrittura, solo se diversa, con un INF minimo e `secedit /configure /areas SECURITYPOLICY /quiet`, in una cartella temporanea `secedit-<casuale>` dentro la cartella del backup, cancellata in `finally`. Unico wrapper `Invoke-UdlSeceditExe` (solo quelle due forme, percorsi assoluti). Valori precedenti nel backup (`AccountLockout`), ripristinati da `Remove-`. Ripristino con un esito per voce (`Restored`, `Skipped`, `Failed`, M-4) |
| `Set-UnderdomeLockdown.ps1` | Passo 5b: soglia di blocco; si ferma prima di qualunque modifica se `AccountLockout` non è valido (per esempio `ResetLockoutCount` maggiore di `LockoutDuration`) |
| `Test-UnderdomeLockdown.ps1` | Righe nuove: le cinque voci di macchina e `Blocco degli account: <chiave>` (tre righe; con `-WhatIf` NON VERIFICATO, con un errore di `secedit` KO) |
| `Remove-UnderdomeLockdown.ps1` | Archivia il backup solo se **tutte** le voci (registro, ACL, servizi, soglia di blocco, `AutoAdminLogon`, segreto LSA) sono state ripristinate. Altrimenti il backup resta, gli avvisi elencano le voci (chiavi, mai valori) e lo script termina con un errore: corretta la causa, una nuova esecuzione ripristina solo ciò che manca. Con `-WhatIf` nessuna archiviazione e nessun errore |
| `scripts/station/Uninstall-UnderdomeStation.ps1` | Con `-RemoveData` si ferma prima di qualunque modifica se in `<DataRoot>\Lockdown` c'è `backup.json` o `applocker-backup.json` (M-7); gli archivi `*-<data>.json` non contano |

L'amministratore predefinito (RID 500) per Windows non si blocca. La soglia vale anche per il cliente: 10 password sbagliate da "Cambia utente" bloccano l'accesso automatico per 10 minuti (rischio accettato, guida paragrafo 2).

Il criterio restringe solo il gruppo `UnderdomeClients` (SID letto sul momento); Administrators può eseguire tutto in ogni raccolta; nessuna regola per Everyone, Users, Authenticated Users, Interactive (SC-03). Il cliente: `%WINDIR%` senza cartelle scrivibili e strumenti vietati, shell e segnaposto, WebView2, launcher, anticheat, librerie, Discord per firma; niente profilo, `%TEMP%`, `ProgramData`, script, MSI, pacchetti Appx non elencati. Vale anche per le DLL.

## Controlli prima di qualunque modifica

`Set-` e `Remove-`: PowerShell 7 come amministratore; `-ConfirmComputerName` obbligatorio e uguale al nome del computer; servizio `Underdome.Agent` installato; `Agent:SessionMode = Wts` in `<InstallRoot>\Agent\appsettings.json` (o in `appsettings.Local.json`, che prevale); hive `HKU\UnderdomeDefault` non già montato. `Set-` controlla anche che l'utente cliente, se esiste, non sia in Administrators e che il segnaposto `<InstallRoot>\SessionHost\Underdome.SessionHost.exe` esista. `Test-` chiede gli stessi controlli tranne `-ConfirmComputerName` (non modifica nulla). Se un controllo fallisce lo script si ferma senza toccare nulla.

## Ordine di esecuzione (sul PC pilota)

1. Installazione di agente, shell e segnaposto con `scripts/station` (piano 046; il pacchetto di `scripts/publish-station.ps1` contiene `SessionHost\`), registrazione con `enroll`, servizio avviato.
2. `Set-UnderdomeLockdown.ps1 -ConfirmComputerName <nome> -RotateClientPassword -WhatIf`: controlla l'elenco delle modifiche. `-RotateClientPassword` serve se l'utente cliente esiste già (creato a mano in Fase 0): lo script non conosce la sua password e ne genera una nuova, che nessuno vedrà. Se l'utente non esiste, lo crea lo script.
3. Lo stesso comando senza `-WhatIf` (chiede conferma per ogni passo: "Sì a tutti" per procedere).
4. Riavvio.
5. `Test-UnderdomeLockdown.ps1 | Format-Table -AutoSize -Wrap`: tutto OK (comprese le righe del piano 080; per primo il collaudo dell'accesso automatico con `DontDisplayLastUserName`, guida paragrafo 2.1), salvo i browser da trattare (AVVISO per Edge e Internet Explorer fino al piano 073) e le quattro righe di `UnderdomeMaintainers` (KO o NON VERIFICATO fino al passo 6).
6. Piani 073 e 079 (AppLocker): `Test-UnderdomeAppLockerDenyList.ps1` e correzione dei nomi in `UnderdomeAppLocker.psd1` finché non ci sono `KO`; `Set-UnderdomeAppLocker.ps1 -ConfirmComputerName <nome> -Mode Audit -MaintainerUserName <account del gestore> -WhatIf`, poi senza `-WhatIf`; prova del gestore non elevato; sessioni di prova per ogni voce del catalogo, launcher e Discord; `Get-UnderdomeAppLockerReport.ps1 -Since <ora dell'Audit> -OutputPath <cartella>`; correzioni di `UnderdomeAppLocker.psd1` e di nuovo `-Mode Audit` finché il rapporto è pulito.
7. Collaudi di 069–072, poi `Set-UnderdomeAppLocker.ps1 -ConfirmComputerName <nome> -Mode Enforce`, riavvio, prove della guida (paragrafo 3.6).

`Set-UnderdomeAppLocker.ps1` richiede gli stessi controlli di `Set-UnderdomeLockdown.ps1` (tranne il segnaposto e l'utente) più: edizione Pro, Enterprise o Education (su Home, `EditionID` `Core*`, si ferma), modulo AppLocker disponibile, servizio AppIDSvc presente, gruppo `UnderdomeClients` esistente (cioè il 072 già applicato). `Get-UnderdomeAppLockerReport.ps1` richiede amministratore, servizio dell'agente e `SessionMode = Wts`, non `-ConfirmComputerName`.

Le esecuzioni successive di `Set-` senza cambiamenti non scrivono nulla (NF-08), anche per AppLocker (confronto canonico del criterio locale con quello generato). Guida passo per passo: [`docs/guides/pilot-m6-lockdown.md`](../../docs/guides/pilot-m6-lockdown.md), paragrafi 1, 2, 3 e 9.

## Backup

`%ProgramData%\Underdome\Lockdown\backup.json`, cartella creata con proprietario Administrators e solo SYSTEM e Administrators in controllo completo (come il piano 055). Per ogni voce cambiata contiene il valore precedente o "assente", salvato la prima volta, prima della modifica; le ACL precedenti delle chiavi dei criteri; il tipo d'avvio precedente di WebClient. Nessun segreto: del valore in chiaro `DefaultPassword` di Winlogon si salva solo che esisteva.

Contiene anche la soglia di blocco degli account precedente (`AccountLockout`: `LockoutBadCount`, `ResetLockoutCount`, `LockoutDuration`, `null` se `secedit` non la riportava), salvata la prima volta che `Set-` la cambia (piano 080).

`Uninstall-UnderdomeStation.ps1 -RemoveData` cancella `%ProgramData%\Underdome`: dal piano 080 si ferma prima di qualunque modifica finché ci sono `backup.json` o `applocker-backup.json`. Annullare prima AppLocker e il lockdown (che archiviano i backup).

## Rollback

Ordine: prima AppLocker (073), poi il lockdown (072), poi eventualmente l'agente.

### AppLocker (piani 073 e 079)

Se l'amministratore è bloccato in Applica: procedura di recupero della guida, paragrafo 3.5.

1. `Remove-UnderdomeAppLocker.ps1 -ConfirmComputerName <nome> -WhatIf`, poi senza `-WhatIf`. Non serve un riavvio (DA VERIFICARE SUL PC PILOTA).
2. Verifica: `Get-AppLockerPolicy -Effective -Xml` senza regole di Underdome, `Get-Service AppIDSvc` col tipo d'avvio di prima.
3. Il gruppo `UnderdomeMaintainers` resta con i suoi membri (come `UnderdomeClients`); se non serve più: `Remove-LocalGroup -Name UnderdomeMaintainers`.

Backup in `%ProgramData%\Underdome\Lockdown\applocker-backup.json` (criterio locale prima del 073 e tipo d'avvio di AppIDSvc; salvato solo la prima volta, quindi Audit → Enforce non lo sovrascrive); dopo il ripristino diventa `applocker-backup-<data UTC>.json`. Senza backup `Remove-` applica un criterio vuoto e lascia AppIDSvc com'è (a mano: `sc.exe config AppIDSvc start= demand`).

### Lockdown (piano 072)

1. `Remove-UnderdomeLockdown.ps1 -ConfirmComputerName <nome> -WhatIf`, poi senza `-WhatIf`.
2. Riavvio: accesso normale di Windows con Esplora risorse.
3. Facoltativo: per eliminare anche profilo e utente del cliente aggiungi `-RemoveClientUser` al passo 1. Se il profilo è in uso (sessione del cliente aperta) lo script non elimina nulla e lo dice; dopo il riavvio, da amministratore: `Get-CimInstance Win32_UserProfile | Where-Object LocalPath -like '*\Cliente' | Remove-CimInstance` e `Remove-LocalUser Cliente`.

Il backup, solo dopo un ripristino completo di tutte le voci, viene rinominato in `backup-<data UTC>.json`: un nuovo `Set-` riparte dallo stato ripristinato. Se una voce non si ripristina (errore, oppure rifiutata con `-Confirm`), il backup resta, lo script elenca le voci e termina con un errore: correggere la causa (vedi gli avvisi) e rieseguire `Remove-UnderdomeLockdown.ps1`, che ripristina solo ciò che manca (piano 080). Con una soglia di blocco precedente di 0 si riscrive solo la soglia: durata e azzeramento non si applicano. Utente e gruppo `UnderdomeClients` restano, salvo `-RemoveClientUser` (solo l'utente). Prima di disinstallare l'agente (`Uninstall-UnderdomeStation.ps1`) eseguire `Remove-UnderdomeLockdown.ps1`, che richiede il servizio dell'agente installato.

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

Le altre voci di `UnderdomeLockdown.psd1` (criteri di Ctrl+Alt+Canc, Game Bar, widget, OneDrive, Copilot, schermata di accesso ed esecuzione automatica del piano 080) restano: non impediscono l'uso normale e si tolgono a mano se serve. La soglia di blocco resta 10/10/10 (valori predefiniti di Windows 11); per disattivarla: `net accounts /lockoutthreshold:0`.

## Test

I test Pester stanno in `scripts/lockdown/tests/` (Pester ≥ 6.0). Si lanciano con tutto il resto da `./scripts/test.ps1`, oppure da soli dalla radice del repository:

```powershell
Invoke-Pester scripts/lockdown -Output Detailed
# oppure con la configurazione del repository (scripts/tests + scripts/lockdown + scripts/station, risultati in TestResults/pester.xml):
Invoke-Pester -Configuration (New-PesterConfiguration -Hashtable (Import-PowerShellDataFile scripts/PesterConfiguration.psd1))
```

Test del piano 073: `AppLockerTestSupport.ps1` (estende il supporto del 072: criterio locale, AppIDSvc, edizione ed eventi simulati, valutazione semplificata delle regole), `UnderdomeAppLockerPolicy.Tests.ps1` (struttura del criterio e cosa può eseguire il cliente; i casi con `Test-AppLockerPolicy` si saltano dove il modulo AppLocker non esiste, come su Windows Home), `Set-`, `Remove-UnderdomeAppLocker.Tests.ps1`, `Get-UnderdomeAppLockerReport.Tests.ps1`. Piano 080: `secedit` simulato in `LockdownTestSupport.ps1` (`Invoke-UdlSeceditExe` sostituito: `/export` scrive un INF Unicode in `TestDrive` con il criterio simulato, `/configure` lo aggiorna; `secedit.exe` vero vietato), casi nuovi in `Set-`, `Test-`, `Remove-UnderdomeLockdown.Tests.ps1` (soglia di blocco, voci della schermata di accesso, archiviazione solo dopo un ripristino completo) e in `UnderdomeLockdownModule.Tests.ps1` (dati, INF, wrapper che rifiuta le altre forme); `scripts/station/tests/Uninstall-UnderdomeStation.Tests.ps1` (arresto con un backup attivo). Piano 079: `Test-UnderdomeAppLockerDenyList.Tests.ps1` (verifica dei nomi con `Get-AppLockerFileInformation` simulato) e casi nuovi negli altri file (regole Deny per editore e loro convalida, valutazione semplificata con la precedenza delle Deny, gruppo dei manutentori simulato con `Add-FakeMaintainer` di `LockdownTestSupport.ps1`).

Regola: **i test analizzano o simulano, non eseguono.** Leggono gli script con l'AST di PowerShell (`[System.Management.Automation.Language.Parser]::ParseFile`) o li provano con `Mock` di cmdlet e registro; nessun test lancia davvero uno script di lockdown fuori dai Mock né modifica utenti, registro, criteri, servizi o segreti LSA su questa macchina (regola 6 di `CLAUDE.md`, D-15). `LockdownTestSupport.ps1` simula il registro con una tabella in memoria e sostituisce con Mock che falliscono le primitive vere (`Set-ItemProperty`, `Remove-ItemProperty`, `Set-Acl`, `reg.exe`, `Get-CimInstance`, compilazione della classe LSA). `LockdownConventions.Tests.ps1` controlla che ogni script di questa cartella dichiari `[CmdletBinding(SupportsShouldProcess)]`, `#Requires -Version 7` e `Set-StrictMode -Version Latest`.
