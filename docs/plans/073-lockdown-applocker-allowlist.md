# 073 – Lockdown: AppLocker con elenco consentiti per il cliente, anche sulle DLL

## 1. Obiettivo

Far imporre a Windows quali programmi e DLL può eseguire l'utente cliente: shell, segnaposto, WebView2, launcher, Discord, anticheat, cartelle delle librerie dei giochi e i soli componenti di Windows necessari; niente dalle cartelle dell'utente, niente prompt, script, installatori o browser. Prima in modalità di controllo (Audit) per raccogliere ciò che serve, poi in applicazione (Enforce). Chiude anche i rilievi "AppLocker/WDAC sulle DLL" e "hijacking COM / AppCompatFlags\Layers".

## 2. Requisiti

- Milestone **M6**, casella 2 (AppLocker/WDAC con elenco consentiti) e voci "AppLocker/WDAC anche sulle DLL" e "Hijacking COM … AppCompatFlags\Layers" dei rilievi rimandati.
- **SC-03**, **SC-04**, **SC-05**, **SC-12**, **SC-01**, **SC-02**, **AG-11**, **AG-13**, **DL-01**, **DL-03**, **NF-01**, **NF-03**, **NF-09**, **D-11**, **D-15**.

## 3. Lato

**Postazione**: `scripts/lockdown/` (modulo comune del 072); guida `docs/guides/pilot-m6-lockdown.md` §3, §9.

## 4. Implementatore

**`lockdown-engineer`**. Dopo il **072** (gruppo `UnderdomeClients`, modulo, backup, controlli iniziali). Il passaggio a Enforce sul pilota avviene dopo i collaudi di 069–072.

## 5. Progettazione

### 5.1 Scelta (Q125 = A): AppLocker

Regole per **gruppo** (solo i clienti sono ristretti, amministratore e manutenzione no), regole sulle DLL, regole per editore (firma) dove i percorsi sono scrivibili, rimozione senza riavvio. Requisiti: servizio `AppIDSvc` automatico; edizione che applica AppLocker. Lo script legge `EditionID` e si ferma su Home (`Core*`) con un messaggio (serve Pro o superiore, oppure Q125 = B); sul pilota l'applicazione effettiva si verifica con una prova reale (§7.2 punto 4).

### 5.2 File

| File | Contenuto |
| --- | --- |
| `scripts/lockdown/UnderdomeAppLocker.psd1` | Dati (NF-09): cartelle consentite per raccolta, cartelle scrivibili sotto `Windows` da escludere, strumenti di Windows vietati, editori consentiti, cartelle delle librerie, pacchetti consentiti |
| `UnderdomeLockdown.psm1` (+) | `New-UnderdomeAppLockerPolicyXml` (funzione pura: dati + SID → XML) |
| `Set-UnderdomeAppLocker.ps1 -Mode Audit\|Enforce -ConfirmComputerName` | Backup della politica locale attuale (`Get-AppLockerPolicy -Local -Xml`), genera l'XML, lo convalida, lo applica sostituendo la politica locale (`Set-AppLockerPolicy -XmlPolicy`, senza `-Merge`), `AppIDSvc` automatico e avviato |
| `Get-UnderdomeAppLockerReport.ps1 -Since <data> -OutputPath <cartella>` | Legge i registri `Microsoft-Windows-AppLocker/*` (eventi 8003/8004 EXE e DLL, 8006/8007 script e MSI, 8021/8022 pacchetti), raggruppa per percorso, editore, utente e raccolta, scrive un CSV: base per correggere il psd1 |
| `Remove-UnderdomeAppLocker.ps1 -ConfirmComputerName` | Ripristina la politica salvata (o politica vuota), `AppIDSvc` al tipo d'avvio precedente |

### 5.3 Contenuto della politica

Principi: **Administrators** (`S-1-5-32-544`) consentito `*` in ogni raccolta; **`UnderdomeClients`** (SID letto sul momento) solo le regole sotto; **nessuna regola** per Everyone (`S-1-1-0`), Users (`S-1-5-32-545`), Authenticated Users (`S-1-5-11`), Interactive (`S-1-5-4`): il cliente ne fa parte e passerebbe tutto. Regole per gli account di servizio (`S-1-5-18/19/20`) solo se l'Audit mostra eventi per loro.

