---
name: pilot-pc-checklist
description: Checklist di verifica manuale sul PC pilota (Fase 0 e collaudo di ogni milestone) - prerequisiti hardware, giochi e anticheat con utente standard, pulizia account, Wake-on-LAN, prestazioni. Usala per preparare o aggiornare le istruzioni che l'utente esegue sul PC pilota.
---

# Checklist PC pilota

Il PC pilota è **una sola postazione** su cui si prova tutto prima di estenderlo (D-15). Le prove le esegue l'utente o Max. Claude prepara i passi e registra gli esiti in `docs/06-collaudo-pilota.md` (data, versione, esito, note).

## Fase 0 – prima di qualunque codice sulle postazioni
- [ ] `msinfo32`: Avvio protetto "Attivato", TPM 2.0 presente (Vanguard, Ricochet).
- [ ] Prerequisiti Wake-on-LAN (WL-04): attivo nel BIOS/UEFI, scheda di rete con "Wake on Magic Packet" e "Consenti al dispositivo di riattivare il computer", **Avvio rapido disattivato** (`powercfg /h off` o Opzioni risparmio energia).
- [ ] Indirizzo MAC e IP del PC pilota annotati (`Get-NetAdapter | Select Name, MacAddress`, `Get-NetIPAddress -AddressFamily IPv4`).
- [ ] Collaudo Wake-on-LAN da spento (Start → Arresta, non sospensione): sul tablet (prompt elevato) `Underdome.Server.exe admin wake --mac <MAC>` accende il PC entro ~10 s; se `255.255.255.255` non funziona, ripetere con `--broadcast <broadcast-sottorete>` (WL-01, WL-04).
- [ ] Collaudo Wake-on-LAN dopo mancanza di corrente simulata (stacco e riattacco spina a PC spento): ripetere l'invio dal tablet e annotare esito e impostazioni BIOS (WL-04).
- [ ] Utente Windows **standard** creato a mano. Con quell'utente: Fortnite, Rocket League, League of Legends e Warzone partono e si gioca una partita ciascuno (SC-01, NF-01). Annotare ogni richiesta di amministratore (DL-03).
- [ ] Per ogni launcher e per Discord: accesso con un account di prova, logout dell'utente Windows, eliminazione del profilo; al nuovo accesso **nessun account resta collegato**. Annotare i file che sopravvivono fuori dal profilo (SC-06, SC-07, SC-09).
- [ ] Un client installa un gioco gratuito di prova da Steam con utente standard: riesce? (DL-01, DL-03)
- [ ] Partizione o disco separato per i giochi disponibile (MN-06).

