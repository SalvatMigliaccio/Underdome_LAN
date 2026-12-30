# Collaudo M6 sul PC pilota – blindatura della postazione

Guida dei collaudi di M6 sul PC pilota (D-15: prima un PC, poi 3, poi 11). Ogni piano scrive solo la propria sezione; gli esiti si annotano in `docs/06-collaudo-pilota.md`.

## 1. Prerequisiti e ordine di esecuzione

Prerequisiti (piano 072):

- PC pilota con agente, shell e frontend installati e registrati (guida `docs/guides/pilot-m4-agent-shell.md`); servizio `Underdome.Agent` in esecuzione con `Agent:SessionMode = Wts`;
- pacchetto rigenerato con `scripts/publish-station.ps1` sul PC di sviluppo: contiene ora anche `SessionHost\Underdome.SessionHost.exe` (piani 069 e 072). Reinstallare con `Install-UnderdomeStation.ps1` (aggiornamento: la configurazione locale resta) e controllare che esista `%ProgramFiles%\Underdome\SessionHost\Underdome.SessionHost.exe`;
- cartella `scripts\lockdown` copiata sul pilota (tutti i file: gli script `Set-`, `Test-`, `Remove-UnderdomeLockdown.ps1`, `UnderdomeLockdown.psm1`, `UnderdomeLockdown.psd1` e, per il paragrafo 3, i file di AppLocker);
- PowerShell 7 avviato **come amministratore** (Esegui come amministratore); annotare l'edizione di Windows (la stampa `Set-`; serve al 073: AppLocker richiede Pro, Enterprise o Education);
- un secondo accesso amministratore funzionante (l'account di Max o di servizio) con la sua password: dopo il lockdown si entra solo da Ctrl+Alt+Canc → "Cambia utente".

Ordine:

1. installazione o aggiornamento con `scripts/station` (piano 046), `enroll`, servizio avviato;
2. `Set-UnderdomeLockdown.ps1 -ConfirmComputerName <nome> -RotateClientPassword -WhatIf` (paragrafo 2, passo 1);
3. lo stesso senza `-WhatIf`;
4. riavvio;
5. `Test-UnderdomeLockdown.ps1`: tutto OK salvo i browser da trattare e le righe di `UnderdomeMaintainers` (KO finché non si esegue il paragrafo 3.2);
6. piani 073 e 079 in modalità Audit (paragrafo 3: verifica dei nomi vietati, gruppo dei manutentori, Audit);
7. collaudi dei paragrafi 2, 4, 5, 6;
8. piano 073 in modalità Applica.

**Attenzione (piano 077, Q130 = A).** Dopo l'aggiornamento dell'agente e prima del 072 ogni pulizia fallisce subito con `client-account-rejected` (il cliente non è ancora in `UnderdomeClients`): la postazione va in `Bloccata` senza logout né eliminazione del profilo, e all'avvio l'agente scrive solo un `Warning` (EventId 1016 `ClientAccountNotVerified`). Installare l'aggiornamento dell'agente e applicare il 072 (passi 1–4) nella stessa finestra di manutenzione, senza clienti. Se l'utente cliente è amministratore o in `UnderdomeMaintainers`, l'agente non parte (codice di uscita 3, EventId 1015 `ClientAccountForbidden`, Critical).

Rimozione: paragrafo 9.

## 2. Lockdown: utente, accesso automatico, shell, scorciatoie

Cosa fa `Set-UnderdomeLockdown.ps1` (piano 072; Q120–Q124 = A): gruppo locale `UnderdomeClients`; utente cliente standard (predefinito `Cliente`, in `UnderdomeLockdown.psd1`) con password casuale di 32 caratteri che nessuno vede, salvata solo nel segreto LSA di Windows; accesso automatico con `ForceAutoLogon`; shell del cliente = `Underdome.SessionHost.exe` tramite il criterio "Interfaccia utente personalizzata" nel profilo predefinito di Windows (vale per ogni profilo creato da lì, cioè per ogni sessione del cliente con il profilo usa-e-getta del 071); criteri per Ctrl+Alt+Canc, strumenti, accessibilità, Game Bar, widget, OneDrive, Copilot; Scancode Map che annulla i tasti Windows su tutta la macchina (anche per l'amministratore alla console); servizio WebClient disattivato; avvisi per i browser installati. Piano 080 (M-3): schermata di accesso senza pulsante di spegnimento (`ShutdownWithoutLogon = 0`), senza nome dell'ultimo utente (`DontDisplayLastUserName = 1`) né elenco degli utenti locali (`EnumerateLocalUsers = 0`); esecuzione automatica dai supporti disattivata (`NoDriveTypeAutoRun = 255`, `NoAutorun = 1`); soglia di blocco degli account 10 tentativi, blocco di 10 minuti, azzeramento dopo 10 minuti (valori predefiniti di Windows 11), letta e scritta con `secedit` solo se diversa. Prima di ogni modifica salva il valore precedente in `%ProgramData%\Underdome\Lockdown\backup.json`.

Da sapere:

- il criterio della shell sta nel profilo **predefinito**: anche un account creato dopo il lockdown (per esempio un nuovo amministratore) riceverebbe il segnaposto come shell. Creare nuovi account solo dopo `Remove-UnderdomeLockdown.ps1`;
- l'amministratore entra con Ctrl+Alt+Canc → "Cambia utente" (Q123 = A); la sessione del cliente resta aperta e l'agente continua a usare quella;
- i tasti Windows sono disattivati anche per l'amministratore finché il lockdown è attivo;
- con il piano 080 la schermata di accesso non mostra nomi: da "Cambia utente" l'amministratore scrive **nome utente e password** (annota il nome esatto dell'account di servizio);
- soglia di blocco (piano 080): 10 password sbagliate bloccano un account per 10 minuti. Vale anche per il cliente: chi è alla console può bloccarlo apposta da "Cambia utente" (il nome non è mostrato, ma si può indovinare); per 10 minuti l'accesso automatico fallisce, dopo la pulizia la postazione va in `Bloccata` e poi basta "Riprova pulizia". Accettato (valori predefiniti di Windows). Lo stesso vale per l'account del gestore; l'amministratore predefinito (`Administrator`, RID 500) per Windows non si blocca.

Passi (prima che AppLocker sia in modalità Applica). Gli esiti vanno in `docs/06-collaudo-pilota.md`.

1. [ ] **Applicazione.** Da PowerShell 7 amministratore, nella cartella `scripts\lockdown`:

   ```powershell
   .\Set-UnderdomeLockdown.ps1 -ConfirmComputerName $env:COMPUTERNAME -RotateClientPassword -WhatIf
   ```

   Controlla l'elenco "What if": gruppo, nuova password del cliente (mai mostrata), segreto LSA, valori di Winlogon, montaggio dell'hive del profilo predefinito, valori di macchina (compresi i cinque del piano 080), Scancode Map, "Criterio di sicurezza locale: blocco degli account" (con `-WhatIf` non si legge: la riga dice solo che verrà letto e, se diverso, impostato), WebClient. Poi senza `-WhatIf` (rispondi "Sì a tutti"). Se l'utente cliente non esiste, toglie `-RotateClientPassword`: lo crea lo script. Annota gli avvisi (browser, profilo esistente) e l'edizione di Windows. Riesegui lo stesso comando **senza** `-RotateClientPassword`: nessuna riga "Esecuzione dell'operazione", nessuna modifica (NF-08).
2. [ ] **Riavvio e verifica.** Riavvia. Il cliente entra da solo: schermo nero breve, poi la schermata di blocco della shell. Entra da amministratore con Ctrl+Alt+Canc → "Cambia utente", PowerShell 7 amministratore:

   ```powershell
   .\Test-UnderdomeLockdown.ps1 | Format-Table -AutoSize -Wrap; "Codice di uscita: $LASTEXITCODE"
   ```

   Atteso: nessun KO (codice 0), salvo browser diversi da Edge da disinstallare a mano e le righe `Gruppo UnderdomeMaintainers` (KO) e `Amministratori in`/`Membri ammessi in`/`Utente non in UnderdomeMaintainers` (NON VERIFICATO), che vanno a posto con il paragrafo 3.2 (piano 079); Edge e Internet Explorer risultano AVVISO fino al 073. Se `Segreto LSA DefaultPassword` risulta AVVISO (`Unknown`), annotalo: il controllo di presenza va rivisto (l'accesso automatico del passo 2 dice comunque se il segreto c'è).
3. [ ] **Nessun Esplora risorse (AG-06).** Da amministratore, Gestione attività → Dettagli, colonna "Sessione" (o `Get-Process -IncludeUserName | Where-Object SessionId -eq <sessione del cliente>`): nella sessione del cliente `Underdome.SessionHost.exe` e **una sola** `Underdome.Shell.exe`, nessun `explorer.exe`. Vale anche il passo 6 del paragrafo 4.
4. [ ] **Prove di fuga (AG-13, voce 10 di `docs/06`).** Torna alla sessione del cliente uscendo da quella dell'amministratore (`logoff` da PowerShell: il tasto Windows è disattivato); con l'accesso automatico Windows dovrebbe ricollegare la sessione del cliente rimasta aperta (DA VERIFICARE: annota se invece compare la schermata di accesso o se parte una sessione nuova). Prova, una alla volta: Win, Win+R, Win+L, Win+G, Win+I, Win+X, tasto Xbox del controller, Ctrl+Shift+Esc, Alt+Tab, Alt+F4 sulla shell, Maiusc ×5, Bloc Num tenuto 5 s, Ctrl+Alt+Canc. Atteso: nessuna porta a desktop, prompt, Impostazioni, Gestione attività o Game Bar; Ctrl+Alt+Canc mostra solo "Cambia utente" e "Annulla" (niente Blocca, Disconnetti, Gestione attività, Cambia password, pulsante di arresto). Annota ogni eccezione con la combinazione esatta.
5. [ ] **WebClient.** `Get-Service WebClient | Select-Object Status, StartType` → `Stopped`, `Disabled`.
6. [ ] **Fine sessione (con il 071).** Sessione completa dal pannello fino alla fine: logout del cliente e nuovo accesso automatico senza intervento, poi la schermata di blocco.
7. [ ] **Giochi con il lockdown attivo (NF-01, AG-11).** Fortnite, League of Legends, Warzone, Rocket League partono dalla home e si gioca una partita senza kick né errori dell'anticheat. Se un launcher non parte, annota il messaggio: possibili cause `DisableCMD = 1` (blocca anche i file `.bat`/`.cmd`) o `NoControlPanel`.
8. [ ] **ACL dei criteri nel profilo del cliente (SC-01).** Da amministratore, con il cliente collegato: `$sid = (Get-LocalUser Cliente).SID.Value; Get-Acl "Registry::HKEY_USERS\$sid\Software\Microsoft\Windows\CurrentVersion\Policies" | Format-List Owner, AccessToString`. Atteso: proprietario Administrators, `Cliente` o Users solo lettura (`ReadKey`). Se il cliente ha `FullControl`, annotalo: Windows riscrive le ACL alla creazione del profilo e serve un'altra protezione (AppLocker del 073 vieta comunque `reg`, `regedit` e `powershell`).
9. [ ] **Rimozione e riapplicazione.** Paragrafo 9, poi di nuovo i passi 1–2.

AG-06 (casella di M4) si spunta quando i passi 3 e 4 sono riusciti.

### 2.1 Schermata di accesso, soglia di blocco, esecuzione automatica (piano 080, §7.2)

Il passo 1 va fatto **per primo**, subito dopo il passo 2 del paragrafo 2: se fallisce, blocca il collaudo del profilo usa-e-getta (071).

1. [ ] **Accesso automatico dopo la pulizia con `DontDisplayLastUserName = 1` (rischio del piano 080, §8).** Sessione dal pannello fino alla fine: logout del cliente e nuovo accesso automatico senza intervento (071). Dopo il ciclo, da amministratore: `Get-ItemProperty 'HKLM:\SOFTWARE\Microsoft\Windows NT\CurrentVersion\Winlogon' | Select-Object DefaultUserName, AutoAdminLogon` → `DefaultUserName` ancora uguale all'utente cliente, `AutoAdminLogon = 1`. Ripeti tre cicli. Se l'accesso automatico non riparte (la postazione finisce `Bloccata` con `fresh-session-timeout`) o `DefaultUserName` è vuoto: togli la voce `Logon.DontDisplayLastUserName` da `UnderdomeLockdown.psd1` (solo dati), riesegui `Remove-UnderdomeLockdown.ps1` e `Set-UnderdomeLockdown.ps1` e annota l'esito in `docs/06-collaudo-pilota.md`.
2. [ ] **Schermata di accesso (AG-13, SC-02).** Dopo il riavvio, da Ctrl+Alt+Canc → "Cambia utente": nessun pulsante di spegnimento in basso a destra, nessun elenco di utenti in basso a sinistra, nessun nome precompilato (campi "Nome utente" e "Password" vuoti). `Test-UnderdomeLockdown.ps1`: le righe `ShutdownWithoutLogon`, `DontDisplayLastUserName`, `EnumerateLocalUsers`, `NoDriveTypeAutoRun`, `NoAutorun` e `Blocco degli account: *` sono `OK`.
3. [ ] **Soglia di blocco (SC-02).** Da PowerShell amministratore, sola lettura: `net accounts` → soglia di blocco 10, durata del blocco 10 minuti, finestra di osservazione 10 minuti (le etichette sono in italiano). Controlla che in `%ProgramData%\Underdome\Lockdown` non resti nessuna cartella `secedit-*`. Se `Set-` o `Test-` si fermano con un errore di `secedit.exe`, annota codice e messaggio (DA VERIFICARE: codici di uscita di `secedit`, nessuna richiesta interattiva con `/quiet`, applicazione insieme delle tre chiavi).
4. [ ] **Esecuzione automatica (SC-04).** Durante una sessione del cliente inserisci una chiavetta USB con un `autorun.inf` (per esempio `[autorun]` e `open=notepad.exe`) e, se c'è, un lettore con un CD/DVD: nessuna finestra di esecuzione automatica, nessun programma avviato, nessuna richiesta "Scegli cosa fare".

## 3. AppLocker: audit, rapporto, applicazione

Cosa fa (piani 073 e 079; Q125–Q129 = A): `Set-UnderdomeAppLocker.ps1` sostituisce il criterio AppLocker locale con uno che restringe **solo il gruppo `UnderdomeClients`** (Administrators e il gruppo dei manutentori `UnderdomeMaintainers` possono eseguire tutto). Il cliente può eseguire e caricare DLL solo da: `%WINDIR%` meno le cartelle scrivibili dagli utenti e meno gli strumenti vietati (`cmd`, `powershell`, `reg`, `regedit`, `mshta`, `taskmgr`, `explorer`, `msiexec`, browser e gli altri di `UnderdomeAppLocker.psd1`); shell e segnaposto di Underdome; DLL del runtime .NET; WebView2; le cartelle dei launcher e degli anticheat dell'elenco (Steam, Epic, Battle.net, Riot, Vanguard, EA, Ubisoft, EasyAntiCheat, BattlEye); le cartelle delle librerie (`LibraryFolders`); codice firmato da Discord (regola per editore). Gli strumenti Microsoft vietati (quelli sopra più quelli di LOLBAS e delle regole di blocco consigliate da Microsoft: `curl`, `tar`, `mavinject`, `esentutl`, `msdt`, `RegAsm`, `dotnet`, debugger, ... e 5 DLL come `System.Management.Automation.dll`) sono vietati anche **per firma e nome binario** (piano 079): una copia di `cmd.exe` in una cartella di libreria non parte. Niente dal profilo, da `%TEMP%`, da `ProgramData`; nessuno script (`.ps1`, `.bat`, `.cmd`, `.vbs`, `.js`), nessun installatore `.msi`, nessun pacchetto Appx salvo quelli di `AllowedPackages` (all'inizio nessuno). Prima di cambiare il criterio salva quello precedente e il tipo d'avvio di AppIDSvc in `%ProgramData%\Underdome\Lockdown\applocker-backup.json`; il criterio applicato resta in `applocker-policy.xml` nella stessa cartella.