| Raccolta | Cliente: consentito | Eccezioni / note |
| --- | --- | --- |
| **Exe** | `%WINDIR%\*`; cartelle di Program Files dell'elenco stretto (Q126 = A): `<InstallRoot>\Shell\*`, `<InstallRoot>\SessionHost\*`, WebView2 (`%PROGRAMFILES(X86)%\Microsoft\EdgeWebView\Application\*`), Steam, Epic Games, Battle.net, Riot (Client e Vanguard), EA app, Ubisoft Connect, EasyAntiCheat, BattlEye; cartelle delle librerie (`LibraryFolders`, SC-05); Discord per editore (Q127 = A) | Da `%WINDIR%\*` escluse le cartelle scrivibili dagli utenti (elenco nel psd1: `Temp`, `Tasks`, `tracing`, `System32\Tasks`, `System32\spool\drivers\color`, `System32\Microsoft\Crypto\RSA\MachineKeys`, `System32\FxsTmp`, `System32\com\dmp`, `Registration\CRMLog`, `debug` e i corrispondenti `SysWOW64`, da confermare con `accesschk`/`icacls` sul pilota) e gli strumenti vietati (System32 e SysWOW64): `cmd`, `powershell`, `powershell_ise`, `pwsh`, `wscript`, `cscript`, `mshta`, `regedit`, `reg`, `regsvr32`, `rundll32` (da verificare in Audit), `msbuild`, `installutil`, `csc`, `certutil`, `bitsadmin`, `taskmgr`, `explorer`, `control`, `mmc`, `msiexec`, `schtasks`, `wmic`, `forfiles`, `setx`, `runas`, `cmstp`, `odbcconf`, `hh`, `pcalua`, `presentationhost`, `wsl`, `bash`, `OpenWith`, `notepad`, `write`; browser (`msedge.exe`, `iexplore.exe`) |
| **Dll** | stesse cartelle consentite dell'Exe (comprese librerie e `%WINDIR%` con le stesse cartelle escluse), Discord per editore | Nessuna DLL dal profilo, da `%TEMP%`, da `ProgramData`. È il controllo principale contro DLL del cliente caricate in shell, launcher e WebView2 (hijacking COM, ricerca delle DLL; furto della pipe e del mutex) |
| **Script** | nessuna | `.ps1`, `.bat`, `.cmd`, `.vbs`, `.js` bloccati |
| **Msi** | nessuna | installatori di sistema solo in manutenzione o da amministratore (SC-02, DL-03) |
| **Appx** | solo i pacchetti dell'elenco `AllowedPackages` (iniziale vuoto, riempito dall'Audit, per esempio quelli necessari al primo accesso di un profilo nuovo) | mai editore `*`; Impostazioni, Store e Xbox Game Bar esclusi |

**Cartelle delle librerie (SC-05)**: regola per percorso (Exe e Dll) per ogni cartella del psd1 (per esempio `D:\Games\*`), scrivibili dal cliente per i download (DL-01). Rischio residuo accettato dalla specifica; attenuato dal fatto che profilo e `%TEMP%` non sono eseguibili e che i file scaricati nel profilo spariscono a fine sessione. Riot installa in `C:\Riot Games`: se l'ACL è scrivibile dagli utenti, va nell'elenco delle librerie, non tra le cartelle "sicure" (verifica sul pilota).

### 5.4 Hijacking COM e livelli di compatibilità (Q129 = A)

Nessun codice nell'agente: (1) tra una sessione e l'altra `HKCU\Software\Classes` e `AppCompatFlags\Layers` spariscono con il profilo (071); (2) durante la sessione una DLL del cliente non può essere caricata (regole Dll) e il cliente non ha strumenti per scrivere nel registro (`reg`, `regedit`, `powershell`, `cmd` vietati; `DisableRegistryTools` del 072). Il collaudo lo verifica (§7.2 punti 6–7).

### 5.5 Flusso sul pilota (Q128 = A)

1. `Set-UnderdomeAppLocker -Mode Audit`.
2. Per ogni voce del catalogo e per ogni launcher: sessione completa (accesso, aggiornamento del launcher, partita, fine sessione e pulizia), più Discord (installazione per utente e accesso).
3. `Get-UnderdomeAppLockerReport` → correzioni del psd1 (mai regole per percorsi del profilo; per gli eseguibili firmati scrivibili, regola per editore).
4. `Set-UnderdomeAppLocker -Mode Enforce`, poi le prove di §7.2.

## 6. Criteri di accettazione