## M4 – installazione di agente e shell (piano 046, guida `docs/guides/pilot-m4-agent-shell.md`)
- [ ] Prerequisiti: .NET 10 Desktop Runtime x64, WebView2 Runtime Evergreen, PowerShell 7, utente cliente standard, `root.cer` e impronta dal tablet.
- [ ] `Install-UnderdomeStation.ps1 -WhatIf`, poi reale; `enroll` da prompt elevato con il codice digitato (mai `--code`); `Start-Service Underdome.Agent`.
- [ ] Servizio `Auto`, `LocalSystem`, percorso tra virgolette (`Get-CimInstance Win32_Service`); `Running` dopo un riavvio senza accesso e postazione `Online` nel pannello (AG-01).
- [ ] `Stop-Process -Name Underdome.Agent -Force`: il servizio riparte entro pochi secondi (AG-01).
- [ ] `icacls "%ProgramFiles%\Underdome"`: solo SYSTEM e Administrators (F), Users (RX); il cliente non riesce a creare file nella cartella (SC-01).
- [ ] Disinstallazione e reinstallazione senza `-RemoveData`: la postazione torna `Online` senza nuovo `enroll` (NF-08).
- [ ] Piano 053: prima della prima installazione rimuovere `C:\ProgramData\Underdome` lasciata da prove precedenti; dopo l'installazione e prima dell'avvio del servizio `icacls "%ProgramData%\Underdome"`: solo SYSTEM e Administrators `(OI)(CI)(F)` e `Cliente:(RX)`, nessuna `(I)`; il cliente non crea nulla nella radice (SC-01, SC-07).
- [ ] DA VERIFICARE (piano 053): dopo il primo avvio dell'agente l'ACL della radice resta identica a quella scritta dallo script (stessa definizione di `ProtectedDirectories.TraversableAcl`); una junction al posto della radice ferma `Install-UnderdomeStation.ps1` con "è un collegamento" senza modifiche.
- [ ] DA COLLAUDARE (piani 052, 053 e 055, QA): proprietario della radice creata dallo script (`(Get-Acl C:\ProgramData\Underdome).Owner`) = `BUILTIN\Administrators` (impostato esplicitamente dallo script, piano 055), prima dell'avvio del servizio. Se è l'account dell'amministratore che ha lanciato lo script, l'agente esce con codice 3 (`DataDirectoryUnsafe`, `untrusted-owner`) a ogni avvio: annotarlo e fermarsi.
- [ ] DA VERIFICARE SUL PC PILOTA (piano 055, guida paragrafo 11): installazione eseguita anche una volta con l'account Administrator integrato, se attivo (altrimenti "non provato"): radice con proprietario `BUILTIN\Administrators`, l'agente parte, nessun evento 1013 `DataDirectoryUnsafe` con `untrusted-owner`.
- [ ] DA COLLAUDARE (piani 050–053): voci 11–16 di `docs/06-collaudo-pilota.md` (radice e cartelle protette, collegamenti rifiutati, ambiente del cliente filtrato con i launcher che partono, "Riprova pulizia" con esito perso, una sola voce di registro per il 429).
- [ ] DA COLLAUDARE (piani 051 e 054, guida paragrafo 13): ambiente dei processi del cliente ad elenco ammesso. Variabili impostate dal cliente con `setx` (`NODE_OPTIONS`, `ELECTRON_RUN_AS_NODE`, `QT_PLUGIN_PATH`, `JAVA_TOOL_OPTIONS`, `__COMPAT_LAYER`, `PATHEXT`, `DOTNET_STARTUP_HOOKS`, `WEBVIEW2_ADDITIONAL_BROWSER_ARGUMENTS`, `ProgramFiles`, `COR_ENABLE_PROFILING`) assenti in Process Explorer per shell, Discord e launcher; `PATHEXT` e `ProgramFiles` della macchina; `USERPROFILE`, `APPDATA`, `TEMP` del cliente; porta 9222 chiusa, trascinamento di file inerte. Prova dei sette programmi (Steam, Epic, Riot, Battle.net, EA app, Ubisoft Connect, Discord): annotare per ciascuno se parte, mostra l'accesso e avvia un gioco; una variabile mancante si annota, **non** si aggiunge a `Agent:ChildEnvironment:UserVariables` senza un piano (SC-01, SC-04, AG-07, Q87).
- [ ] DA COLLAUDARE (piani 052, 053 e 054, guida paragrafo 14): ACL di radice, `Agent`, `Cache`, `Cache\media` senza `(I)`; scrittura negata al cliente; copertine visibili; junction al posto di `media` → evento 1014 e avviso `unsafe-cache-directory`, ACL della cartella di prova invariata; proprietario `NT AUTHORITY\SYSTEM` per `Agent`, `Cache` e `Cache\media` create dall'agente (`(Get-Acl …).Owner`), `BUILTIN\Administrators` per la radice creata dallo script (SC-01, SC-07, D-31, Q89). Radice dei dati solo direttamente in `C:\ProgramData` (altrove: codice 3, Q94).
- [ ] DA COLLAUDARE (piano 054, guida paragrafo 15): shell sorvegliata. Shell avviata a mano dal cliente con `COR_ENABLE_PROFILING` → chiusa entro 3 s (evento 1760 `ForeignShellTerminated`, avviso `foreign-shell`) e sostituita da quella dell'agente; seconda copia con la shell aperta → esce subito, nessun 1853; `Restart-Service Underdome.Agent` con la shell aperta → stessa shell (1755 `ShellAdopted`, 1855 `ShellConnected`), nessun avviso; riavvio normale → 1754 con `ElapsedMs` ≤ 3000 e nessun `pipe-client-rejected` (SC-01, AG-06, AG-08, Q93).
- [ ] DA VERIFICARE: `Get-LocalGroupMember` in PowerShell 7 con membri orfani o Entra nel gruppo Administrators (lo script si ferma se non riesce a leggerlo).
- [ ] DA VERIFICARE: con `failureflag` un'uscita con codice ≠ 0 (es. configurazione non valida) fa ripartire il servizio ogni 5 s; annotare il comportamento.
- [ ] DA VERIFICARE (PC di sviluppo): `publish-station.ps1` con `-r win-x64` e i `packages.lock.json`; `dev.ps1 -Only Station` apre l'agente, che si registra via stdin e avvia la shell.
- [ ] DA COLLAUDARE (AG-08, piano 040): nelle 3 uccisioni di `Underdome.Shell.exe` annotare l'`ElapsedMs` dell'evento 1754 `ShellRestarted` (≤ 3000) e controllare che non ci sia nessun evento 1753 `ShellStartFailed`. Sul PC di sviluppo Windows ha negato a volte `CreateProcess` (Win32 5) a un eseguibile di prova non firmato: se succede anche alla shell, il riavvio passa da 500 ms + 2000 ms di nuovo tentativo e AG-08 è a rischio. Annotare l'eventuale codice Win32 e l'antivirus attivo.
- [ ] DA COLLAUDARE (guida, paragrafo 12; esiti in `docs/06-collaudo-pilota.md`): tutte le voci 1–9 del collaudo M4, piani 036–047.