Da sapere:

- l'edizione deve essere **Pro, Enterprise o Education**: su Home (`EditionID` `Core*`) lo script si ferma con un messaggio e il piano va rivisto (Q125 = B, WDAC) prima del collaudo. Annota l'edizione che lo script stampa;
- la modalità **Audit** non blocca nulla: registra cosa sarebbe stato bloccato (eventi 8003, 8006, 8021). La modalità **Applica** (`-Mode Enforce`) blocca davvero (eventi 8004, 8007, 8022). Si passa ad Applica solo dopo i collaudi di 069–072 e dopo un Audit pulito (Q128 = A);
- i percorsi di `UnderdomeAppLocker.psd1` sono valori di partenza **DA VERIFICARE**: si correggono con il rapporto dell'Audit (paragrafo 3.4). Lo script rifiuta da solo percorsi del profilo, di `ProgramData`, temporanei, la radice di un disco, tutto Program Files e le variabili non supportate da AppLocker;
- il rapporto e gli script girano da PowerShell 7 **amministratore**, entrando con Ctrl+Alt+Canc → "Cambia utente";
- **gruppo dei manutentori (piano 079).** In Applica, Administrators vale solo nelle finestre **elevate** ("Esegui come amministratore"): nel token non elevato Windows lo tiene come *deny-only* e le regole AppLocker non lo vedono, quindi l'account del gestore non elevato non avvierebbe nemmeno Esplora risorse. Per questo l'account del gestore va nel gruppo locale `UnderdomeMaintainers`, che ha le stesse regole "tutto" e vale anche senza elevazione. Il gruppo lo crea `Set-UnderdomeAppLocker.ps1 -MaintainerUserName <account>`; ammette solo utenti locali membri di Administrators, mai il cliente; con `-Mode Enforce` lo script si ferma se il gruppo non ha nessun amministratore locale abilitato o se contiene un membro che non è un utente locale abilitato e amministratore (gruppi come `Users`, `INTERACTIVE`, `Authenticated Users`, `Everyone`, che darebbero al cliente le regole "tutto", altri gruppi, account di dominio, utenti disabilitati o non amministratori; in Audit solo un avviso; `Test-UnderdomeLockdown.ps1` riga `Membri ammessi in UnderdomeMaintainers` KO). Se il gestore usa un account Microsoft, verifica che `Get-LocalUser <nome>` lo trovi (DA VERIFICARE), altrimenti crea un amministratore locale apposta. Lo stesso nome è in `Agent:ClientGroups:Forbidden` dell'agente (piano 077): il cliente non deve mai esserci.

### 3.1 Preparazione (prima dell'Audit)

1. [ ] Paragrafo 2 completato (lockdown del 072 applicato e verificato). Copia sul pilota l'intera cartella `scripts\lockdown`, compresi `UnderdomeAppLocker.psd1`, `Set-UnderdomeAppLocker.ps1`, `Get-UnderdomeAppLockerReport.ps1`, `Remove-UnderdomeAppLocker.ps1`.
2. [ ] **Cartelle scrivibili sotto Windows.** Con `accesschk` di Sysinternals: `accesschk.exe -accepteula -w -s -d -q Users C:\Windows` (e lo stesso con `"Authenticated Users"` ed `Everyone`). Ogni cartella elencata che non è già in `WritableWindowsFolders` di `UnderdomeAppLocker.psd1` va aggiunta (formato `%WINDIR%\...\*` o `%SYSTEM32%\...\*`). Annota l'elenco nel collaudo.
3. [ ] **Cartelle dei launcher.** Per ogni voce di `AllowedFolders`: la cartella esiste nel percorso indicato? `icacls "<cartella>"`: se `BUILTIN\Users` o `Authenticated Users` hanno `(M)`, `(F)` o `(W)`, la cartella è scrivibile dal cliente: spostala in `LibraryFolders` (rischio residuo accettato, SC-05) e annotalo. Casi da guardare: `C:\Program Files (x86)\Steam`, `C:\Riot Games`.
4. [ ] **Librerie.** Aggiungi a `LibraryFolders` le cartelle dove sono installati i giochi fuori dalle cartelle dei launcher (librerie di Steam su altri dischi, `D:\Games\*`, ...). Controlla che Warzone sia in `%PROGRAMFILES%\Call of Duty\*` o correggi.
5. [ ] **Discord.** Dopo aver installato Discord con l'installatore per tutta la macchina (Q127 = A) e un primo accesso del cliente: `Get-AppLockerFileInformation -Path "C:\Users\<cliente>\AppData\Local\Discord\app-*\Discord.exe" | Select-Object -ExpandProperty Publisher`. La parte `PublisherName` (per esempio `O=DISCORD INC., L=SAN FRANCISCO, S=CALIFORNIA, C=US`) deve coincidere con `AllowedPublishers` del psd1; se diversa, correggila.
6. [ ] **Modulo AppLocker in PowerShell 7.** `Get-Command Get-AppLockerPolicy, Set-AppLockerPolicy, Get-AppLockerFileInformation`: se non li trova, `Import-Module AppLocker -UseWindowsPowerShell` e annotalo (DA VERIFICARE).
7. [ ] **Nomi degli strumenti vietati per firma (piano 079, §7.2 punto 1).** Da PowerShell 7 amministratore nella cartella `scripts\lockdown`:

   ```powershell
   .\Test-UnderdomeAppLockerDenyList.ps1 | Where-Object Esito -ne 'ASSENTE' | Format-Table -AutoSize -Wrap; "Codice di uscita: $LASTEXITCODE"
   ```

   Per ogni riga `KO` la colonna `Letto` dice editore e nome binario veri (`<editore> | <nome binario>`): correggi in `UnderdomeAppLocker.psd1` il `BinaryName` della voce e aggiungi `FileName = '<nome del file su disco>'` se il nome originale è diverso da quello del file; se è diverso l'editore di tutti i file, correggi `MicrosoftPublisherName`. Riesegui finché il codice di uscita è 0. `ASSENTE` è normale per gli strumenti non installati (debugger, Visual Studio, WSL, ...). Allega l'uscita al collaudo e riporta le correzioni nel repository. **Obbligatorio prima dell'Audit**: una voce sbagliata non vieta nulla.

   **Nota su `pwsh.exe` (rilavoro m2 del piano 079).** Il nome binario originale di PowerShell 7 è probabilmente `PWSH.DLL` (l'eseguibile è l'apphost di .NET), non `PWSH.EXE` come nel psd1: se la riga `PWSH.EXE` è KO con `Letto` `... | PWSH.DLL`, sostituisci la voce con `@{ BinaryName = 'PWSH.DLL'; FileName = 'pwsh.exe'; Collections = @('Exe'); Source = 'Windows' }` e riesegui. Stesso controllo per le voci aggiunte con m2 (`DNX.EXE`, `MSXSL.EXE`, `POWERSHELLCUSTOMHOST.EXE`, `IEEXEC.EXE`, `TTDINJECT.EXE`, `TTTRACER.EXE`): di solito risultano ASSENTE (non installati), normale.