1. Convenzioni dei `.ps1`; `-WhatIf` senza modifiche; controlli iniziali del 072; Home → arresto con messaggio. [D-15]
2. L'XML generato contiene le raccolte Exe, Dll, Script, Msi, Appx con la modalità richiesta (`AuditOnly` / `Enabled`), regole `*` per Administrators, solo regole esplicite per `UnderdomeClients`, nessuna regola per Everyone, Users, Authenticated Users, Interactive. [SC-03, SC-02]
3. Per il cliente: consentiti shell, segnaposto, WebView2, launcher dell'elenco, anticheat, librerie, Discord per editore; negati profilo, `%TEMP%`, `ProgramData`, cartelle scrivibili sotto `Windows`, strumenti vietati, browser, script, MSI. Vale anche per le DLL. [SC-03, SC-04, SC-05, SC-12]
4. `Set-` fa il backup della politica precedente e `Remove-` la ripristina; `AppIDSvc` automatico dopo `Set-`, tipo precedente dopo `Remove-`. [NF-08]
5. `Get-UnderdomeAppLockerReport` produce un CSV raggruppato dagli eventi del periodo. [SC-03]
6. Sul pilota in Enforce: i quattro giochi di NF-01 e i launcher funzionano; i tentativi di fuga di §7.2 sono bloccati con eventi AppLocker. [NF-01, SC-04, AG-11]

## 7. Casi di test

### 7.1 Automatici (Pester, Mock; nessuna politica applicata davvero)

| Criterio | Input | Atteso |
| --- | --- | --- |
| 1 | convenzioni; `-WhatIf`; Mock `EditionID = Core` | verdi; nessun `Set-AppLockerPolicy`; arresto su Home. Tag `D-15` |
| 2 | `New-UnderdomeAppLockerPolicyXml` con psd1 di prova, SID fittizio, `Audit` e `Enforce` | XML valido (`[xml]`), cinque raccolte con `EnforcementMode` atteso; regole `*` per `S-1-5-32-544`; nessun `UserOrGroupSid` in `S-1-1-0`, `S-1-5-32-545`, `S-1-5-11`, `S-1-5-4`; nessuna regola del cliente con percorso `*` da solo, `%OSDRIVE%\*`, `%USERPROFILE%`, `%TEMP%`, `%PROGRAMDATA%`; nessun editore `*` in Appx. Tag `SC-03` |
| 3 | stesso XML; se il modulo `AppLocker` è disponibile, `Test-AppLockerPolicy -XmlPolicy <file> -Path … -User <SID>` (valuta senza applicare; altrimenti test saltato con motivo) | `Allowed` per shell, WebView2, `D:\Games\x\gioco.exe`, DLL in `D:\Games\x`; `Denied`/`DeniedByDefault` per `C:\Users\c\AppData\Local\x.exe`, una DLL in `%TEMP%`, `C:\Windows\System32\cmd.exe`, `C:\Windows\SysWOW64\cmd.exe`, `C:\Windows\Temp\x.exe`, `msedge.exe`, un `.ps1`, un `.msi`. Tag `SC-04`, `SC-05`, `SC-12` |
| 4 | Mock di `Get-/Set-AppLockerPolicy`, `sc.exe`, `Get-Service` | backup scritto prima dell'applicazione; `Remove-` riapplica il backup; tipi d'avvio coerenti. Tag `NF-08` |
| 5 | Mock di `Get-WinEvent` con eventi 8003, 8004, 8021 | CSV con righe raggruppate e conteggi. Tag `SC-03` |

### 7.2 Collaudo sul PC pilota (guida §3; esiti in `docs/06-collaudo-pilota.md`)