## M5 – frontend della postazione (piani 057–064, 066–068, guida `docs/guides/pilot-m5-client-ui.md`)
- [ ] DA COLLAUDARE (piano 059, guida sezione 059): Xbox USB e Bluetooth, DualSense e DualShock 4 USB con mappatura `standard` (croce, stick, A, B, LB/RB, ripetizione); volante Fanatec con la voce `fanatec` nel profilo (piani 057, 058) che non muove il focus; A premuto durante il gioco senza azioni al ritorno; suoni udibili col solo controller (se muti: piano 065) (FE-04, FE-05, FE-06, FE-07, NF-03).
- [ ] DA COLLAUDARE (piano 060): scala a 1920×1080 e 2560×1440 senza tagli e con testo nitido; messaggio del gestore che non compare sopra il gioco (FE-03, AG-03, AG-11).
- [ ] DA COLLAUDARE (piano 061): richiesta col controller, una sola richiesta sul tablet, accettazione entro circa 2 s, rifiuto, scadenza, annullamento con B, cavo staccato (CV-03, D-08, NF-02, AG-02).
- [ ] DA COLLAUDARE (piano 062): copertine dal virtual host senza traffico verso internet; animazioni fluide sul PC meno potente; tempo e importo uguali al pannello (tolleranza 1 s); menu sessione, "Chiama lo staff" e "Termina sessione" (FE-11, FE-12, TR-07, PN-05).
- [ ] DA COLLAUDARE (piano 063): passaggi dell'avvio con Fortnite, League of Legends, Warzone, Rocket League; tempo partito solo all'apertura del gioco; launcher che chiede l'accesso; B torna alla Home senza chiudere il launcher (TR-03, D-07, Q101).
- [ ] DA COLLAUDARE (piani 058 e 064): "SESSIONE TERMINATA" con tempo e importo uguali al conto del pannello; con il cavo staccato "Importo indicativo"; pulizia, poi blocco; "POSTAZIONE IN AGGIORNAMENTO" in manutenzione (TR-02, PN-06, D-19, SC-06, MN-01).
- [ ] DA COLLAUDARE (piani 066 e 067): `Stop-Service Underdome.Agent` a shell ferma → "COLLEGAMENTO IN CORSO" con il numero della postazione dopo circa 1 s; `Start-Service` → schermata giusta senza toccare nulla; con un gioco in primo piano nessun risveglio di `msedgewebview2`; shell chiusa con l'agente fermo; `Restart-Service` breve senza cambio di schermata (NF-04, AG-08, FE-04).
- [ ] DA COLLAUDARE (piano 068): bordi delle righe fermi, "giù" da 03/04 e "su" dalle ultime app verso 06, ritorno con il movimento inverso (Q110), catalogo lungo che scorre, ripetizione senza salti (FE-05, FE-12).