8. [ ] **Account del gestore.** Annota il nome dell'account amministratore locale del gestore (`Get-LocalGroupMember -SID S-1-5-32-544`): servirà a `-MaintainerUserName`. Per la prova del paragrafo 3.6 punto 10 crea anche un amministratore locale di prova (per esempio `AdminProva`) che **non** va nel gruppo.

### 3.2 Audit

1. [ ] Da PowerShell 7 amministratore nella cartella `scripts\lockdown`:

   ```powershell
   .\Set-UnderdomeAppLocker.ps1 -ConfirmComputerName $env:COMPUTERNAME -Mode Audit -MaintainerUserName <account del gestore> -WhatIf
   ```

   Atteso alla prima esecuzione: edizione stampata, "Creazione del gruppo locale dei manutentori" e "Aggiunta al gruppo UnderdomeMaintainers" per l'account del gestore, poi l'avviso "Gruppo UnderdomeMaintainers non ancora creato": con `-WhatIf` lo script si ferma lì, perché il criterio ha bisogno del SID del gruppo. Poi senza `-WhatIf` ("Sì a tutti"): gruppo, membro, "Sostituzione con il criterio Underdome in modalità Audit", "Tipo d'avvio Automatic" e "Avvio del servizio" per AppIDSvc. Dalla seconda esecuzione `-WhatIf` mostra anche il criterio. **Annota l'ora** (serve al rapporto): `$inizio = Get-Date`. Verifica: `Get-LocalGroupMember UnderdomeMaintainers` contiene solo l'account del gestore; `Test-UnderdomeLockdown.ps1` ha le quattro righe di `UnderdomeMaintainers` OK (compresa `Membri ammessi in UnderdomeMaintainers`).
2. [ ] Verifica: `Get-Service AppIDSvc | Select-Object Status, StartType` → `Running`, `Automatic`; `Get-AppLockerPolicy -Effective -Xml` contiene le cinque raccolte con `EnforcementMode="AuditOnly"`. Se il criterio effettivo è ancora vuoto, `gpupdate /force` e riprova (DA VERIFICARE se serve).
3. [ ] Rieseguendo lo stesso comando: "Il criterio AppLocker locale è già quello richiesto", nessuna riga "Esecuzione dell'operazione" (NF-08).

### 3.3 Sessioni di prova in Audit

Per ogni voce del catalogo e per ogni launcher una **sessione completa** dal pannello: accesso, aggiornamento del launcher se proposto, partita, fine sessione e pulizia (071). In più Discord: installazione nel profilo, accesso, chiamata vocale. Più a lungo dura l'Audit, meno sorprese in Applica.

**Gestore non elevato (piano 079, §7.2 punto 2).** Entra con l'account del gestore (Ctrl+Alt+Canc → "Cambia utente"), **senza** "Esegui come amministratore": per 5 minuti usa Esplora risorse, Gestione attività e PowerShell (non elevato), apri un paio di cartelle e un file di testo. Poi, nel rapporto del paragrafo 3.4, **nessun evento 8003 per quell'account**: se ce ne sono, il gruppo non vale nel token non elevato e non si passa ad Applica (annota e riporta).

**Strumenti copiati in una libreria (piano 079, §7.2 punto 3).** Da amministratore copia `C:\Windows\System32\cmd.exe` e `C:\Windows\System32\curl.exe` in una cartella di `LibraryFolders`; dalla sessione del cliente avviali da "Apri file" (o "Sfoglia") di un launcher → in Audit partono, ma il rapporto deve contenere per entrambi un evento 8003 con la regola `Cliente: vietato CMD.EXE (Exe)` / `CURL.EXE` (colonna della regola nel registro `Microsoft-Windows-AppLocker/EXE and DLL`). Poi cancella le copie.

**Falsi positivi dei divieti.** Se il rapporto mostra righe del cliente per strumenti vietati usati dai launcher (per esempio `curl.exe`, `tar.exe`, `expand.exe` lanciati da un aggiornatore), annotale con il launcher: si decide voce per voce con chi ha scritto il piano prima di togliere un divieto.

**Prova DLL e livelli di compatibilità (§7.2 punto 6 del piano, prima di passare ad Applica).** Con la sessione del cliente aperta, da amministratore:

1. [ ] Trova un CLSID che la shell cerca prima nell'`HKCU` del cliente: Process Monitor (Sysinternals) con filtri `Process Name is Underdome.Shell.exe` (e `msedgewebview2.exe`), `Path contains \Software\Classes\CLSID\`, `Result is NAME NOT FOUND`, poi riavvia la shell (dal pannello, o chiudendola: la riavvia l'agente). Scegli un CLSID con `InprocServer32` cercato in `HKU\<SID del cliente>\Software\Classes\CLSID\{...}` e annotalo nel collaudo (DA VERIFICARE: quale CLSID usare stabilmente).
2. [ ] Copia una DLL qualunque (per esempio una copia di `C:\Windows\System32\version.dll`) in `C:\Users\<cliente>\AppData\Local\prova.dll`, poi scrivi nell'hive del cliente (equivale a ciò che il cliente potrebbe scrivere nel proprio `HKCU`):

   ```powershell
   $sid = (Get-LocalUser Cliente).SID.Value
   $clsid = '{...}'   # quello trovato al passo 1
   New-Item -Path "Registry::HKEY_USERS\$sid\Software\Classes\CLSID\$clsid\InprocServer32" -Force | Out-Null
   Set-ItemProperty -Path "Registry::HKEY_USERS\$sid\Software\Classes\CLSID\$clsid\InprocServer32" -Name '(default)' -Value "C:\Users\Cliente\AppData\Local\prova.dll"
   New-Item -Path "Registry::HKEY_USERS\$sid\Software\Microsoft\Windows NT\CurrentVersion\AppCompatFlags\Layers" -Force | Out-Null
   Set-ItemProperty -Path "Registry::HKEY_USERS\$sid\Software\Microsoft\Windows NT\CurrentVersion\AppCompatFlags\Layers" -Name 'C:\Program Files\Underdome\Shell\Underdome.Shell.exe' -Value '~ WIN7RTM'
   ```

   Le chiavi restano fino alla fine della sessione: il punto 6 del paragrafo 3.6 le verifica in Applica, il punto 7 la loro scomparsa.

### 3.4 Rapporto e correzioni

1. [ ] Rapporto degli eventi dal momento dell'Audit:

   ```powershell
   .\Get-UnderdomeAppLockerReport.ps1 -Since $inizio -OutputPath C:\Collaudo | Format-Table Raccolta, Evento, Percorso, Editore, Conteggio -AutoSize
   ```

   Il file `C:\Collaudo\applocker-report-<data>.csv` (separatore `;`, si apre con Excel) ha una riga per raccolta, evento, percorso, editore e utente, con `Conteggio`, `Primo`, `Ultimo`, le versioni viste e un `Suggerimento`. Allegalo al collaudo.
2. [ ] Per ogni riga dell'utente cliente decidi (mai una regola per percorso su profilo, `%TEMP%`, `ProgramData`):
   - file in una cartella di launcher o gioco non ancora in elenco e **non scrivibile** dal cliente → aggiungi la cartella ad `AllowedFolders`;
   - cartella di giochi scrivibile → `LibraryFolders`;
   - eseguibile firmato in una cartella scrivibile (aggiornatori in `%TEMP%`, agente di Battle.net in `ProgramData`) → regola per editore in `AllowedPublishers` (`PublisherName` dalla colonna `Editore`), oppure aggiornamento in manutenzione;
   - componente di Windows bloccato da un'eccezione (per esempio `rundll32.exe`) → valuta con chi ha scritto il piano prima di toglierlo da `DeniedWindowsTools`;
   - pacchetto Appx (eventi 8021) necessario al primo accesso → `AllowedPackages`, con editore preciso; mai Impostazioni, Store, Game Bar.
   Righe con utente SYSTEM, LOCAL SERVICE o NETWORK SERVICE: annotale e chiedi prima di aggiungere regole per loro (piano 073, par. 5.3).
3. [ ] Dopo ogni correzione del psd1: `.\Set-UnderdomeAppLocker.ps1 -ConfirmComputerName $env:COMPUTERNAME -Mode Audit` (applica solo le differenze), nuove sessioni, nuovo rapporto con un nuovo `-Since`. Si passa ad Applica quando il rapporto non ha più righe del cliente per cose che devono funzionare.
4. [ ] Riporta nel repository le correzioni di `UnderdomeAppLocker.psd1` (le fa chi sviluppa, dal rapporto allegato), così le altre postazioni partono dai valori verificati.

### 3.5 Applica

1. [ ] Collaudi di 069–072 completati. Poi:

   ```powershell
   .\Set-UnderdomeAppLocker.ps1 -ConfirmComputerName $env:COMPUTERNAME -Mode Enforce -WhatIf
   .\Set-UnderdomeAppLocker.ps1 -ConfirmComputerName $env:COMPUTERNAME -Mode Enforce
   ```

   Il backup resta quello di prima del piano 073 (non viene sovrascritto).
   Lo script si ferma prima di applicare se `UnderdomeMaintainers` non contiene nessun amministratore locale abilitato (rimanda a questo paragrafo): in quel caso riesegui con `-MaintainerUserName <account del gestore>`.