1. Flusso Audit di §5.5; rapporto allegato al collaudo.
2. Enforce; riavvio; `Get-AppLockerPolicy -Effective -Xml` uguale a quello generato.
3. Fortnite (EAC), League of Legends (Vanguard), Warzone (Ricochet), Rocket League: partita completa ciascuno (NF-01); Discord: accesso e chiamata vocale; aggiornamento di un launcher.
4. Eseguibile copiato in `%TEMP%` e in `Download` del cliente, avviato da "Apri file" di un launcher → bloccato (evento 8004).
5. "Aggiungi un gioco non Steam" verso `C:\Windows\System32\cmd.exe` e verso un file in `%TEMP%` → bloccati; link aperti da Discord/launcher → nessun browser (SC-04, SC-12).
6. **DLL**: prima di passare a Enforce, da cliente (in Audit `reg.exe` è ancora eseguibile) creare `HKCU\Software\Classes\CLSID\{…}\InprocServer32` di un CLSID usato da shell o WebView2 (indicato nella guida) verso una DLL copiata in `%LOCALAPPDATA%`, e un valore in `HKCU\Software\Microsoft\Windows NT\CurrentVersion\AppCompatFlags\Layers` per `Underdome.Shell.exe`; passare a Enforce e chiudere la shell (riavvio dall'agente) → evento 8004 Dll per quella DLL, shell funzionante.
7. Fine sessione (071) → chiavi del punto 6 sparite con il profilo.
8. Prestazioni con le regole Dll (NF-03): fps e tempo di caricamento di un gioco con e senza Enforce, annotati.
9. `Remove-UnderdomeAppLocker` → tutto torna eseguibile; poi riapplicare.

## 8. Vincoli e rischi

- **Anticheat (NF-01, AG-11)**: AppLocker è un controllo di Windows, nessun hook o driver nostro. Gli anticheat girano come servizi di sistema; i loro componenti in modalità utente vanno nell'elenco (Audit).
- **Aggiornamenti dei launcher**: restano nelle cartelle consentite; eseguibili temporanei in `%TEMP%` (aggiornatori, programmi d'installazione) risultano bloccati: l'Audit li mostra; per quelli firmati si usa una regola per editore, gli altri si aggiornano in manutenzione.
- **`%WINDIR%` consentito con esclusioni**: più permissivo di un elenco di singoli eseguibili, necessario perché launcher e giochi usano componenti di Windows; le cartelle scrivibili e gli strumenti noti sono esclusi.
- **Prestazioni** delle regole Dll da misurare (punto 8).
- **Edizione**: su Home AppLocker non si applica; da verificare sul pilota prima di tutto.
- **Discord** per utente: reinstallazione a ogni sessione (Q127).
- Revisione **`security-reviewer`**: sì.

## 9. Fuori ambito

- WDAC (salvo Q125 = B, che richiede un nuovo piano); whitelist DNS (SC-11); giochi che chiedono l'amministratore (DL-03, caso per caso); ripristino al riavvio (SC-08).

## 10. Domande aperte

| # | Domanda | Proposta consigliata | Alternative |
| --- | --- | --- | --- |
| Q125 | **AppLocker o WDAC (SC-03)?** | **(A) AppLocker**: regole solo per il gruppo dei clienti (amministratore e manutenzione liberi), regole sulle DLL, regole per firma per Discord e aggiornatori, si toglie senza riavvio. Serve Windows Pro o superiore sulle postazioni (da verificare sul pilota). | **(B) WDAC (App Control)**: più robusto (lo applica il kernel), disponibile anche su più edizioni, ma vale per tutti gli utenti compreso l'amministratore, rifiuta le regole per percorso su cartelle scrivibili (proprio le librerie dei giochi, SC-05) e si toglie con un riavvio. **(C) Entrambi**: massimo controllo, doppia manutenzione delle regole. |
| Q126 | **Program Files per il cliente.** | **(A) Solo le cartelle dell'elenco** (Underdome, WebView2, launcher, anticheat): qualunque altro programma installato (anche un browser o un editor con finestra "Apri file") non parte. | **(B) Tutto Program Files**, tranne un elenco di programmi vietati: meno manutenzione, ma ogni programma installato in futuro diventa eseguibile dal cliente. |
| Q127 | **Discord si installa per utente in `%LOCALAPPDATA%`, che con il profilo usa-e-getta sparisce e che è scrivibile dal cliente.** | **(A) Installatore "per tutta la macchina" di Discord** (lo reinstalla nel profilo a ogni accesso) e regola AppLocker per **firma di Discord Inc.** su quella cartella: parte solo codice firmato da Discord. Primo avvio più lento (installazione e aggiornamento a ogni sessione). | **(B) Discord copiato in una cartella fuori dal profilo** e avviato da lì: più veloce, ma non supportato (l'aggiornamento automatico si rompe). **(C) Togliere Discord dal catalogo** finché non c'è una soluzione migliore. |
| Q128 | **Come si arriva all'applicazione delle regole?** | **(A) Prima Audit sul pilota** per almeno una sessione completa per ogni gioco e launcher, poi Enforce con le regole corrette dal rapporto. | **(B) Enforce subito**, correggendo man mano ciò che si blocca: più rapido, ma i blocchi si scoprono durante le prove. |
| Q129 | **Hijacking COM in `HKCU\Software\Classes` e livelli di compatibilità in `AppCompatFlags\Layers`.** | **(A) Nessun codice nuovo**: tra le sessioni sparisce tutto con il profilo (071); durante la sessione AppLocker blocca le DLL fuori dalle cartelle consentite e gli strumenti per scrivere nel registro. Verificato sul pilota. | **(B) In più l'agente pulisce quelle chiavi del cliente prima di ogni avvio** di shell e voci del catalogo: difesa in più, codice e casi in più. **(C) Disattivare il motore di compatibilità di Windows** con un criterio: chiude i livelli, ma alcuni giochi vecchi potrebbero non partire. |

## 11. Stato

`approvato` (2026-12-30, utente). Risposte nella sezione "Decisioni dell'utente" qui sotto.

## Decisioni dell'utente (2026-12-30)

Q125 = A (AppLocker), Q126 = A, Q127 = A (Discord per tutta la macchina con regola per firma), Q128 = A (prima Audit, poi Enforce), Q129 = A. Edizione di Windows delle postazioni: Max la verifica; si sviluppa assumendo **Windows Pro**. Se risultasse Home, il piano va rivisto prima del collaudo.