## M6 – lockdown: utente, accesso automatico, shell, criteri (piano 072, guida `docs/guides/pilot-m6-lockdown.md` paragrafi 1, 2, 9)
- [ ] Pacchetto rigenerato con `SessionHost\Underdome.SessionHost.exe`, reinstallato; `Set-UnderdomeLockdown.ps1 -ConfirmComputerName <nome> -RotateClientPassword -WhatIf`, poi reale; seconda esecuzione senza modifiche (NF-08). Edizione di Windows annotata (serve al 073).
- [ ] Riavvio: accesso automatico del cliente, schermata di blocco della shell; `Test-UnderdomeLockdown.ps1` senza KO (salvo browser) (AG-05, AG-06).
- [ ] Sessione del cliente: `Underdome.SessionHost.exe` e una sola `Underdome.Shell.exe`, nessun `explorer.exe` (AG-06).
- [ ] Prove di fuga con il lockdown: Win, Win+R, Win+L, Win+G, Win+I, Win+X, tasto Xbox, Ctrl+Shift+Esc, Alt+Tab, Alt+F4, Maiusc ×5, Bloc Num 5 s, Ctrl+Alt+Canc (solo "Cambia utente" e "Annulla") (AG-13).
- [ ] `Get-Service WebClient` → `Stopped`, `Disabled` (SC-12). Fine sessione con il 071: logout e nuovo accesso automatico senza intervento.
- [ ] Fortnite, LoL, Warzone, Rocket League partono e si gioca con il lockdown attivo (NF-01, AG-11).
- [ ] `Remove-UnderdomeLockdown.ps1` → riavvio → accesso normale con Esplora risorse e tasti Windows; poi riapplicazione (NF-08).
- [ ] DA VERIFICARE SUL PC PILOTA (piano 072): accesso automatico con la password solo nel segreto LSA (nessun `DefaultPassword` nel registro) e con `ForceAutoLogon = 1`; `Test-UnderdomeLockdown` riconosce il segreto come presente (`LsaOpenSecret`; se `Unknown`, annotarlo).
- [ ] DA VERIFICARE SUL PC PILOTA (piano 072): criterio "Interfaccia utente personalizzata" (`Policies\System\Shell` nel profilo predefinito) rispettato da Winlogon sull'edizione del pilota; `reg.exe load/unload` dell'hive `HKU\UnderdomeDefault` senza errori (se `unload` fallisce: `reg.exe unload HKU\UnderdomeDefault` a mano).
- [ ] DA VERIFICARE SUL PC PILOTA (piano 072): ACL di `Software\Microsoft\Windows\CurrentVersion\Policies` e `Software\Policies` nel profilo **del cliente** creato dal predefinito (Windows può riscriverle): il cliente deve avere solo lettura. Le sottochiavi ereditano l'ACL impostata con `Set-Acl`.
- [ ] DA VERIFICARE SUL PC PILOTA (piano 072): `DisableCMD = 1` blocca anche `.bat`/`.cmd`: nessun launcher deve dipenderne; `NoClose`, `NoLogoff`, `DisableLockWorkstation` e `DisableChangePassword` tolgono le voci da Ctrl+Alt+Canc senza Esplora risorse; Scancode Map attiva dopo il riavvio.
- [ ] DA VERIFICARE SUL PC PILOTA (piano 072): dopo "Cambia utente" e `logoff` dell'amministratore, Windows ricollega la sessione del cliente rimasta aperta (con `ForceAutoLogon`) invece di aprirne una nuova.
- [ ] DA VERIFICARE SUL PC PILOTA (piano 072): installazioni di browser per utente (Chrome, Opera, Vivaldi in `%LOCALAPPDATA%`) non si vedono dallo script: le blocca AppLocker (073).