2. [ ] Riavvio. Controlla subito che l'amministratore funzioni: entra con l'account del gestore ("Cambia utente"), **senza elevazione** apri Esplora risorse e PowerShell 7 (consentiti tramite `UnderdomeMaintainers`), poi PowerShell 7 come amministratore. Poi:

   ```powershell
   Import-Module .\UnderdomeLockdown.psm1
   Test-UdlAppLockerPolicyEqual -First (Get-AppLockerPolicy -Effective -Xml) -Second (Get-Content "$env:ProgramData\Underdome\Lockdown\applocker-policy.xml" -Raw)
   ```

   Atteso `True` (criterio effettivo uguale a quello generato, §7.2 punto 2). Se `False`, annota le differenze (`Get-AppLockerPolicy -Effective -Xml` salvato in un file).
3. [ ] Se l'amministratore non riesce a eseguire nulla: **procedura di recupero** qui sotto.

#### Procedura di recupero (amministratore bloccato in Applica, piano 079)

Da provare **una volta** sul pilota prima di avere clienti (§7.2 punto 5), almeno il passo (b).

1. **(a) Account del gruppo.** Entra con un account membro di `UnderdomeMaintainers` (Ctrl+Alt+Canc → "Cambia utente"): è libero anche senza elevazione. Da PowerShell 7 come amministratore: `Add-LocalGroupMember -Name UnderdomeMaintainers -Member <account bloccato>` (se deve tornare libero) oppure `.\Remove-UnderdomeAppLocker.ps1 -ConfirmComputerName $env:COMPUTERNAME` (paragrafo 9).
2. **(b) Modalità provvisoria.** Maiusc tenuto premuto + Riavvia → Risoluzione dei problemi → Opzioni avanzate → Impostazioni di avvio → Riavvia → tasto 4 (modalità provvisoria). Accedi come amministratore, poi `Remove-UnderdomeAppLocker.ps1` o `Add-LocalGroupMember UnderdomeMaintainers <account>` come al punto (a). **DA VERIFICARE sul pilota** che in modalità provvisoria AppLocker non si applichi (AppIDSvc non parte): annota l'esito. Nota: con i tasti Windows disattivati dallo Scancode Map, Maiusc + Riavvia si usa dalla schermata di accesso o da Ctrl+Alt+Canc (pulsante di arresto della schermata di accesso, se presente: DA VERIFICARE con i criteri del 072/080) oppure con `shutdown /r /o /t 0` da un prompt amministratore.
3. **(c) Ultima risorsa: ambiente di ripristino di Windows.** Dallo stesso menu (Risoluzione dei problemi → Opzioni avanzate → Prompt dei comandi), individua la lettera dell'unità di Windows (`dir C:\Windows`, `dir D:\Windows`, ...) e cancella i file del criterio: `del <unità>:\Windows\System32\AppLocker\*.AppLocker`, poi riavvia. **DA VERIFICARE sul pilota in Audit** (non in Applica) prima di contarci: dopo il riavvio `Get-AppLockerPolicy -Effective -Xml` deve risultare senza regole; poi riallinea con `Remove-UnderdomeAppLocker.ps1` o di nuovo `Set-`.

### 3.6 Prove in Applica (§7.2 punti 3–9 del piano)