## M6 – AppLocker per il cliente (piano 073, guida `docs/guides/pilot-m6-lockdown.md` paragrafi 3 e 9)
- [ ] Edizione del pilota Pro, Enterprise o Education (su Home `Set-UnderdomeAppLocker.ps1` si ferma: il piano va rivisto prima del collaudo, Q125 = B).
- [ ] `Set-UnderdomeAppLocker.ps1 -ConfirmComputerName <nome> -Mode Audit -WhatIf`, poi reale; AppIDSvc `Running`/`Automatic`; seconda esecuzione senza modifiche (NF-08).
- [ ] Sessione completa in Audit per ogni voce del catalogo e launcher, più Discord; `Get-UnderdomeAppLockerReport.ps1 -Since <ora> -OutputPath <cartella>` allegato al collaudo; correzioni di `UnderdomeAppLocker.psd1` riportate nel repository (SC-03).
- [ ] `-Mode Enforce`, riavvio; `Test-UdlAppLockerPolicyEqual` tra criterio effettivo e `applocker-policy.xml` → `True`; l'amministratore entra ed esegue PowerShell da "Cambia utente".
- [ ] In Applica: Fortnite, LoL, Warzone, Rocket League, Discord (chiamata vocale), aggiornamento di un launcher (NF-01, AG-11); eseguibile in `%TEMP%`/`Download` da "Apri file" bloccato (8004); "gioco non di Steam" verso `cmd.exe` e `%TEMP%` bloccato; nessun browser dai link (SC-04, SC-12).
- [ ] DLL da `%LOCALAPPDATA%` registrata come `InprocServer32` nell'hive del cliente e `AppCompatFlags\Layers` per la shell: in Applica evento 8004 DLL e shell funzionante; dopo la fine sessione le chiavi non ci sono più (§5.4, Q129 = A).
- [ ] Prestazioni con e senza AppLocker (fps, tempo di caricamento) annotate (NF-03). `Remove-UnderdomeAppLocker.ps1` → tutto eseguibile, AppIDSvc col tipo di prima; poi riapplicazione (NF-08).
- [ ] DA VERIFICARE SUL PC PILOTA (piano 073): cartelle sotto `C:\Windows` scrivibili dagli utenti (`accesschk -w -s -d Users C:\Windows`) tutte presenti in `WritableWindowsFolders`.
- [ ] DA VERIFICARE SUL PC PILOTA (piano 073): percorsi reali e ACL (`icacls`) delle cartelle di Steam, Epic, Battle.net, Riot (`C:\Riot Games`), Vanguard, EA, Ubisoft, EasyAntiCheat, BattlEye, WebView2, `Call of Duty`; le cartelle scrivibili dal cliente vanno in `LibraryFolders`.
- [ ] DA VERIFICARE SUL PC PILOTA (piano 073): oggetto del certificato di Discord (`Get-AppLockerFileInformation ... | Select-Object -ExpandProperty Publisher`) uguale ad `AllowedPublishers`; installatore di Discord per tutta la macchina disponibile (Q127 = A).
- [ ] DA VERIFICARE SUL PC PILOTA (piano 073): moduli AppLocker usabili da PowerShell 7 (altrimenti `Import-Module AppLocker -UseWindowsPowerShell`); criterio effettivo subito dopo `Set-AppLockerPolicy` o solo dopo `gpupdate /force`; rimozione senza riavvio.
- [ ] DA VERIFICARE SUL PC PILOTA (piano 073): la regola `*` per Administrators vale anche per la sessione non elevata dell'amministratore (Esplora risorse, Gestione attività); i servizi (agente, anticheat) non sono soggetti alle regole (nessun evento 8003 per SYSTEM in Audit).
- [ ] DA VERIFICARE SUL PC PILOTA (piano 073): `rundll32.exe` vietato non serve alla sessione del cliente; pacchetti Appx necessari a un profilo nuovo (eventi 8021) da mettere in `AllowedPackages`; agente di Battle.net in `ProgramData` (regola per editore se serve).
- [ ] DA VERIFICARE SUL PC PILOTA (piano 073): nomi dei campi degli eventi 8021/8022 nel rapporto (colonna Percorso valorizzata con il nome del pacchetto); CLSID stabile da usare per la prova di hijacking COM della shell.

## M6 – shell protetta e segnaposto di Winlogon (piano 069, guida `docs/guides/pilot-m6-lockdown.md` paragrafo 4)
- [ ] DA COLLAUDARE (piano 069): Process Explorer non elevato come cliente → `Underdome.Shell.exe` Threads/Memory "Access denied", "Kill Process" negato; elevato → scheda Security: SYSTEM controllo completo, cliente e OWNER RIGHTS solo Synchronize e Query limited information; i giochi senza descrittore (SC-01, AG-07).
- [ ] DA COLLAUDARE (piano 069): WebView2 funziona col descrittore ristretto (blocco, home, avvio di un gioco, controller). Se non parte: `Agent:Shell:RestrictProcessAccess = false` in `appsettings.Local.json`, avviso `shell-unrestricted` sul pannello, caso riportato per il rilavoro (Q114).
- [ ] DA COLLAUDARE (piano 069): `Restart-Service Underdome.Agent` con la shell aperta → stessa shell (PID invariato), 1755 `ShellAdopted`, un solo avviso `shell-adopted` per avvio dell'agente (AG-04, Q113); `Stop-Process -Name Underdome.Shell -Force` → nuova shell entro 3 s, 1754 (AG-08).
- [ ] DA COLLAUDARE (piani 069 e 072): dopo l'accesso automatico nella sessione del cliente `Underdome.SessionHost.exe` e una sola `Underdome.Shell.exe`, nessun `explorer.exe`, nessun 1760 né avviso `foreign-shell` (AG-06, Q112, Q93).

## M6 – ambiente dal profilo (piano 070, guida `docs/guides/pilot-m6-lockdown.md` paragrafo 5)
- [ ] DA COLLAUDARE (piano 070): da cliente `setx APPDATA \\127.0.0.1\c$\x`, `setx TEMP D:\Games\tmp`, `setx SESSIONNAME \\127.0.0.1\s`, shell riavviata → in Process Explorer (scheda Environment) di shell e di un launcher `APPDATA`/`TEMP`/`USERPROFILE`/`HOMEPATH` del profilo, `SESSIONNAME` assente, nessuna voce `=` (SC-03..07, SC-12).
- [ ] DA COLLAUDARE (piano 070): Steam, Epic, Riot, Battle.net, EA app, Ubisoft Connect, Discord partono ancora dalla home con le variabili ricavate e senza `OneDrive` (AG-07).
- [ ] DA VERIFICARE SUL PC PILOTA (piano 070): bit `0x0800` del valore `State` di `ProfileList\<SID>` per un profilo temporaneo (se capita): shell non avviata, un solo avviso `profile-unavailable` per sessione.

## M6 – profilo usa-e-getta e pulizia dei launcher (piano 071, guida `docs/guides/pilot-m6-lockdown.md` paragrafo 6)
- [ ] DA COLLAUDARE (piano 071): fine sessione → `Pulizia` → logout → accesso automatico → `Pronta`; un solo profilo del cliente, nuovo (`C:\Users\Cliente`, mai `.000`/`TEMP`), nessuna `<SID>.bak`; durata 1601 → 1606 annotata (accettati 30–90 s di schermate di Windows); anche all'accensione (D-21) e con "Riprova pulizia" (D-22, sei passi da capo) (AG-05, SC-07, CV-02).
- [ ] DA COLLAUDARE (piano 071, SC-09): per Steam, Epic, Riot, Battle.net e Discord con account di prova: accesso con "ricordami", fine sessione, nuova sessione → nessun account collegato; file del launcher rimasti fuori dal profilo annotati (voci da aggiungere a `Agent:Cleanup:LauncherData`). Steam: `loginusers.vdf`, `config.vdf`, `ssfn*`, `avatarcache`, `userdata` spariti, `steamapps\libraryfolders.vdf` presente. Da ripetere a ogni aggiornamento importante dei launcher.
- [ ] DA COLLAUDARE (piano 071): file del profilo tenuto aperto dall'amministratore → `Bloccata` con `profile-remnants` (o `profile-delete-failed`), chiuso il file "Riprova pulizia" → `Pronta`; `Documenti` reindirizzati su `D:\` → `Bloccata` con `profile-redirected` e cartella esterna intatta; spegnimento brusco durante la pulizia → pulizia ripetuta all'accensione (SC-10, SC-06, CV-02).
- [ ] DA VERIFICARE SUL PC PILOTA (piano 071): un profilo appena creato da Windows non fa scattare `profile-redirected` (eccezione `Shell Folders\Fonts`, elementi di `Path` in `Environment`): se succede, annotare chiave e valore dal 1614.
- [ ] DA VERIFICARE SUL PC PILOTA (piano 071): un solo avviso `CleanupFailed` sul pannello per guasto (Q119 = A).