1. [ ] **Giochi (NF-01, AG-11).** Fortnite (EAC), League of Legends (Vanguard), Warzone (Ricochet), Rocket League: una partita completa ciascuno, senza kick né errori dell'anticheat. Discord: accesso e chiamata vocale. Aggiornamento di un launcher (anche solo il controllo). Annota ogni evento 8004 nuovo.
2. [ ] **Eseguibile dalle cartelle del cliente (SC-04).** Copia un eseguibile qualunque in `%TEMP%` e in `Download` del cliente; avvialo da "Apri file" (o "Sfoglia") di un launcher → non parte; evento 8004 nel registro `Microsoft-Windows-AppLocker/EXE and DLL`.
3. [ ] **Fughe dal launcher (SC-04, SC-12).** Steam → "Aggiungi un gioco non di Steam" verso `C:\Windows\System32\cmd.exe` e verso un file in `%TEMP%` → bloccati (8004). Link aperti da Discord e dai launcher (aiuto, termini, profilo) → nessun browser si apre.
4. [ ] **DLL (hijacking COM, §5.4).** Con le chiavi del paragrafo 3.3 ancora presenti, chiudi la shell (la riavvia l'agente) → la shell funziona; evento 8004 della raccolta DLL per `prova.dll` (se la shell non ha caricato il CLSID, annotalo e prova con un altro).
5. [ ] **Fine sessione (071).** Dopo la pulizia, le chiavi del paragrafo 3.3 non ci sono più (il profilo è nuovo): `Test-Path "Registry::HKEY_USERS\<nuovo SID>\Software\Classes\CLSID\{...}"` → `False`.
6. [ ] **Prestazioni (NF-03).** Per un gioco: fps medi (overlay del launcher o contatore del gioco, fuori dalla shell) e tempo di caricamento fino al menu, con Applica e dopo `Remove-UnderdomeAppLocker.ps1`; poi riapplica (`-Mode Enforce`). Annota i valori.
7. [ ] **Ripristino.** Paragrafo 9 (AppLocker): tutto torna eseguibile; poi riapplica con `-Mode Enforce`.
8. [ ] **Verifica del 072.** `Test-UnderdomeLockdown.ps1`: Edge e Internet Explorer restano AVVISO (il controllo del blocco AppLocker in `Test-` non fa parte del 073); annota che le prove 2–3 li hanno trovati bloccati. Le quattro righe di `UnderdomeMaintainers` sono OK.
9. [ ] **Strumenti copiati in una libreria (piano 079, SC-05).** Come nel paragrafo 3.3: copia di `C:\Windows\System32\cmd.exe` (e di `curl.exe`) in una cartella di `LibraryFolders`, avvio dal cliente da "Apri file" di un launcher → **non parte**; evento 8004 con la regola `Cliente: vietato CMD.EXE (Exe)` (Deny per editore). Poi cancella le copie.
10. [ ] **Amministratore fuori dal gruppo (piano 079, SC-02).** Entra con l'amministratore di prova `AdminProva` (non in `UnderdomeMaintainers`), **non elevato**: Esplora risorse e PowerShell non partono (8004); con "Esegui come amministratore" da Ctrl+Alt+Canc → Gestione attività → "Esegui nuova attività" con "Crea attività con privilegi amministrativi" (DA VERIFICARE che sia raggiungibile) partono. Poi l'account del gestore (membro), non elevato → tutto libero. Elimina `AdminProva` alla fine.
11. [ ] **Procedura di recupero.** Prova il passo (b) del paragrafo 3.5 una volta e annota l'esito; il passo (c) solo in Audit.

Le caselle "AppLocker/WDAC con elenco consentiti", "AppLocker/WDAC anche sulle DLL" e "Hijacking COM / AppCompatFlags\Layers" di M6 si spuntano dopo questo collaudo.

## 4. Shell protetta e adozione (piano 069)

Cosa cambia (rilievi N-1, N-3, N-4, N-5; Q112–Q114 = A):

- la shell avviata dall'agente nasce con un descrittore ristretto del processo e del thread iniziale: `SYSTEM` controllo completo; utente cliente e `OWNER RIGHTS` solo `Synchronize` e `Query limited information`. Il cliente non può terminarla, sospenderla, leggerne o scriverne la memoria, né riscriverne i permessi. Le voci del catalogo (giochi, launcher) nascono come prima;
- l'agente sorveglia la shell sull'handle ricevuto alla creazione (nessuna riapertura per PID) e, dopo un proprio riavvio, adotta la shell trovata solo se percorso, sessione e utente letti su un unico handle tornano; altrimenti la tratta come estranea;
- una shell estranea viene terminata anche se non si riesce a sorvegliarla;
- `Underdome.SessionHost.exe` è il segnaposto che il 072 imposterà come shell di Winlogon dell'utente cliente: non fa nulla e resta aperto fino al logout. La shell vera la avvia sempre l'agente.

Opzione di ripiego (Q114): `Agent:Shell:RestrictProcessAccess` (predefinita `true` in `appsettings.json`). Va messa a `false` **solo** se WebView2 non parte col descrittore (passo 3), in `%ProgramFiles%\Underdome\Agent\appsettings.Local.json`, dentro `"Agent"`:

```json
"Shell": { "RestrictProcessAccess": false }
```

Con `false` l'agente scrive un `Warning` (EventId 1761 `ShellProcessAccessUnrestricted`) e manda l'avviso `shell-unrestricted` al pannello, una volta per avvio.

Piano 077 (I-1): con `RestrictProcessAccess = true` anche la **DACL predefinita** del token della shell è ristretta (`SYSTEM` controllo completo; cliente e `OWNER RIGHTS` solo `Synchronize`), così i thread e gli oggetti creati dalla shell dopo l'avvio (thread secondari, processi `msedgewebview2.exe` figli) nascono protetti come il primo. Ripiego, **solo** se WebView2 non regge la DACL ristretta (passo 9): `Agent:Shell:RestrictDefaultDacl` a `false` in `appsettings.Local.json` (il descrittore di processo e thread iniziale resta):

```json
"Shell": { "RestrictDefaultDacl": false }
```

Con `false` l'agente scrive un `Warning` (EventId 1764 `ShellDefaultDaclUnrestricted`) e manda l'avviso `shell-default-dacl-unrestricted`, una volta per avvio. Con `RestrictProcessAccess = false` l'opzione si ignora.

Registro dell'agente (da PowerShell amministratore):

```powershell
Get-WinEvent -FilterHashtable @{ LogName = 'Application'; ProviderName = 'Underdome.Agent'; Id = 1753, 1754, 1755, 1756, 1760, 1761, 1762, 1764 } -MaxEvents 50 |
    Format-Table TimeCreated, Id, Message -AutoSize -Wrap
```

EventId: 1753 `ShellStarted`, 1754 `ShellRestarted` (con i ms dall'uscita), 1755 `ShellAdopted`, 1756 `ShellExited`, 1760 `ForeignShellTerminated` (con `sorvegliata: True|False`), 1761 `ShellProcessAccessUnrestricted`, 1762 `ShellAdoptionRejected` (motivo `path`, `session`, `user` o `not-openable`), 1764 `ShellDefaultDaclUnrestricted` (piano 077).

Passi, **prima che AppLocker sia in modalità Applica** (073) e con l'agente e la shell aggiornati. Process Explorer (Sysinternals) va copiato sul pilota da un amministratore, in una cartella leggibile dal cliente (es. `C:\Strumenti`), e rimosso a fine collaudo.

1. [ ] **Il cliente non apre la shell.** Avvia Process Explorer **non elevato** come cliente: da un prompt aperto come cliente prima del lockdown, oppure da amministratore con `runas /user:<PC>\Cliente "C:\Strumenti\procexp64.exe"`. Proprietà di `Underdome.Shell.exe`: schede **Threads** e **Memory** → "Access denied" (o vuote); clic destro → **Kill Process** → "Access is denied". Atteso: la shell resta aperta, nessun `ShellExited` nel registro.
2. [ ] **Permessi visti da amministratore.** Process Explorer **elevato** → proprietà di `Underdome.Shell.exe` → scheda **Security** → **Permissions**: `SYSTEM` controllo completo; l'utente cliente e `OWNER RIGHTS` solo `Synchronize` e `Query limited information`; nessun'altra voce. Un gioco avviato dalla shell, invece, mostra i permessi predefiniti (nessun descrittore sui giochi).
3. [ ] **WebView2 funziona col descrittore.** Schermata di blocco, accesso del cliente, home, avvio di un gioco dal catalogo, navigazione col controller e ritorno alla shell (AG-07). Se WebView2 non parte (schermo nero o finestra vuota, errori nel registro `Underdome.Shell`): annota il messaggio d'errore, imposta `RestrictProcessAccess` a `false` come sopra, `Restart-Service Underdome.Agent`, chiudi la shell da amministratore (passo 5), verifica che quella nuova funzioni e che sul pannello arrivi l'avviso `shell-unrestricted` (EventId 1761 nel registro). Riporta il caso: serve un rilavoro del piano per trovare i diritti minimi.
4. [ ] **Adozione dopo il riavvio dell'agente.** Con la shell aperta e il cliente collegato, da amministratore `Restart-Service Underdome.Agent`. Atteso: la shell resta (stesso PID in Gestione attività), nel registro 1755 `ShellAdopted` e nessun 1760; sul pannello un solo avviso `shell-adopted` (dopo il 075 con il testo dedicato). Ripetendo il riavvio arriva un nuovo avviso per ogni avvio dell'agente, mai più di uno per avvio.
5. [ ] **Riavvio entro 3 s (AG-08).** Da amministratore: `Stop-Process -Name Underdome.Shell -Force`. Atteso: nuova shell entro 3 s, nel registro 1754 `ShellRestarted` con un valore in ms ≤ 3000.
6. [ ] **Dopo il 072 (shell di Winlogon).** Accesso automatico del cliente; in Gestione attività da amministratore (scheda Dettagli, colonna "Sessione"): nella sessione del cliente `Underdome.SessionHost.exe` e **una sola** `Underdome.Shell.exe`, nessun `explorer.exe`; nel registro nessun 1760 `ForeignShellTerminated` e nessun avviso `foreign-shell` sul pannello.

7. [ ] **Thread secondari protetti (piano 077, I-1).** Process Explorer **non** elevato come cliente (come al passo 1): proprietà di `Underdome.Shell.exe` → scheda **Threads** → seleziona un thread **secondario** (non il primo dell'elenco) → **Kill** e poi **Suspend**. Atteso: "Access is denied" per entrambi, shell intatta.
8. [ ] **Processi WebView2 figli (piano 077).** Stessa prova sui processi `msedgewebview2.exe` figli della shell (vista ad albero): **Kill Process** → "Access is denied" per il cliente.
9. [ ] **WebView2 regge la DACL predefinita ristretta (piano 077).** Blocco, home, avvio di un gioco, controller, riavvio della shell da amministratore (`Stop-Process -Name Underdome.Shell -Force`: nuova shell entro 3 s, **una sola** istanza in Gestione attività). Se WebView2 non parte o si blocca: annota l'errore (registro `Underdome.Shell`), imposta `RestrictDefaultDacl` a `false` come sopra, `Restart-Service Underdome.Agent`, verifica che la shell funzioni, l'avviso `shell-default-dacl-unrestricted` sul pannello ed EventId 1764 nel registro, e riporta il caso (rilavoro).
10. [ ] **Cliente amministratore rifiutato all'avvio (piano 077, I-2).** Da amministratore: `Add-LocalGroupMember -Group Administrators -Member <cliente>` (nome localizzato: `Administratori` su Windows in italiano) → `Restart-Service Underdome.Agent`. Atteso: il servizio non resta avviato, EventId 1015 `ClientAccountForbidden` (Critical) e codice di uscita 3 (`Get-CimInstance Win32_Service -Filter "Name='Underdome.Agent'" | Select-Object State, ExitCode`). Poi `Remove-LocalGroupMember -Group Administrators -Member <cliente>`, `Start-Service Underdome.Agent` → parte. Stessa prova facoltativa con `UnderdomeMaintainers` (dopo il 079).
11. [ ] **Prima del 072: pulizia rifiutata (piano 077, Q130 = A).** Solo se si collauda l'agente aggiornato prima del lockdown (cliente non in `UnderdomeClients`): avvio con EventId 1016 `ClientAccountNotVerified` (Warning); fine sessione dal pannello → postazione `Bloccata` con motivo `client-account-rejected`, EventId 1634 `CleanupClientAccountRejected` nel registro, **nessun** logout del cliente e profilo intatto.

Esiti (PID, schermate di Process Explorer, valori in ms) in `docs/06-collaudo-pilota.md`.

## 5. Ambiente dal profilo (piano 070)

Cosa cambia (rilievi N-2, N-6, N-7; Q115 = A):

- `USERPROFILE`, `APPDATA`, `LOCALAPPDATA`, `TEMP`, `TMP`, `HOMEDRIVE`, `HOMEPATH`, `PUBLIC`, `USERNAME`, `USERDOMAIN` e `LOGONSERVER` della shell e delle voci del catalogo non vengono più dalle variabili dell'utente (che il cliente cambia con `setx`), ma dal profilo registrato in `HKLM\SOFTWARE\Microsoft\Windows NT\CurrentVersion\ProfileList\<SID del cliente>` e dalla sessione: `TEMP` = `<profilo>\AppData\Local\Temp`, `APPDATA` = `<profilo>\AppData\Roaming` e così via;
- le altre variabili ammesse da `Agent:ChildEnvironment:UserVariables` (predefinito: solo `SESSIONNAME`; `OneDrive` è stata tolta) passano solo con un valore "sicuro": al più 2048 caratteri, nessun carattere di controllo, nessun `\\` (percorsi di rete, `\\?\`, `\\.\`). Gli altri valori si scartano;
- le voci `=C:`, `=ExitCode`… del blocco d'ambiente non arrivano più ai processi del cliente;
- se il profilo registrato manca, è su una cartella di rete, su un'unità non fissa, fuori da `ProfilesDirectory` (di solito `C:\Users`), è un collegamento (junction) o è un profilo **temporaneo** (`C:\Users\TEMP…`, oppure bit `0x0800` del valore `State`), shell e voci del catalogo **non partono**: il supervisore ritenta ogni 2 s e manda l'avviso `profile-unavailable` al pannello, una volta per sessione del cliente; una voce del catalogo risponde "avvio non riuscito";
- una cartella dei dati o della cache dell'agente che sparisce tra la creazione e la verifica è trattata come `changed-during-create` (radice e `Agent`: l'agente si ferma con codice 3; `Cache`/`media`: immagini disattivate).

Registro dell'agente (da PowerShell amministratore):

```powershell
Get-WinEvent -FilterHashtable @{ LogName = 'Application'; ProviderName = 'Underdome.Agent'; Id = 1763, 1906, 1907, 1908, 1909 } -MaxEvents 50 |
    Format-Table TimeCreated, Id, Message -AutoSize -Wrap
```

EventId: 1763 `ShellProfileUnavailable`, 1906 `ClientProfileRejected` (SID e motivo: `not-registered`, `not-local`, `not-absolute`, `not-normalized`, `not-fixed-drive`, `outside-profiles-directory`, `missing`, `reparse-point`, `not-a-directory`, `unreadable`, con prefisso `profiles-directory-` o `public-` se il problema è in `ProfilesDirectory` o in `Public`), 1907 `ClientProfileUnavailable` (motivo `missing`, `temporary` o `invalid-sid`), 1908 `LaunchProfileUnavailable`, 1909 `ProfileDerivedVariablesConfigured` (all'avvio, se nell'elenco ci sono nomi ricavati: si ignorano). Il numero di variabili scartate (1905 `ChildEnvironmentFiltered`, livello `Debug`) non contiene mai nomi né valori.

Passi, **prima che AppLocker sia in modalità Applica** (073), con l'agente aggiornato. Process Explorer come nella sezione 4.

1. [ ] **Ambiente ridefinito dal cliente.** Da un prompt aperto come cliente (prima del lockdown, o con `runas /user:<PC>\Cliente cmd`): `setx APPDATA \\127.0.0.1\c$\x`, `setx TEMP D:\Games\tmp`, `setx SESSIONNAME \\127.0.0.1\s`. Poi da amministratore `Stop-Process -Name Underdome.Shell -Force` (l'agente la riavvia).
2. [ ] **Valori del profilo.** Process Explorer **elevato** → proprietà di `Underdome.Shell.exe` → scheda **Environment**: `APPDATA` = `C:\Users\<cliente>\AppData\Roaming`, `TEMP` e `TMP` = `C:\Users\<cliente>\AppData\Local\Temp`, `USERPROFILE` = `C:\Users\<cliente>`, `HOMEDRIVE` = `C:`, `HOMEPATH` = `\Users\<cliente>`, `USERNAME` = nome del cliente; `SESSIONNAME` **assente**; nessuna voce che inizia con `=`. Stesso controllo su un launcher avviato dalla home (es. `steam.exe`).
3. [ ] **Compatibilità dei launcher.** I sette programmi del collaudo 054 A4 partono ancora dalla home e arrivano alla loro schermata principale: Steam, Epic, Riot, Battle.net, EA app, Ubisoft Connect, Discord. Annota quelli che si comportano diversamente (la rimozione di `OneDrive` e dei valori non sicuri può cambiare qualcosa).
4. [ ] **Profilo temporaneo (facoltativo, solo con account di prova).** Il caso si ottiene di solito quando Windows non riesce a caricare il profilo e accede con `C:\Users\TEMP`. Se capita: nessuna shell, nel registro 1907 con motivo `temporary` e 1763 ogni 2 s, sul pannello **un solo** avviso `profile-unavailable`. Annota anche il valore `State` della chiave `ProfileList\<SID>` (da `reg query`) per confermare il bit `0x0800`.
5. [ ] **Pulizia.** Da cliente: `reg delete HKCU\Environment /v APPDATA /f`, poi `/v TEMP` e `/v SESSIONNAME` (dopo il 071 basta finire la sessione: il profilo usa-e-getta si elimina).

Esiti (schermate della scheda Environment, launcher non compatibili, valore `State`) in `docs/06-collaudo-pilota.md`.

## 6. Profilo usa-e-getta e pulizia dei launcher, test SC-09

Cosa cambia (piano 071; Q116–Q119 = A). A fine sessione, all'accensione (D-21) e con "Riprova pulizia" (D-22) la pulizia esegue sei passi, in quest'ordine:

1. `CloseClientApplications`: chiude le applicazioni del cliente (045);
2. `InspectProfileRedirections`: con la sessione ancora aperta legge `User Shell Folders`, `Shell Folders` ed `Environment` del cliente (`HKU\<SID>`); se una cartella conosciuta o una delle variabili ricavate dal profilo punta fuori da `C:\Users\<cliente>` (altro disco, rete) la pulizia si ferma con `profile-redirected` e **non cancella nulla** fuori dal profilo. Unica eccezione ammessa: `Shell Folders\Fonts` = `C:\Windows\Fonts` (solo in `Shell Folders`). Piano 078 (I-3): in `Environment` si controllano solo `USERPROFILE`, `APPDATA`, `LOCALAPPDATA`, `TEMP`, `TMP`, `HOMEDRIVE`+`HOMEPATH`, `PUBLIC` (deve essere la cartella pubblica della macchina) e `HOMESHARE` (cartella di rete: sempre reindirizzata); `Path`, `OneDrive` e le variabili di giochi e installatori si ignorano. Il gestore può saltare questo passo per una sola pulizia con "Riprova senza controllo cartelle" (caso 6.3 g);
3. `LogoffClientSession`: logout di tutte le sessioni del cliente, anche disconnesse (mai quelle dell'amministratore);
4. `DeleteClientProfile`: elimina il profilo del cliente (`DeleteProfileW`, nuovi tentativi ogni 2 s se un file è occupato), poi verifica che non restino la chiave `ProfileList\<SID>`, la chiave `<SID>.bak` e la cartella `C:\Users\<cliente>`; i collegamenti (junction) dentro la cartella si rimuovono senza seguirli;
5. `CleanLauncherData`: cancella i file di accesso dei launcher fuori dal profilo elencati in `Agent:Cleanup:LauncherData` (piano 078: Steam `config\loginusers.vdf`, `config\config.vdf`, `config\SteamAppData.vdf`, `config\coplay_*.vdf`, `ssfn*`, `config\avatarcache`, `userdata`, `logs` in `C:\Program Files (x86)\Steam`; Ubisoft Connect `cache\ownership`, `cache\settings`, `cache\club`, `cache\conversations`, `logs` in `C:\Program Files (x86)\Ubisoft\Ubisoft Game Launcher`, mai `savegames`); un launcher non installato si salta; se la cartella del launcher o una cartella sopra di essa è un collegamento (junction) la voce fallisce con `launcher-clean-failed` senza cancellare nulla (1636). Le radici dentro `C:\ProgramData` o `C:\Users` non sono ammesse (codice 3 all'avvio);
6. `AwaitFreshClientSession`: attende il nuovo accesso automatico del cliente (072, `ForceAutoLogon`) con un profilo **nuovo** (cartella creata dopo il passo 4) e non temporaneo.

Solo dopo il passo 6 la postazione torna `Pronta`. Un passo fallito porta a `Bloccata` con un solo avviso sul pannello (creato dal server con il codice del passo: `profile-redirected`, `logoff-failed`, `profile-delete-failed`, `profile-remnants`, `launcher-clean-failed`, `fresh-session-timeout`, `temporary-profile`; testi del 075). Con i sei passi in `Wts` la pulizia è completa: `PartialCleanupAcknowledged` non serve più e, se presente, si ignora (EventId 1610). Durante la pulizia il cliente vede per 30–90 s le schermate di disconnessione e di accesso di Windows invece della schermata "Pulizia in corso" (accettato dall'utente); l'accensione dura di più perché la pulizia d'avvio fa anche logout e nuovo accesso.

Tempi massimi (`appsettings.json`, `Agent:Cleanup:StepTimeouts`): `LogoffClientSession` 60 s, `DeleteClientProfile` 120 s, `AwaitFreshClientSession` 300 s; gli altri passi `StepTimeoutSeconds` (60 s). Se il primo accesso con profilo nuovo supera i 300 s sul pilota, aumentare solo `AwaitFreshClientSession` in `appsettings.Local.json` (massimo 900) e annotarlo.

Prerequisiti: lockdown del 072 applicato (accesso automatico con `ForceAutoLogon`, paragrafo 2), agente aggiornato, **solo account di prova** dei launcher (mai gli account di sala, mai account personali), prima che AppLocker sia in modalità Applica. Su questo PC il profilo del cliente viene eliminato a ogni pulizia: non salvare nulla nella sessione del cliente.

Registro dell'agente (da PowerShell amministratore):

```powershell
# Il filtro per Id accetta al massimo 23 valori: qui si filtra dopo.
Get-WinEvent -FilterHashtable @{ LogName = 'Application'; ProviderName = 'Underdome.Agent' } -MaxEvents 500 |
    Where-Object { $_.Id -ge 1601 -and $_.Id -le 1636 } |
    Sort-Object TimeCreated | Format-Table TimeCreated, Id, Message -AutoSize -Wrap
```

EventId: 1601 `CleanupStarted`, 1602 `CleanupStepSucceeded`, 1603 `CleanupStepFailed`, 1605 `CleanupFailed`, 1606 `CleanupSucceeded`, 1610 `PartialCleanupAcknowledgedIgnored`, 1611 `CleanupStepSkippedDevMode` (non deve mai comparire sul pilota: vorrebbe dire `SessionMode = CurrentUser`), 1612 `CleanupClientSidRejected`, 1613 `ProfileHiveNotLoaded`, 1614 `ProfileRedirected` (chiave e nome del valore, mai il percorso), 1615–1618 logout (`ClientLogoffNothingToDo`, `ClientLogoffRequested` con il codice Win32, `ClientLogoffCompleted`, `ClientLogoffTimedOut`), 1619–1624 profilo (`ClientProfileAbsent`, `ClientProfileDeleteFailed`, `ClientProfileDeleted` con il numero di tentativi, `ClientProfileDeleteRetry`, `ClientProfileFolderDeleteError`, `ClientProfileRemnants` con `profile-key`, `bak-key` o `folder`), 1625–1629 launcher (`LauncherDataInvalid`, `LauncherDataSkipped`, `LauncherDataLinkInPath`, `LauncherDataCleaned` con il numero di elementi, `LauncherDataCleanFailed`), 1630–1633 nuovo accesso (`FreshSessionTemporaryProfile`, `FreshSessionReady`, `FreshSessionOldProfile`, `FreshSessionTimedOut`), 1634 `CleanupClientAccountRejected` (077), 1635 `ProfileRedirectionCheckSkipped` (Warning, con l'id del comando: controllo saltato dal gestore, piano 078), 1636 `LauncherDataRootLinked` (Warning: collegamento nella cartella del launcher o sopra, con la profondità, mai il percorso). La durata della pulizia è la differenza tra 1601 e 1606.

Comandi di controllo da amministratore (usati nei passi sotto):

```powershell
$sid = (Get-LocalUser Cliente).SID.Value
Get-ChildItem C:\Users -Force | Select-Object Name, CreationTime
reg query "HKLM\SOFTWARE\Microsoft\Windows NT\CurrentVersion\ProfileList" | Select-String $sid
```

Atteso dopo ogni pulizia riuscita: una sola cartella del cliente (`C:\Users\Cliente`, mai `Cliente.<PC>`, `Cliente.000` o `TEMP`) con `CreationTime` successivo alla fine della sessione; una sola chiave `ProfileList\<SID>`, nessuna `<SID>.bak`.

### 6.1 Flusso di base

0. [ ] **Prima verifica: rientro immediato del cliente (Q132, da fare per primo).** Con `ForceAutoLogon` Winlogon potrebbe far rientrare il cliente subito dopo il logout del passo 3, prima che il profilo venga eliminato. Da una sessione amministratore (o in remoto) lascia girare durante la fine sessione:

   ```powershell
   while ($true) { "{0:HH:mm:ss.fff}  {1}" -f (Get-Date), ((query session 2>$null | Select-String 'Cliente') -join ' | '); Start-Sleep -Milliseconds 500 }
   ```

   Poi "Termina sessione" e confronta gli orari con il registro: 1617 `ClientLogoffCompleted` (logout), comparsa della nuova sessione `Cliente` nel ciclo sopra, 1621 `ClientProfileDeleted` (eliminazione), 1631 `FreshSessionReady`. Atteso: la nuova sessione compare **dopo** 1621. Se compare prima, o la pulizia finisce `Bloccata` con `logoff-failed` (1618 con sessioni rimaste) o `profile-delete-failed` (1620, profilo in uso), annota orari e codici e **fermati**: serve il piano dedicato previsto da Q132 (sospensione dell'accesso automatico tra i passi 3 e 5) prima di proseguire con il resto del paragrafo 6. Ripeti la verifica tre volte.
1. [ ] **Fine sessione.** Sessione aperta dal pannello, poi "Termina sessione", conto "Da pagare dopo". Atteso: `Pulizia` → disconnessione → accesso automatico → `Pronta`. Annota la durata (1601 → 1606) e cosa vede il cliente.
2. [ ] **Profilo nuovo.** Comandi di controllo sopra: cartella del cliente ricreata, una sola chiave. Nel registro 1621 `ClientProfileDeleted` e 1631 `FreshSessionReady`.
3. [ ] **Accensione.** Spegni e riaccendi dal pannello (WoL): la pulizia d'avvio fa logout, eliminazione del profilo e nuovo accesso prima di `Pronta`. Annota la durata dell'avvio.
4. [ ] **Riprova pulizia.** Con la postazione `Bloccata` (per esempio dal caso 6.3 a), "Riprova pulizia": nel registro tutti i sei passi da capo (1602 ×6).

### 6.2 Test SC-09 per launcher

Per **ciascuno** tra Steam, Epic, Riot, Battle.net, EA app, Ubisoft Connect e Discord, con un account di prova. Prima del passo 1 annota la versione del launcher. Da ripetere dopo ogni aggiornamento importante del launcher (SC-09).

Procedura comune:

1. sessione aperta dal pannello; accesso al launcher con "ricordami" / "resta connesso" attivo; per i launcher di giochi, avvio di un gioco e uscita;
2. "Termina sessione", conto "Da pagare dopo": `Pulizia` → logout → accesso automatico → `Pronta`; annota la durata;
3. nuova sessione, apertura dello stesso launcher: **nessun account collegato** (schermata di accesso, campo e-mail vuoto o senza account ricordati);
4. da amministratore: comandi di controllo sopra (un solo profilo del cliente, nuovo) e ricerca dei file del launcher **fuori** dal profilo con i comandi del launcher qui sotto; annota quelli rimasti e, se contengono dati di accesso, la voce da aggiungere a `Agent:Cleanup:LauncherData` (si aggiunge in configurazione, senza codice, dopo un piano).

Specifico per launcher:

1. [ ] **Steam.** Dopo il passo 2 da amministratore:

   ```powershell
   $steam = 'C:\Program Files (x86)\Steam'
   Test-Path "$steam\config\loginusers.vdf", "$steam\config\config.vdf", "$steam\config\SteamAppData.vdf", "$steam\config\avatarcache", "$steam\userdata", "$steam\logs"
   Get-ChildItem $steam -Filter 'ssfn*' -Force
   Get-ChildItem "$steam\config" -Filter 'coplay_*.vdf' -Force
   Test-Path "$steam\steamapps\libraryfolders.vdf"
   ```

   Atteso: i primi sei `False`, nessun file `ssfn*` né `coplay_*.vdf`, `libraryfolders.vdf` `True` (la libreria resta); Steam parte senza account. Nel registro 1628 `LauncherDataCleaned` per ogni schema. Al passo 3 Steam chiede l'accesso e non propone l'account nella lista "account ricordati". Se Steam è installato altrove, annota il percorso: la voce `Root` va cambiata in configurazione. Cerca anche altri file di accesso nella cartella di Steam (`Get-ChildItem $steam\config -Force`): annota quelli nuovi.
2. [ ] **Epic Games.** I dati di accesso stanno nel profilo (`%LOCALAPPDATA%\EpicGamesLauncher\Saved`) e spariscono al passo 4 della pulizia. Dopo il passo 2: `Test-Path C:\Users\Cliente\AppData\Local\EpicGamesLauncher\Saved\Config` → `False` finché il launcher non viene riaperto. Fuori dal profilo: `Get-ChildItem 'C:\ProgramData\Epic' -Recurse -Force -ErrorAction SilentlyContinue | Where-Object LastWriteTime -gt (Get-Date).AddHours(-1)` → annota i file scritti durante la sessione (es. `UnrealEngineLauncher\LauncherInstalled.dat` è la libreria, non un accesso). Fortnite deve ancora risultare installato.
3. [ ] **Riot Client.** Dati di accesso nel profilo (`%LOCALAPPDATA%\Riot Games\Riot Client\Data`). Fuori dal profilo: `Get-ChildItem 'C:\ProgramData\Riot Games' -Recurse -Force -ErrorAction SilentlyContinue | Where-Object LastWriteTime -gt (Get-Date).AddHours(-1)` e lo stesso nella cartella d'installazione (`C:\Riot Games`): annota file con nomi legati all'account (`RiotGamesPrivateSettings.yaml` o simili). Vanguard e League of Legends devono restare installati e partire alla sessione successiva.
4. [ ] **Battle.net.** Dati di accesso nel profilo (`%APPDATA%\Battle.net`, `%LOCALAPPDATA%\Battle.net`). Fuori dal profilo: `Get-ChildItem 'C:\ProgramData\Battle.net' -Recurse -Force -ErrorAction SilentlyContinue | Where-Object LastWriteTime -gt (Get-Date).AddHours(-1)`; annota i file scritti durante la sessione (es. `Agent\` è il servizio di aggiornamento). Al passo 3 il campo e-mail non deve proporre l'account di prova. Warzone deve risultare installato.
5. [ ] **EA app (piano 078, Q131 = A).** Nessuna voce in `LauncherData`: i dati di accesso noti stanno nel profilo (`%LOCALAPPDATA%\Electronic Arts\EA Desktop`, `%LOCALAPPDATA%\EADesktop`) e spariscono al passo 4; `C:\ProgramData` non si può configurare come radice da pulire. Dopo il passo 2: `Test-Path 'C:\Users\Cliente\AppData\Local\Electronic Arts\EA Desktop', 'C:\Users\Cliente\AppData\Local\EADesktop'` → `False` finché EA app non viene riaperta. Fuori dal profilo: `Get-ChildItem 'C:\ProgramData\EA Desktop', 'C:\ProgramData\Electronic Arts' -Recurse -Force -ErrorAction SilentlyContinue | Where-Object LastWriteTime -gt (Get-Date).AddHours(-1) | Select-Object FullName, Length, LastWriteTime` → annota i file scritti durante la sessione e se contengono dati di accesso (nomi legati all'account, token, e-mail): se sì, serve un nuovo piano (Q131). Al passo 3 EA app mostra la schermata di accesso senza l'account di prova.
6. [ ] **Ubisoft Connect (piano 078).** Dopo il passo 2 da amministratore:

   ```powershell
   $ubi = 'C:\Program Files (x86)\Ubisoft\Ubisoft Game Launcher'
   Test-Path "$ubi\cache\ownership", "$ubi\cache\settings", "$ubi\cache\club", "$ubi\cache\conversations", "$ubi\logs"
   Test-Path "$ubi\savegames", "$ubi\games"
   Get-ChildItem $ubi -Recurse -Force -ErrorAction SilentlyContinue | Where-Object LastWriteTime -gt (Get-Date).AddHours(-1) | Select-Object FullName, Length, LastWriteTime
   ```

   Atteso: i primi cinque `False` (nel registro 1628 per ogni schema), `savegames` e `games` intatti se c'erano; al passo 3 Ubisoft Connect chiede l'accesso. Se Ubisoft Connect è installato altrove, annota il percorso (la voce `Root` va cambiata in configurazione). Dall'ultimo elenco annota gli altri file scritti durante la sessione e se contengono dati di accesso; per `savegames` annota se contiene salvataggi dell'account di prova (cartella con l'id dell'account) e se vanno puliti: oggi **non** si cancellano, per non perdere progressi non ancora sincronizzati nel cloud (decisione dopo il collaudo).
7. [ ] **Discord.** Il token sta nel profilo (`%APPDATA%\discord\Local Storage`) e sparisce al passo 4. Discord si installa per utente in `%LOCALAPPDATA%`: con il profilo usa-e-getta va reinstallato o distribuito in un'altra forma a ogni sessione (Q127 nel 073); annota come è stato avviato. Al passo 3 Discord mostra la schermata di accesso (niente "Bentornato"). Fuori dal profilo: `Get-ChildItem C:\ProgramData -Directory -Filter '*iscord*' -Force` → annota cartelle trovate.

### 6.3 Casi di errore

1. [ ] **(a) File bloccato nel profilo.** Da amministratore, durante una sessione del cliente, apri un file del profilo e tienilo aperto, per esempio in PowerShell amministratore: `$h = [System.IO.File]::Open('C:\Users\Cliente\prova-blocco.txt', 'OpenOrCreate', 'ReadWrite', 'None')`. "Termina sessione". Atteso: `Bloccata`, avviso con `profile-remnants` (o `profile-delete-failed` se `DeleteProfileW` non riesce entro 120 s: annota quale), 1622 con i nuovi tentativi. Poi `$h.Close()`, "Riprova pulizia" → `Pronta` con profilo nuovo.
2. [ ] **(b) Documenti reindirizzati.** (In alternativa al ripristino del valore descritto sotto, "Riprova senza controllo cartelle" del caso g elimina il profilo e con esso il valore.) Prima di AppLocker, da cliente (o `runas /user:<PC>\Cliente cmd`): `reg add "HKCU\Software\Microsoft\Windows\CurrentVersion\Explorer\User Shell Folders" /v Personal /t REG_EXPAND_SZ /d D:\Prova /f` (crea prima `D:\Prova` con un file). "Termina sessione". Atteso: `Bloccata` con `profile-redirected`, nel registro 1614 con chiave `User Shell Folders` e valore `Personal` (mai il percorso), `D:\Prova` e il suo file **intatti**. Per uscire: "Riprova pulizia" da solo non basta, perché la sessione del cliente (e con l'accesso automatico anche quella successiva) carica di nuovo il valore. Da amministratore ripristina il valore predefinito nel registro del cliente collegato: `reg add "HKU\$sid\Software\Microsoft\Windows\CurrentVersion\Explorer\User Shell Folders" /v Personal /t REG_EXPAND_SZ /d "%USERPROFILE%\Documents" /f` (con `$sid` dei comandi di controllo), poi "Riprova pulizia" → `Pronta` con profilo nuovo. Annota il comportamento e i tempi.
3. [ ] **(c) Spegnimento brusco durante la pulizia.** "Termina sessione" e, durante la disconnessione, spegnimento brusco (tasto di accensione tenuto premuto). All'accensione: la pulizia si ripete da capo (1601, poi i sei passi) prima di `Pronta` (CV-02).
4. [ ] **(d) Profilo temporaneo (facoltativo).** Se in un collaudo Windows accede con `C:\Users\TEMP`: `Bloccata` con `temporary-profile` (1630). Annota il valore `State` della chiave `ProfileList\<SID>`.
5. [ ] **(e) Valori di sistema nel registro del cliente.** Se il passo 1 del paragrafo 6.1 fallisce subito con `profile-redirected` senza che nessuno abbia toccato il profilo, guarda nel registro 1614 quale chiave e valore lo causano (es. un valore di `Shell Folders` che Windows scrive fuori dal profilo; `Path` e le altre variabili fuori dall'elenco del passo 2 non contano più, piano 078) e riporta il caso: serve un piano per ammetterlo.
6. [ ] **(f) `Path` dell'utente verso un altro disco (piano 078, I-3).** Da cliente (prima di AppLocker in Applica, per esempio da `runas /user:<PC>\Cliente cmd`): `setx PATH "%PATH%;D:\Giochi\bin"`. "Termina sessione". Atteso: `Pronta` (prima del 078 restava `Bloccata`), nessun 1614 per `Path`.
7. [ ] **(g) "Riprova senza controllo cartelle" (piani 076, 078, 081).** Da cliente: `mkdir D:\tmp` e `setx TEMP D:\tmp`. "Termina sessione". Atteso: `Bloccata` con `profile-redirected`, 1614 con chiave `Environment` e valore `TEMP`. Nel pannello, sulla postazione, "Riprova senza controllo cartelle" con conferma. Atteso: `Pronta` con profilo nuovo; nel registro 1635 `ProfileRedirectionCheckSkipped` (Warning, con l'id del comando) e poi gli altri passi (logout, eliminazione del profilo, launcher, nuovo accesso) come sempre; `D:\tmp` **ancora presente** (il gestore la verifica e la cancella a mano). Alla fine sessione successiva, senza toccare nulla, il controllo torna attivo (nessun 1635). Annota anche cosa succede se l'agente si riavvia durante questa pulizia: la pulizia ripetuta all'avvio fa di nuovo il controllo.

Esiti (durate, file trovati fuori dal profilo per launcher, voci da aggiungere a `LauncherData`, codici degli avvisi) in `docs/06-collaudo-pilota.md`. Le caselle 3 e 4 di M6 si spuntano dopo questo collaudo.

## 7. Avvisi nel pannello

Cosa cambia (piano 075; PN-05, SC-10, NF-10): il pannello legge il codice che il server salva già negli avvisi (`errorCode` per gli avvisi "Pulizia fine sessione fallita", `code` per gli avvisi dell'agente) e lo mostra come testo italiano, preso solo dalle risorse del pannello; il testo libero mandato dall'agente non compare mai.

- **Elenco degli avvisi**: sotto la descrizione del tipo, una riga con il motivo (per esempio "Restano file del profilo del cliente"). Un codice che il pannello non conosce mostra il testo del tipo seguito da "(codice: …)"; un avviso senza codice resta come prima.
- **Card della postazione `Bloccata`**: "Pulizia fallita · `<motivo>`" dal più recente avviso di pulizia fallita **non riconosciuto** di quella postazione; testo troncato su una riga, completo passando sopra con il dito/mouse (`title`) e nella finestra delle azioni della postazione (riquadro con il motivo). Riconosciuti gli avvisi, torna "Pulizia fallita · bloccata".

Codici con testo dedicato: `cleanup-incomplete`, `apps-still-running`, `step-timeout`, `step-failed`, `profile-redirected`, `logoff-failed`, `profile-delete-failed`, `profile-remnants`, `launcher-clean-failed`, `fresh-session-timeout`, `temporary-profile` (pulizia, piani 038, 045, 071); `shell-crash-loop`, `shell-start-failed`, `foreign-shell`, `shell-adopted`, `shell-unrestricted`, `pipe-client-rejected`, `profile-unavailable`, `unsafe-cache-directory` (agente, piani 040, 054, 069, 070). Gli altri codici dell'agente (per esempio `clock-skew`, `invalid-catalog`, `pipe-squatted`) compaiono con il testo generico e il codice.

Passi sul tablet, insieme ai casi del paragrafo 6.3 (pannello aperto sulla pagina Postazioni):

1. [ ] **Motivo sulla card.** Caso 6.3 (a) (file bloccato nel profilo): la card della postazione mostra "Pulizia fallita · Restano file del profilo del cliente" (o "Profilo del cliente non eliminato" se l'esito è `profile-delete-failed`). Tocca la card: la finestra delle azioni mostra lo stesso motivo per intero.
2. [ ] **Motivo nell'elenco degli avvisi.** Apri gli avvisi: l'avviso "Pulizia fine sessione fallita" ha sotto la riga del motivo; un solo avviso per il guasto (piano 071, Q119 = A). Nessun testo libero dell'agente e nessun JSON visibili.
3. [ ] **Riconoscimento.** "Segna visto" sull'avviso: la card torna a "Pulizia fallita · bloccata". Poi "Riprova pulizia" → `Pronta`.
4. [ ] **Altri motivi.** Caso 6.3 (b): "Cartelle del cliente spostate fuori dal profilo: controllare la postazione". Dal paragrafo 4, passo 4 (riavvio dell'agente): avviso "Errore segnalato dall'agente" con il motivo "Shell ripresa dopo un riavvio dell'agente"; con `RestrictProcessAccess = false` (paragrafo 4, passo 3) "Protezione del processo della shell disattivata in configurazione".
5. [ ] **Uso al tocco (PN-16).** Testi lunghi a capo nell'elenco senza uscire dal riquadro; pulsanti "Segna visto" e delle azioni ancora comodi da toccare (almeno 44 px).

Esiti (schermate della card e dell'elenco) in `docs/06-collaudo-pilota.md`.

## 8. Riprova pulizia con comandi scaduti (piano 074)

Nessun passo manuale nuovo. Il piano 074 (rilievo N-8) fa valutare al server come scaduto un "Riprova pulizia" ancora `Pending` o `Delivered` ma già oltre la scadenza, anche prima che il controllo periodico delle scadenze lo segni `Scaduto` (SC-10, D-22, CV-02). Il caso dipende da una finestra di pochi secondi tra la scadenza e il controllo periodico (`Commands:SweepIntervalSeconds`) e non si riproduce a mano in modo affidabile; è coperto dai test automatici:

- `tests/Underdome.Server.Tests/Commands/RetryCleanupCorrelationTests.cs`, casi `Select074_*` ed `EffectiveStatus074_*`;
- `tests/Underdome.Server.Tests/Commands/RetryCleanupReconciliationTests.cs`, casi `OverduePendingNeverDelivered_*` (comando mai consegnato: la postazione resta `Bloccata`, motivo `expired-not-delivered` nell'evento 1364) e `OverdueDelivered_*` (comando consegnato prima della scadenza, pulizia entro tolleranza dell'orologio più `Agents:RetryCleanupExpiredGraceSeconds`: la postazione torna `Pronta`, voce `RetryCleanupReconciled`).

Sul PC pilota resta valido il collaudo della sezione "Riprova pulizia (piani 050, 052, 056)" di `docs/guides/pilot-m4-agent-shell.md` (paragrafo 8): i tre casi (normale, cavo staccato prima di premere, senza consenso alla pulizia parziale) devono dare gli stessi esiti anche con questo piano. Nel caso del cavo staccato, se nel registro compare l'evento 1364 `CleanupStartedWhileBlocked`, il campo `reason` è `expired-not-delivered` o `no-candidate`, mai un collegamento.

## 9. Rimozione del lockdown

### AppLocker (piano 073)

Da PowerShell 7 amministratore nella cartella `scripts\lockdown`, **prima** di `Remove-UnderdomeLockdown.ps1` e di disinstallare l'agente (lo script richiede il servizio installato). `Uninstall-UnderdomeStation.ps1 -RemoveData` si ferma finché c'è `applocker-backup.json` (piano 080, M-7):

1. [ ] `.\Remove-UnderdomeAppLocker.ps1 -ConfirmComputerName $env:COMPUTERNAME -WhatIf`: "Ripristino del criterio salvato prima del piano 073", tipo d'avvio precedente di AppIDSvc, archiviazione del backup.
2. [ ] Lo stesso senza `-WhatIf`. Non serve un riavvio (DA VERIFICARE: un eseguibile in `%TEMP%` del cliente parte subito dopo).
3. [ ] Verifica: `Get-AppLockerPolicy -Effective -Xml` senza regole di Underdome; `Get-Service AppIDSvc | Select-Object StartType` col tipo di prima (di solito `Manual`); il backup è diventato `applocker-backup-<data>.json`.
4. [ ] Riapplicazione: paragrafo 3.2 (Audit) o 3.5 (Applica).

Senza backup lo script applica un criterio vuoto (nessuna regola in nessuna raccolta) e lascia AppIDSvc com'è: rimettilo a mano col tipo d'avvio predefinito di Windows, `sc.exe config AppIDSvc start= demand`.

Il gruppo `UnderdomeMaintainers` (piano 079) e i suoi membri **restano**, come `UnderdomeClients`: lo script lo dice in uscita. Alla riapplicazione non serve di nuovo `-MaintainerUserName`. Se non serve più: `Remove-LocalGroup -Name UnderdomeMaintainers` (solo dopo aver tolto AppLocker).

### Utente, accesso automatico, shell e criteri (piano 072)

Da PowerShell 7 amministratore (entrando con Ctrl+Alt+Canc → "Cambia utente" e scrivendo nome utente e password), nella cartella `scripts\lockdown`, **prima** di disinstallare l'agente (lo script richiede il servizio installato). `Uninstall-UnderdomeStation.ps1 -RemoveData` si ferma finché c'è `backup.json` (piano 080, M-7):

1. [ ] `.\Remove-UnderdomeLockdown.ps1 -ConfirmComputerName $env:COMPUTERNAME -WhatIf`: elenco dei ripristini (valori di macchina, Scancode Map, valori e ACL del profilo predefinito, WebClient, lettura e ripristino della soglia di blocco con `secedit`, `AutoAdminLogon = 0`, segreto LSA cancellato) e, in fondo, "Con -WhatIf il backup non viene archiviato".
2. [ ] Lo stesso senza `-WhatIf`. Il backup diventa `backup-<data>.json` solo se tutte le voci sono state ripristinate (piano 080, M-4). Per eliminare anche profilo e utente del cliente aggiungi `-RemoveClientUser`: con la sessione del cliente aperta lo script non li elimina e lo dice (dopo il riavvio, a mano: `scripts/lockdown/README.md`, "Rollback").
3. [ ] Riavvio: schermata di accesso normale di Windows (nessun accesso automatico), accesso come amministratore con Esplora risorse e tasti Windows funzionanti; `Get-Service WebClient` col tipo d'avvio di prima.
4. [ ] Riapplicazione: paragrafo 2, passi 1–2. Se l'utente cliente è rimasto, serve di nuovo `-RotateClientPassword` (il segreto LSA è stato cancellato).
5. [ ] **Rimozione che si ferma (piano 080, M-4, §7.2 punto 5).** Con il lockdown applicato, rendi una voce non scrivibile: da `regedit` amministratore, chiave `HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\Explorer` → Autorizzazioni → Avanzate → aggiungi una voce **Nega** "Imposta valore" per Administrators (annota come toglierla). Esegui `Remove-UnderdomeLockdown.ps1` senza `-WhatIf`. Atteso: avviso `Voce 'Registry:Machine|...|NoAutorun' non ripristinata: ...`, errore finale "Ripristino incompleto: 1 voci non ripristinate (...)" con le sole chiavi (nessun valore), `backup.json` ancora presente, nessun `backup-<data>.json` nuovo. Togli la voce Nega e riesegui: nessun avviso, solo la voce rimasta viene ripristinata (le altre risultano già al valore salvato), backup archiviato. `net accounts`: valori di prima del lockdown (se la soglia era 0, le altre due righe possono restare come le ha lasciate il lockdown: con soglia 0 non si applicano).
6. [ ] **Disinstallazione con `-RemoveData` (piano 080, M-7, §7.2 punto 6).** Con il lockdown ancora applicato: `scripts\station\Uninstall-UnderdomeStation.ps1 -RemoveData -WhatIf` e poi senza `-WhatIf` → si ferma subito con il messaggio che indica il file di backup e gli script di rimozione; servizio, programmi e dati intatti (`Get-Service Underdome.Agent`). Dopo `Remove-UnderdomeAppLocker.ps1` e `Remove-UnderdomeLockdown.ps1` (solo archivi `*-<data>.json` nella cartella `Lockdown`) la disinstallazione procede e cancella anche i dati.

Senza backup: `scripts/lockdown/README.md`, "Rollback senza backup".