## M6 – avvisi nel pannello (piano 075, sul tablet)
- [ ] DA COLLAUDARE (piano 075): con il caso `profile-remnants` del 071 la card mostra "Pulizia fallita · Restano file del profilo del cliente" (troncato su una riga, testo completo nel `title` e nella finestra delle azioni); l'elenco degli avvisi mostra il motivo sotto il tipo; riconosciuto l'avviso torna "Pulizia fallita · bloccata"; "Riprova pulizia" → `Pronta` (PN-05, SC-10, D-22).
- [ ] DA COLLAUDARE (piano 075): avvisi `shell-adopted`, `foreign-shell`, `profile-unavailable` del 069/070 con il testo dedicato; un codice non in tabella mostra il testo del tipo con "(codice: …)"; il testo libero dell'agente non compare mai (NF-10); pulsanti ancora ≥ 44 px al tocco (PN-16).

## Copertine da internet (piani 048, 049, D-35) – sul tablet
- [ ] Copertina da un indirizzo `https` pubblico (es. `header.jpg` di uno store): importata, visibile nel pannello e, dopo il salvataggio della voce, sulla postazione pilota (FE-11).
- [ ] Wi-Fi del tablet spento: messaggio `no-internet` o `dns-failed` entro pochi secondi, con l'invito a caricare da file; il pannello non si blocca (NF-10).
- [ ] Indirizzo `https://192.168.x.y/` di una postazione e indirizzo del router: rifiutati con `address-not-allowed` (SC-13).
- [ ] Firewall di Windows e account del servizio del server: uscita su 443 permessa.
- [ ] Col touch: tastiera a schermo per indirizzi (`inputMode="url"`), anteprima dopo lo scaricamento, layout su telefono (PN-15, PN-16).

## Collaudo di ogni milestone che tocca la postazione
- [ ] Installazione con lo script, poi riavvio: compare la schermata di blocco, mai il desktop (AG-06).
- [ ] Richiesta di accesso, accettazione dal pannello, avvio di un gioco: il tempo parte solo al gioco (TR-03).
- [ ] Prova di fuga: Win, Win+R, Ctrl+Shift+Esc, Alt+Tab, Ctrl+Alt+Canc, "Apri file" dei launcher, "Aggiungi gioco non Steam": nessuna porta a desktop, prompt o eseguibili non consentiti (SC-03, SC-04, AG-13).
- [ ] Chiusura della shell da Task Manager (se raggiungibile) o crash simulato: si riavvia entro 3 s (AG-08).
- [ ] Disconnessione del cavo di rete per 2 minuti durante una sessione: il tempo continua e si riconcilia (AG-02, TR-04).
- [ ] Partita completa per ciascun gioco con anticheat, senza kick né errori (NF-01).
- [ ] CPU/RAM di shell e agente durante il gioco: < 1% e < 300 MB (NF-03).
- [ ] Fine sessione: pulizia riuscita, postazione di nuovo Pronta, nessun account rimasto (SC-06, SC-10).
- [ ] Comando dal pannello eseguito in meno di 2 s (NF-02).
- [ ] Wake-on-LAN con agente (M4): accensione da `WakeAsync` → `Online` entro 3 minuti (`WakeSucceeded`); con agente non avviato → `Offline` e avviso `WakeFailed` dopo 3 minuti (WL-01, WL-03).

Esito "passato" solo con tutte le voci verdi. Altrimenti si apre un problema con l'ID del requisito e non si estende a 3 postazioni.
