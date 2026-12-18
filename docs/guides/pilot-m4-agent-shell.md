# Guida: agente e shell sul PC pilota (M4)

Come installare, registrare, provare e disinstallare agente (`Underdome.Agent`, servizio di Windows `LocalSystem`), shell (`Underdome.Shell`) e frontend della postazione (`web/client-ui`) **sul solo PC pilota**. Piano `046`; requisiti AG-01, SC-01, NF-08, NF-09, D-15.

> **Mai sul PC di sviluppo.** Gli script di `scripts/station/` creano un servizio, cambiano ACL e registro eventi: si eseguono solo sul PC pilota, da te, da PowerShell 7 avviato come amministratore (regola 6 di `CLAUDE.md`). Sul PC di sviluppo si usa `./scripts/dev.ps1 -Only Station` (paragrafo 10).

Gli script **non** toccano utenti, shell di Windows (Esplora risorse resta), accesso automatico, criteri o AppLocker: sono M6. In M4 il cliente accede a mano con il suo utente e la shell parte sopra il desktop.

## 1. Prerequisiti sul PC pilota

- [ ] Fase 0 della checklist del PC pilota completata (skill `pilot-pc-checklist`).
- [ ] Utente Windows **standard** del cliente creato a mano (per esempio `Cliente`), **non** membro di Administrators: lo script si ferma se lo è (SC-01).
- [ ] **.NET 10 Desktop Runtime x64** installato (il pacchetto è "framework-dependent": contiene anche il runtime .NET di base). Controllo: `dotnet --list-runtimes` mostra `Microsoft.NETCore.App 10.*` e `Microsoft.WindowsDesktop.App 10.*`.
- [ ] **WebView2 Runtime Evergreen** installato per la macchina (Q75). Se manca, lo script avvisa ma continua: la shell non parte finché non lo installi.
- [ ] PowerShell 7 installato (`pwsh`).
- [ ] Server di sala avviato sul tablet e raggiungibile dal pilota; `root.cer` e `root.cer.sha256.txt` copiati dal tablet (guida `server-install.md`, passo 11).

## 2. Pacchetto, sul PC di sviluppo

Dalla radice del repository, in PowerShell 7 (normale, non amministratore):

```powershell
./scripts/build.ps1
./scripts/publish-station.ps1 -WhatIf   # mostra i passi senza eseguirli
./scripts/publish-station.ps1
```

Il pacchetto finisce in `artifacts/station/` con `Agent\`, `Shell\` e `ClientUi\`. Lo script toglie `appsettings.Local.json` e `appsettings.Development.json`, si ferma se trova file di segreti (`*.dpapi`, `*.pfx`, `*.db`…) e se `VITE_MEDIA_ORIGIN` di `web/client-ui/.env` non coincide con `Shell:MediaHost`. Nessun indirizzo del server finisce nel pacchetto: lo scrive `enroll` sul pilota.

> DA VERIFICARE la prima volta: `dotnet publish -r win-x64` può aggiungere la sezione `win-x64` ai `packages.lock.json` di agente e shell. Controlla `git status`: se sono cambiati, verifica il diff e versionali.

## 3. Copia sul PC pilota

Copia su una chiavetta `artifacts/station/` (rinominala `station`) e l'intera cartella `scripts/station/` (rinominala `station-scripts`). Sul pilota mettile in una cartella dell'amministratore, **non** scrivibile dal cliente (per esempio il Desktop dell'amministratore): lo script installa quello che trova lì.

Se PowerShell blocca gli script copiati ("non è firmato digitalmente"), sbloccali solo per questi file: `Get-ChildItem <cartella>\station-scripts -Recurse | Unblock-File`. Non cambiare i criteri di esecuzione della macchina.

## 4. Installazione

PowerShell 7 **come amministratore**, nella cartella `station-scripts`.

**Prima della prima installazione (piano 053):** se `C:\ProgramData\Underdome` esiste già da prove precedenti, rimuovila (sul pilota non ci sono ancora dati da conservare; la registrazione con `enroll` del paragrafo 5 va comunque rifatta). Una radice lasciata da prove vecchie può contenere file del cliente o essere un collegamento: lo script si fermerebbe con un messaggio.

```powershell
Get-Service Underdome.Agent -ErrorAction SilentlyContinue | Stop-Service   # se esiste da prove precedenti
Remove-Item -LiteralPath "$env:ProgramData\Underdome" -Recurse -Force      # solo se esiste
```

```powershell
./Install-UnderdomeStation.ps1 -PackagePath <cartella>\station -ClientUserName Cliente -WhatIf
```

Controlla l'elenco "What if": verifiche, arresto del servizio (solo se esiste), copia in `%ProgramFiles%\Underdome`, ACL, `Agent\appsettings.Local.json`, radice dei dati `%ProgramData%\Underdome`, servizio, ripristino, sorgenti del registro eventi. Poi:

```powershell
./Install-UnderdomeStation.ps1 -PackagePath <cartella>\station -ClientUserName Cliente
```

Lo script chiede conferma per ogni passo (rispondi `S`, o `T` per "Sì a tutti"). Cosa fa:

| Passo | Risultato |
| --- | --- |
| Verifiche | amministratore; pacchetto completo; `Cliente` esiste e **non** è in Administrators (confronto per SID); WebView2 presente (altrimenti avviso); cartella d'installazione nuova, vuota o già nostra (marcatore `.underdome-station`); `-DataRoot` uguale alla cartella padre di `Agent:DataDirectory` del pacchetto; `%ProgramData%\Underdome` e, se esistono, `Agent`, `Cache`, `Cache\media`: né collegamenti (junction o simbolici) né create da un utente diverso da SYSTEM o Administrators, altrimenti lo script si ferma **prima di qualunque modifica** con un messaggio che chiede di controllarle e rimuoverle a mano |
| Copia | `%ProgramFiles%\Underdome\Agent`, `\Shell`, `\ClientUi` sostituiti per intero; un `appsettings.Local.json` già installato resta |
| ACL | `SYSTEM` e `Administrators` controllo completo, `Users` lettura ed esecuzione, ereditarietà disattivata |
| Configurazione | `Agent\appsettings.Local.json` (solo se manca) con `Agent:ClientUserName` e `Agent:Shell:ExecutablePath`; nessun segreto, nessun consenso alla pulizia parziale |
| Radice dei dati | `%ProgramData%\Underdome` creata **già protetta** (nessun istante con l'ACL ereditata da `ProgramData`), oppure ACL riallineata se diversa: `SYSTEM` e `Administrators` controllo completo ereditato, `Cliente` solo lettura ed esecuzione sulla sola cartella, ereditarietà disattivata (piano 053). Proprietario `BUILTIN\Administrators` impostato dallo script; verifica subito dopo la creazione (tipo, proprietario, ACL): se la radice risulta cambiata nel frattempo (collegamento, altro proprietario, ACL diversa) lo script si ferma con "è cambiata durante la creazione" e il servizio **non** viene creato; in quel caso controlla e rimuovi la radice a mano e ripeti (piano 055). Una radice già esistente e sicura non cambia proprietario. `-DataRoot` deve stare direttamente in `ProgramData`. `Agent`, `Cache` e `Cache\media` le crea l'agente al primo avvio (piano 052) |
| Servizio | `Underdome.Agent` (nome da `Agent:ServiceName`), `LocalSystem`, avvio automatico; ripristino: riavvio dopo 1 s, 1 s, 5 s (azzeramento dopo 24 h), anche quando l'agente esce con codice diverso da 0 (`failureflag`) |
| Registro eventi | sorgenti `Underdome.Agent` e `Underdome.Shell` nel registro Application |

Il servizio **non** parte: prima va registrata la postazione. Parametri facoltativi: `-InstallRoot` (altra cartella; i percorsi nell'`appsettings.json` della shell vengono allineati), `-DataRoot` (radice dei dati, predefinita `%ProgramData%\Underdome`: deve coincidere con la cartella padre di `Agent:DataDirectory`), `-ServiceName`, `-Start`.

Subito dopo l'installazione, **prima** di `enroll` e dell'avvio del servizio, controlla la radice dei dati:

```powershell
icacls "$env:ProgramData\Underdome"
```

Attese solo tre voci, nessuna con `(I)` (ereditata): `NT AUTHORITY\SYSTEM:(OI)(CI)(F)`, `BUILTIN\Administrators:(OI)(CI)(F)`, `<PC>\Cliente:(RX)` (nomi in italiano se Windows è in italiano). Nessuna voce per `Users`, `Authenticated Users`, `Everyone`, `INTERACTIVE` o `CREATOR OWNER`. Come `Cliente`, creare un file o una cartella in `C:\ProgramData\Underdome` fallisce con "Accesso negato" (SC-01, SC-07).

## 5. Registrazione della postazione (`enroll`, una volta)

1. Nel pannello, sulla postazione del pilota, genera il **codice di registrazione** (oppure sul tablet, prompt elevato: `Underdome.Server.exe admin enrollment-code --station <n>`). Vale 10 minuti, una volta sola.
2. Sul pilota, PowerShell 7 come amministratore:

   ```powershell
   & "$env:ProgramFiles\Underdome\Agent\Underdome.Agent.exe" enroll --server https://<IP-o-nome-del-tablet>:<porta> --ca-file <cartella>\root.cer --ca-sha256 <impronta di root.cer.sha256.txt>
   ```

3. Quando richiesto, **digita il codice** (non viene mostrato). Non passarlo con `--code`: finirebbe nella cronologia dei comandi.
4. Atteso: "Postazione N registrata."; il pannello mostra il MAC giusto. Token (cifrato), CA e `agent.settings.json` stanno in `%ProgramData%\Underdome\Agent`, leggibili solo da `SYSTEM` e `Administrators`.

## 6. Consenso alla pulizia parziale (solo pilota, facoltativo)

Finché mancano i passi di pulizia di M6 (profilo usa-e-getta, launcher), a fine sessione la postazione torna `Pronta` solo con il consenso esplicito (Q69). **Solo sul pilota e solo con account di prova**, aggiungilo a mano in `%ProgramFiles%\Underdome\Agent\appsettings.Local.json` (con il Blocco note avviato come amministratore), dentro `"Agent"`:

```json
"Cleanup": { "PartialCleanupAcknowledged": true }
```

Lo script non lo scrive mai. Una reinstallazione conserva il file.

## 7. Avvio e controlli

```powershell
Start-Service Underdome.Agent
Get-CimInstance Win32_Service -Filter "Name='Underdome.Agent'" | Select-Object Name, State, StartMode, StartName, PathName
icacls "$env:ProgramFiles\Underdome"
```

Attesi: `Running`, `Auto`, `LocalSystem`, percorso tra virgolette; `icacls` mostra solo `NT AUTHORITY\SYSTEM:(OI)(CI)(F)`, `BUILTIN\Administrators:(OI)(CI)(F)` e `BUILTIN\Users:(OI)(CI)(RX)` (nomi in italiano se Windows è in italiano).

Accedi come `Cliente`: l'agente avvia la shell a schermo intero nella sessione del cliente.

### Raccolta dei log

```powershell
Get-WinEvent -FilterHashtable @{ LogName = 'Application'; ProviderName = 'Underdome.Agent', 'Underdome.Shell' } -MaxEvents 200 |
    Select-Object TimeCreated, ProviderName, Id, LevelDisplayName, Message |
    Export-Csv "$env:USERPROFILE\Desktop\underdome-log.csv" -NoTypeInformation -Encoding utf8
```

Nei log non ci sono token, codici o PIN: puoi allegarli a una segnalazione.

## 8. Collaudo del piano 046

Annota esito, data e versione in `docs/06-collaudo-pilota.md`.

1. [ ] `Install-UnderdomeStation.ps1 -WhatIf`, poi installazione reale: servizio `Underdome.Agent` presente, `Auto`, `LocalSystem` (paragrafo 7).
2. [ ] Riavvio del PC **senza accedere**: dal tablet, il pannello mostra la postazione `Online`; dopo l'accesso, `Get-Service Underdome.Agent` era già `Running` (AG-01; l'ora del primo evento `Underdome.Agent` nel registro precede l'accesso).
3. [ ] `Stop-Process -Name Underdome.Agent -Force` da amministratore: il servizio riparte da solo entro pochi secondi (AG-01).
4. [ ] `icacls "$env:ProgramFiles\Underdome"`: `Users` solo lettura ed esecuzione; come `Cliente`, creare un file in `%ProgramFiles%\Underdome\Agent` fallisce con "Accesso negato" (SC-01).
5. [ ] `Uninstall-UnderdomeStation.ps1` e reinstallazione (paragrafi 4 e 7, senza nuovo `enroll`): la postazione torna `Online` con lo stesso numero, senza nuova registrazione (dati conservati, NF-08).
6. [ ] Piano 053: dopo l'installazione e prima dell'avvio del servizio, `icacls "$env:ProgramData\Underdome"` mostra solo le tre voci del paragrafo 4, senza `(I)`; come `Cliente` non si crea nulla nella radice. Poi avvio del servizio e verifica delle sottocartelle `Agent`, `Cache`, `Cache\media` (collaudo del piano 052, passo 2). Una reinstallazione non cambia l'ACL della radice (già quella attesa). Piano 055, sempre prima dell'avvio del servizio: `(Get-Acl "$env:ProgramData\Underdome").Owner` → `BUILTIN\Administrators` (nome in italiano se Windows è in italiano); dopo l'avvio del servizio `Agent`, `Cache` e `Cache\media` hanno proprietario `NT AUTHORITY\SYSTEM` (passo C1, paragrafo 14, passo 6).
7. [ ] Piano 053, rifiuto (solo con l'utente, a servizio fermo): rinominare `C:\ProgramData\Underdome` in `Underdome.prova`, creare una junction (`New-Item -ItemType Junction -Path C:\ProgramData\Underdome -Target C:\ProgramData\Underdome.prova`) e rilanciare `Install-UnderdomeStation.ps1 -WhatIf`: lo script si ferma con "è un collegamento", senza modifiche (`icacls` di `Underdome.prova` uguale prima e dopo). Ripristinare (`[System.IO.Directory]::Delete('C:\ProgramData\Underdome')` toglie solo la junction, poi rinominare `Underdome.prova` in `Underdome`).

Dopo questi passi: ambiente dei processi del cliente (paragrafo 13), cartelle in `ProgramData` (paragrafo 14) e shell sorvegliata con la pipe (paragrafo 15). Per "Riprova pulizia" (passo 6 del collaudo delle cartelle e collaudo del piano 050) vale la sezione qui sotto.

### Riprova pulizia (piani 050, 052, 056)

Sostituisce il collaudo del piano 050 ("cavo staccato, Riprova pulizia, cavo ricollegato: torna `Pronta`"), che era sbagliato: con il cavo già staccato il comando non arriva all'agente, l'agente non pulisce e dopo la scadenza la postazione **deve** restare `Bloccata` (D-22). Il caso "esito perso dopo una pulizia vera" non si riproduce a mano in modo affidabile ed è coperto dai test automatici dei piani 050 e 056.

Preparazione (tablet e PC pilota): server e agente aggiornati; consenso alla pulizia parziale **assente** (paragrafo 6: nessuna riga `Cleanup` in `appsettings.Local.json`); apri e chiudi una sessione dal pannello (Termina sessione, Chiudi conto) finché la postazione è `Bloccata`. Per leggere il registro del server, sul tablet:

```powershell
Get-WinEvent -FilterHashtable @{ LogName = 'Application'; ProviderName = 'UnderdomeServer'; Id = 1364 } -MaxEvents 20 -ErrorAction SilentlyContinue |
    Select-Object TimeCreated, Message
```

L'evento 1364 (`Warning`, `CleanupStartedWhileBlocked`) indica una pulizia arrivata con la postazione `Bloccata` e **non** collegata a un "Riprova pulizia"; il messaggio riporta il motivo (`no-candidate`, `expired-not-delivered`, `expired-too-late`). Il pannello oggi non mostra lo stato dei comandi (`Scaduto`, `Riuscito`) né il registro di controllo: si giudica dallo stato della postazione e dall'evento 1364.

1. **Caso normale** (SC-10, CV-01)
   1. [ ] Postazione `Bloccata` sul pannello, consenso assente.
   2. [ ] Imposta il consenso (paragrafo 6), poi da amministratore `Restart-Service Underdome.Agent`; attendi che il pannello mostri di nuovo la postazione `Online` e `Bloccata`.
   3. [ ] Dal pannello premi **Riprova pulizia**: la postazione passa a `Pulizia` e poi a `Pronta` entro pochi secondi.
   4. [ ] Nessun evento 1364 nuovo sul tablet.
2. **Cavo staccato prima di premere** (D-22, piano 056)
   1. [ ] Riporta la postazione in `Bloccata`: togli il consenso e `Restart-Service Underdome.Agent`, apri e chiudi una sessione dal pannello; poi rimetti il consenso, riavvia di nuovo l'agente e attendi `Online` e `Bloccata` sul pannello.
   2. [ ] Stacca il cavo di rete del PC pilota e premi **subito** **Riprova pulizia**, mentre il pannello mostra ancora la postazione `Online` (con la postazione `Offline` il pulsante è disattivato; il server se ne accorge entro circa 30 s). Sul server il comando può restare in attesa o risultare consegnato: l'invio su una connessione già morta non arriva all'agente.
   3. [ ] Con il cavo ancora staccato attendi almeno 60 s (il comando scade dopo 30 s; la postazione diventa `Offline` sul pannello).
   4. [ ] Ricollega il cavo: la postazione torna `Online` e **resta `Bloccata`** (nessun passaggio da `Pulizia`, anche dopo qualche minuto); sul tablet l'evento 1364 è assente (nessuna pulizia è partita) oppure, se presente, ha un motivo fra quelli sopra (nessun collegamento).
   5. [ ] Con il consenso impostato, premi di nuovo **Riprova pulizia**: `Pulizia` → `Pronta`.
3. **Senza consenso alla pulizia parziale** (SC-10)
   1. [ ] Postazione `Bloccata`; togli la riga `Cleanup` da `appsettings.Local.json` (o mettila a `false`) e `Restart-Service Underdome.Agent`.
   2. [ ] Premi **Riprova pulizia**: `Pulizia` → di nuovo `Bloccata`, con l'avviso di pulizia non completata sul pannello.

Annota esiti, data e versioni in `docs/06-collaudo-pilota.md` (voce 15). Alla fine rimetti il consenso come prima del collaudo.

Poi il collaudo completo di M4 del paragrafo 12 (piani 036–047).

## 9. Aggiornamento e disinstallazione

**Aggiornamento**: rigenera il pacchetto (paragrafo 2), copialo e ripeti l'installazione con `-Start`. Il servizio viene fermato prima della copia; registrazione, dati e `appsettings.Local.json` restano.

**Disinstallazione** (PowerShell 7 come amministratore):

```powershell
./Uninstall-UnderdomeStation.ps1 -WhatIf
./Uninstall-UnderdomeStation.ps1               # servizio, programmi e sorgenti del registro eventi; i dati restano
./Uninstall-UnderdomeStation.ps1 -RemoveData   # anche %ProgramData%\Underdome: servirà un nuovo enroll
```

La cartella d'installazione si cancella per intero solo se contiene il marcatore `.underdome-station`; altrimenti solo `Agent`, `Shell` e `ClientUi`. La postazione resta nel pannello: per toglierla del tutto revoca il token dal pannello.

## 10. Sul PC di sviluppo: postazione locale

```powershell
./scripts/dev.ps1 -Only Station -StationNumber <n> -WhatIf   # mostra i comandi
./scripts/dev.ps1 -Only Station -StationNumber <n>           # prima volta: PowerShell come Amministratore (D-29)
./scripts/dev.ps1 -Only Station                              # volte successive: utente normale
```

Avvia il server (se non risponde già), compila `client-ui`, compila agente e shell in Debug e apre una finestra con l'agente da console (`DOTNET_ENVIRONMENT=Development`, `SessionMode = CurrentUser`), che avvia la shell con il tuo utente e `Shell:ClientUiDirectory` = `web/client-ui/dist`. Alla prima volta genera il codice con `admin enrollment-code --station <n>` e lo passa a `enroll` **solo su stdin**; la registrazione si salva in `Agent:DataDirectory` di `src/Underdome.Agent/appsettings.Development.json`. Non installa servizi e non cambia nulla di Windows. Usa un numero di postazione diverso da quelli dei `FakeAgent`.

## 11. Da verificare sul PC pilota

- `Get-LocalGroupMember` in PowerShell 7: con membri orfani o account Microsoft Entra nel gruppo Administrators può fallire; in quel caso lo script si ferma e chiede di controllare a mano.
- ACL: `icacls` dopo l'installazione mostra solo le tre voci, propagate a tutti i file.
- Radice dei dati (piano 053): `icacls "$env:ProgramData\Underdome"` subito dopo l'installazione mostra solo SYSTEM e Administrators `(OI)(CI)(F)` e `Cliente:(RX)`, nessuna `(I)`; dopo il primo avvio dell'agente l'ACL della radice resta uguale (l'agente non la riapplica, segno che le due definizioni coincidono). Se cambia, annotare l'output di `icacls` prima e dopo.
- Account Administrator integrato (piano 055): se sul pilota è attivo, eseguire l'installazione **anche** una volta con quell'account (PowerShell 7 come amministratore), a radice rimossa prima (paragrafo 4). Atteso: `(Get-Acl "$env:ProgramData\Underdome").Owner` → `BUILTIN\Administrators`, l'agente parte e nel registro eventi non compare l'evento 1013 `DataDirectoryUnsafe` con motivo `untrusted-owner`. Se l'account non è attivo, annotare "non provato" in `docs/06-collaudo-pilota.md`.
- Riavvio con `failureflag`: un'uscita con codice diverso da 0 (per esempio configurazione non valida, codice 3) fa ripartire il servizio ogni 5 s finché non si corregge; per fermarlo `Stop-Service Underdome.Agent`.

## 12. Collaudo M4 sul PC pilota (piano 047)

Ultima prova di M4: agente e shell installati insieme ai 4 giochi con anticheat. Si fa **solo sul PC pilota** (D-15), dall'utente o da Max, con il pacchetto generato da `publish-station.ps1`. Gli esiti si scrivono nel modello di `docs/06-collaudo-pilota.md` (data, versione, esito, note), una riga per voce, **in quest'ordine**.

Prima di partire, sul PC di sviluppo: `./scripts/test.ps1` verde. Dopo `./scripts/publish-station.ps1` riesegui anche `dotnet test tests/Underdome.Agent.Tests`: il test `PublishedStation_HasOnlyAllowedNativeBinaries_AndNoDrivers` controlla `artifacts/station` (nessun driver, DLL native solo `e_sqlite3.dll` e `WebView2Loader.dll`, eseguibili nativi solo gli apphost di agente e shell). Annota la versione del pacchetto (data della build o commit) nella colonna "Versione".

| # | Prova | Come | Atteso (requisiti) |
| --- | --- | --- | --- |
| 1 | Installazione e avvio senza accesso | Paragrafi 4, 7 e 8 (piano 046) | Servizio `Auto`, `LocalSystem`, `Running` prima dell'accesso; postazione `Online`; riparte dopo `Stop-Process -Force`; ACL corrette (AG-01, SC-01, NF-08) |
| 2 | Registrazione, collegamento, cavo staccato | `enroll` (paragrafo 5); cavo di rete staccato 2 minuti con una sessione aperta, poi riattaccato (piani 036, 037) | MAC giusto nel pannello; `Offline` e poi `Online` entro ~30 s dal riattacco; nessun evento perso, tempo riconciliato (AG-02, TR-04, WL-01) |
| 3 | Sessione completa con pulizia | Richiesta di accesso dalla postazione, accettazione, "Termina sessione", "Chiudi conto"; con e senza il consenso del paragrafo 6 (piano 038) | Senza consenso `Blocked`; con consenso `Ready`; "Invia messaggio" compare sulla postazione (AG-03, AG-04, AG-05) |
| 4 | Catalogo e installati | Catalogo con Fortnite, League of Legends, Warzone, Rocket League, Steam, Discord; poi tablet spento e riavvio della postazione (piano 039) | Installate solo le voci presenti; catalogo e copertine disponibili anche senza tablet (FE-09, FE-10) |
| 5 | Shell | Accesso come `Cliente`; Gestione attività → Dettagli, colonna "Elevato"; da amministratore terminare `Underdome.Shell.exe` **3 volte** misurando il tempo nel Visualizzatore eventi; poi 6 volte in un minuto (piani 040, 042) | Schermo intero senza bordi, non in primo piano fisso, "Elevato" = No; riavvio ≤ 3000 ms in tutte e 3 le misure (annotare l'`ElapsedMs` dell'evento 1754 `ShellRestarted`); nessun evento 1753 `ShellStartFailed` (se compare, annotare il codice Win32: sul PC di sviluppo Windows ha negato a volte `CreateProcess` con Win32 5 a un eseguibile non firmato); avviso `shell-crash-loop` nel pannello (AG-06, AG-08, SC-01) |
| 6 | Pipe | Con l'utente `Cliente`, da PowerShell, un client della pipe `Agent:Pipe:Name` che non è la shell; poi con un secondo utente standard (piano 041) | Client estraneo disconnesso con avviso `pipe-client-rejected`; secondo utente: accesso negato (SC-01) |
| 7a | Fortnite (EAC) | Vedi "Prova per ciascun gioco" sotto | Tutte le voci della prova verdi (NF-01, AG-07, AG-09, AG-10, AG-11, TR-03) |
| 7b | League of Legends (Vanguard) | Come 7a | Come 7a |
| 7c | Warzone (Ricochet) | Come 7a | Come 7a |
| 7d | Rocket League | Come 7a | Come 7a |
| 8 | Alimentazione | Con la postazione `Ready`: "Spegni" dal pannello, poi Wake-on-LAN dal pannello; "Riavvia"; "Termina sessione e spegni" con una sessione aperta (piano 045) | Spenta entro ~15 s, poi `Online` entro 3 minuti passando da `Avvio` e `Pulizia`; riavvio con ritorno a `Ready`; conto, pulizia e spegnimento in quest'ordine (WL-05, WL-03, D-20) |
| 9 | CPU e memoria durante una partita | Comandi sotto, durante la partita di uno dei giochi (prima misura; quella definitiva è in M7) | Agente e shell < 1% CPU in media e < 300 MB insieme (NF-03) |
| 10 | Prove di fuga | Win, Win+R, Ctrl+Shift+Esc, Alt+Tab, Ctrl+Alt+Canc, AppLocker | **Non in M4**: scrivere "rimandate a M6" (AG-13, SC-03, SC-04) |

### Prova per ciascun gioco (voci 7a–7d)

1. Dalla shell, "Avvia" sulla voce del gioco: il launcher si apre; durante accesso e aggiornamenti il pannello mostra la sessione **senza** tempo partito.
2. All'apertura del gioco il tempo parte (TR-03): annota il ritardo tra la comparsa del gioco e la partenza del tempo (atteso 2–4 s).
3. Una partita **completa**, senza espulsioni, errori né avvisi dell'anticheat (NF-01, AG-11). Se l'anticheat reagisce, la voce è rossa: annota il messaggio esatto e l'ora.
4. Avviato lo stesso gioco dall'interno del launcher, senza "Avvia": il tempo parte lo stesso. Aperti solo Steam o Discord: il tempo non parte.
5. "Chiudi app" dal pannello durante la partita: annota se il gioco si chiude con `WM_CLOSE` o solo con la terminazione, e se l'anticheat segnala qualcosa (AG-10).
6. Dal registro eventi (`Underdome.Agent`): annota il nome reale del processo, il percorso, se `QueryFullProcessImageName` sul processo del gioco riesce o è negato, e se `PROCESS_TERMINATE` è stato concesso (Q64). Un diniego **non** è un errore dell'agente: vale solo il nome del file e, se la chiusura fallisce, la postazione va in `Blocked` (SC-10).

### Misura di CPU e memoria (voce 9)

Da PowerShell come amministratore, con la partita in corso da almeno 2 minuti:

```powershell
$cores = [Environment]::ProcessorCount
foreach ($name in 'Underdome.Agent', 'Underdome.Shell') {
    $samples = (Get-Counter "\Process($name)\% Processor Time" -SampleInterval 5 -MaxSamples 12).CounterSamples
    $cpu = ($samples | Measure-Object CookedValue -Average).Average / $cores
    $mb = (Get-Process -Name $name).WorkingSet64 / 1MB
    '{0}: CPU media {1:N2}% - memoria {2:N0} MB' -f $name, $cpu, $mb
}
Get-Process -Name msedgewebview2 -ErrorAction SilentlyContinue | Measure-Object WorkingSet64 -Sum |
    ForEach-Object { 'WebView2: {0:N0} MB' -f ($_.Sum / 1MB) }
```

Con Windows in italiano il contatore si chiama `\Processo(<nome>)\% Tempo processore`. Annota i tre valori nella voce 9.

### Esito

"Passato" solo con tutte le voci da 1 a 9 verdi (la 10 è rimandata a M6), come da `pilot-pc-checklist`. Altrimenti apri un problema con l'ID del requisito (per un anticheat che reagisce: `AG-11` e il piano coinvolto) e **non** estendere a 3 postazioni.

## 13. Collaudo: ambiente dei processi del cliente (piani 051 e 054)

Verifica che un cliente non possa far caricare codice suo nella shell, nei launcher e nei giochi con le variabili d'ambiente (SC-01, SC-03, SC-04, AG-07, Q87). Da M4 l'agente passa ai processi avviati come cliente **solo** le variabili dell'utente elencate in `Agent:ChildEnvironment:UserVariables` (`USERNAME`, `USERDOMAIN`, `USERPROFILE`, `HOMEDRIVE`, `HOMEPATH`, `APPDATA`, `LOCALAPPDATA`, `TEMP`, `TMP`, `PUBLIC`, `SESSIONNAME`, `LOGONSERVER`, `OneDrive`) e le cartelle correnti delle unità; tutte le altre variabili vengono dalla macchina, con i valori della macchina.

Serve: agente e shell installati (paragrafi 4–7), servizio avviato, utente `Cliente`, **Process Explorer** (Sysinternals) copiato in una cartella dell'amministratore, almeno un gioco installato. Prima del lockdown di M6 il cliente può ancora aprire PowerShell e Gestione attività: è quello che serve per questa prova.

1. [ ] **A1 – Variabili del cliente.** Accedi come `Cliente`, apri PowerShell (Esplora risorse è ancora raggiungibile in M4) e imposta, una riga alla volta:

   ```powershell
   setx NODE_OPTIONS "--require C:\Users\Cliente\x.js"
   setx ELECTRON_RUN_AS_NODE 1
   setx QT_PLUGIN_PATH C:\Users\Cliente\qt
   setx JAVA_TOOL_OPTIONS -javaagent:x.jar
   setx __COMPAT_LAYER RunAsInvoker
   setx PATHEXT ".COM;.EXE;.EVIL"
   setx DOTNET_STARTUP_HOOKS C:\Users\Cliente\x.dll
   setx WEBVIEW2_ADDITIONAL_BROWSER_ARGUMENTS --remote-debugging-port=9222
   setx DOTNET_ENVIRONMENT Development
   setx ProgramFiles C:\Users\Cliente\pf
   setx COR_ENABLE_PROFILING 1
   ```

   Atteso: ogni riga risponde "OPERAZIONE RIUSCITA" (`SUCCESS`). I file indicati non devono esistere: basta il nome.
2. [ ] **A2 – Nuovo accesso.** Disconnetti `Cliente` (Start → utente → Disconnetti) e accedi di nuovo. Atteso: la shell parte normalmente a schermo intero (nessun errore, nessuna finestra di console).
3. [ ] **A3 – Ambiente dei processi.** Dalla home della shell avvia **Discord** e un launcher (per esempio Steam). Poi, come amministratore (Cambia utente → amministratore, oppure "Esegui come amministratore" dal menu di Process Explorer), apri Process Explorer, doppio clic su `Underdome.Shell.exe` → scheda **Environment**; ripeti per `Discord.exe` e per il processo del launcher (`steam.exe`). Atteso, per tutti e tre:
   - nessuna delle variabili di A1 (`NODE_OPTIONS`, `ELECTRON_RUN_AS_NODE`, `QT_PLUGIN_PATH`, `JAVA_TOOL_OPTIONS`, `__COMPAT_LAYER`, `DOTNET_STARTUP_HOOKS`, `WEBVIEW2_ADDITIONAL_BROWSER_ARGUMENTS`, `DOTNET_ENVIRONMENT`, `COR_ENABLE_PROFILING`);
   - `PATHEXT` uguale a quello della macchina (`.COM;.EXE;.BAT;.CMD;.VBS;.VBE;.JS;.JSE;.WSF;.WSH;.MSC`), `ProgramFiles` = `C:\Program Files`;
   - `USERPROFILE` = `C:\Users\Cliente`, `APPDATA` = `C:\Users\Cliente\AppData\Roaming`, `TEMP` = `C:\Users\Cliente\AppData\Local\Temp` (quelli del cliente, non quelli di SYSTEM).

   Se una variabile di A1 compare, la voce è rossa: annota nome e processo.
4. [ ] **A4 – Launcher e giochi (Q87).** Dalla home avvia, uno alla volta, **Steam, Epic Games Launcher, Riot Client, Battle.net, EA app, Ubisoft Connect e Discord** (quelli presenti nel catalogo; se una voce manca nel catalogo, aggiungila dal pannello o annota "non provato"). Per ciascuno annota in `docs/06-collaudo-pilota.md`: parte sì/no, mostra la schermata di accesso sì/no, avvia un gioco installato sì/no/non applicabile.

   Se un launcher non parte o si comporta in modo diverso: annota il messaggio esatto; avvialo a mano da amministratore con "Esegui come altro utente" → `Cliente` e confronta in Process Explorer (scheda Environment) le variabili che ha in più rispetto a quello avviato dalla shell. Annota il nome della variabile mancante e **non** aggiungerla all'elenco: si aggiunge solo con un piano (la configurazione `Agent:ChildEnvironment:UserVariables` è in `appsettings.json`; i nomi pericolosi fermano l'agente con codice 3).
5. [ ] **A5 – Porta di debug e trascinamento (piano 051).** Da PowerShell del cliente:

   ```powershell
   netstat -ano | findstr 9222
   ```

   Atteso: nessuna riga (la shell non ha aperto la porta di debug di WebView2). Poi trascina un file (per esempio un `.txt` da una chiavetta o dal Desktop) sulla finestra della shell. Atteso: non si apre nulla, la shell resta sulla home.
6. [ ] **A6 – Pulizia.** Come `Cliente`, togli le variabili (in M6 lo farà il profilo usa-e-getta):

   ```powershell
   'NODE_OPTIONS','ELECTRON_RUN_AS_NODE','QT_PLUGIN_PATH','JAVA_TOOL_OPTIONS','__COMPAT_LAYER','PATHEXT',
   'DOTNET_STARTUP_HOOKS','WEBVIEW2_ADDITIONAL_BROWSER_ARGUMENTS','DOTNET_ENVIRONMENT','ProgramFiles','COR_ENABLE_PROFILING' |
       ForEach-Object { reg delete HKCU\Environment /v $_ /f }
   ```

   Atteso: "Operazione completata" per ogni nome. Disconnetti e riaccedi.

Esito: verde se A1–A6 sono verdi e tutti i launcher presenti partono come prima. In caso contrario apri un problema con `SC-04` (variabile passata) o `AG-07` (launcher rotto) e il piano 054.

## 14. Collaudo: cartelle in `ProgramData` (piani 052, 053 e 054)

Verifica che `C:\ProgramData\Underdome` e le sue sottocartelle non siano modificabili dal cliente e che l'agente non segua collegamenti preparati da altri (SC-01, SC-07, FE-11, D-31, Q89). La radice la crea lo script d'installazione (piano 053, proprietario `Administrators`); `Agent`, `Cache` e `Cache\media` le crea l'agente al primo avvio con proprietario **SYSTEM** esplicito e le riverifica subito dopo averle create (piano 054). La radice dei dati deve stare **direttamente** in `C:\ProgramData` (per esempio `C:\ProgramData\Underdome`): un `Agent:DataDirectory` altrove (anche su `D:`) ferma l'agente con codice 3.

1. [ ] **Installazione pulita.** A servizio fermo, se esiste, rimuovi la radice vecchia (paragrafo 4: sul pilota non ci sono ancora dati da conservare) e installa con `Install-UnderdomeStation.ps1` (paragrafo 4), registra (paragrafo 5) e avvia il servizio (paragrafo 7). Atteso: nel registro eventi (`Underdome.Agent`) l'evento 1009 `DataDirectoryReady` e nessun evento 1013 `DataDirectoryUnsafe` né 1014 `CacheDirectoryUnsafe`.
2. [ ] **ACL delle quattro cartelle.** PowerShell 7 come amministratore:

   ```powershell
   foreach ($p in 'C:\ProgramData\Underdome', 'C:\ProgramData\Underdome\Agent', 'C:\ProgramData\Underdome\Cache', 'C:\ProgramData\Underdome\Cache\media') {
       "== $p"; icacls $p
   }
   ```

   Atteso, nessuna voce con `(I)` (ereditata) e nessuna voce per `Users`, `Authenticated Users`, `Everyone`, `INTERACTIVE`, `CREATOR OWNER`:
   - radice e `Cache`: `NT AUTHORITY\SYSTEM:(OI)(CI)(F)`, `BUILTIN\Administrators:(OI)(CI)(F)`, `<PC>\Cliente:(RX)` (solo la cartella, senza `(OI)(CI)`);
   - `Agent`: solo `NT AUTHORITY\SYSTEM:(OI)(CI)(F)` e `BUILTIN\Administrators:(OI)(CI)(F)`;
   - `Cache\media`: SYSTEM e Administrators `(OI)(CI)(F)`, `<PC>\Cliente:(OI)(CI)(RX)`.

   (Nomi dei gruppi in italiano se Windows è in italiano.)
3. [ ] **Scrittura negata al cliente.** Come `Cliente`, in PowerShell:

   ```powershell
   Set-Content C:\ProgramData\Underdome\x.txt 'x'
   New-Item -ItemType Directory C:\ProgramData\Underdome\Cache\media2
   Set-Content C:\ProgramData\Underdome\Cache\media\x.png 'x'
   Get-ChildItem C:\ProgramData\Underdome\Agent
   ```

   Atteso: tutte e quattro falliscono con "Accesso negato" (`UnauthorizedAccessException`).
4. [ ] **Copertine.** Nella home della shell le voci del catalogo mostrano le copertine (la shell legge `Cache\media` attraversando radice e `Cache`).
5. [ ] **Rifiuto di un collegamento.** Solo con l'utente presente, PowerShell 7 come amministratore:

   ```powershell
   Stop-Service Underdome.Agent
   New-Item -ItemType Directory C:\ProgramData\Underdome\prova-junction | Out-Null
   icacls C:\ProgramData\Underdome\prova-junction > $env:TEMP\acl-prima.txt
   Rename-Item C:\ProgramData\Underdome\Cache\media media.vera
   New-Item -ItemType Junction -Path C:\ProgramData\Underdome\Cache\media -Target C:\ProgramData\Underdome\prova-junction | Out-Null
   Start-Service Underdome.Agent
   ```

   Attendi 30 s, poi:

   ```powershell
   icacls C:\ProgramData\Underdome\prova-junction > $env:TEMP\acl-dopo.txt
   Compare-Object (Get-Content $env:TEMP\acl-prima.txt) (Get-Content $env:TEMP\acl-dopo.txt)
   Get-WinEvent -FilterHashtable @{ LogName = 'Application'; ProviderName = 'Underdome.Agent'; Id = 1014 } -MaxEvents 3 | Select-Object TimeCreated, Message
   ```

   Atteso: `Compare-Object` non stampa nulla (ACL della cartella di prova invariata); evento 1014 `CacheDirectoryUnsafe` con motivo `reparse-point`; sul pannello l'avviso `unsafe-cache-directory`; nella shell le voci senza copertine; la postazione funziona per il resto (sessione, avvio dei giochi). Ripristina:

   ```powershell
   Stop-Service Underdome.Agent
   [System.IO.Directory]::Delete('C:\ProgramData\Underdome\Cache\media')   # toglie solo la junction
   Rename-Item C:\ProgramData\Underdome\Cache\media.vera media
   Remove-Item C:\ProgramData\Underdome\prova-junction
   Start-Service Underdome.Agent
   ```

   Atteso dopo il ripristino: copertine di nuovo visibili, nessun nuovo evento 1014.
6. [ ] **C1 – Proprietario delle cartelle create dall'agente (piano 054).** Con un'installazione pulita (passo 1: radice nuova, `Agent`, `Cache` e `media` create dall'agente al primo avvio), PowerShell 7 come amministratore:

   ```powershell
   foreach ($p in 'C:\ProgramData\Underdome', 'C:\ProgramData\Underdome\Agent', 'C:\ProgramData\Underdome\Cache', 'C:\ProgramData\Underdome\Cache\media') {
       '{0} -> {1}' -f $p, (Get-Acl -LiteralPath $p).Owner
   }
   ```

   Atteso: `Agent`, `Cache` e `Cache\media` → `NT AUTHORITY\SYSTEM`; la radice → `BUILTIN\Administrators` (creata dallo script, piano 055). ACL come al passo 2. Se una delle tre sottocartelle ha un altro proprietario (per esempio l'amministratore che ha fatto le prove precedenti), la radice non era pulita: ripeti dal passo 1.

Il passo 6 del collaudo del piano 052 ("Riprova pulizia" da `Pronta`) è la sezione "Riprova pulizia (piani 050, 052, 056)" del paragrafo 8.

## 15. Collaudo: shell sorvegliata e pipe (piano 054)

Verifica che la pipe dell'agente accetti **solo** la shell avviata (o adottata all'avvio) dall'agente e che una shell avviata a mano dal cliente, con il proprio ambiente, venga chiusa e sostituita (SC-01, AG-06, AG-07, AG-08, Q93). Si fa da utente `Cliente` prima del lockdown di M6 (Gestione attività e PowerShell raggiungibili).

Per leggere gli eventi dell'agente, da PowerShell come amministratore:

```powershell
Get-WinEvent -FilterHashtable @{ LogName = 'Application'; ProviderName = 'Underdome.Agent'; Id = 1753, 1754, 1755, 1760, 1853, 1855, 1861 } -MaxEvents 30 |
    Select-Object TimeCreated, Id, Message
```

Eventi: 1753 `ShellStarted`, 1754 `ShellRestarted` (con i millisecondi), 1755 `ShellAdopted`, 1760 `ForeignShellTerminated`, 1853 `PipeClientRejected`, 1855 `ShellConnected`, 1861 `PipeClientSuperseded`.

1. [ ] **B1 – Shell avviata a mano con il proprio ambiente.** Come `Cliente`, in PowerShell (una sola riga, così la copia a mano parte prima del riavvio dell'agente, che aspetta 500 ms):

   ```powershell
   $env:COR_ENABLE_PROFILING = '1'; Stop-Process -Name Underdome.Shell -Force; Start-Process "$env:ProgramFiles\Underdome\Shell\Underdome.Shell.exe"
   ```

   Atteso entro 3 s: la copia avviata a mano viene chiusa e resta una sola shell, quella dell'agente; evento 1760 `ForeignShellTerminated` con il PID della copia a mano, poi 1754 `ShellRestarted`; sul pannello l'avviso `foreign-shell` (una volta per sessione del cliente). Controllo: `Get-Process Underdome.Shell | Select-Object Id, StartTime` mostra un solo processo, con l'Id dell'ultimo evento 1754. Se invece non c'è nessun 1760 ma solo 1754, la copia a mano è partita dopo quella dell'agente ed è uscita da sola (istanza singola, piano 042): ripeti il comando. Nessun evento 1855 con il PID della copia a mano.
2. [ ] **B2 – Seconda copia con la shell dell'agente aperta.** Come `Cliente`:

   ```powershell
   Start-Process "$env:ProgramFiles\Underdome\Shell\Underdome.Shell.exe"; Start-Sleep 3; Get-Process Underdome.Shell | Select-Object Id, StartTime
   ```

   Atteso: la seconda copia esce subito (istanza singola), resta un solo processo con lo stesso Id di prima; nessun evento 1853 `PipeClientRejected`, nessun avviso sul pannello.
3. [ ] **B3 – Riavvio dell'agente con la shell aperta.** Da PowerShell come amministratore:

   ```powershell
   $before = (Get-Process Underdome.Shell).Id
   Restart-Service Underdome.Agent
   Start-Sleep 10
   (Get-Process Underdome.Shell).Id -eq $before
   ```

   Atteso: `True` (la shell non si chiude, nessuno schermo nero); evento 1755 `ShellAdopted` con quel PID e poi 1855 `ShellConnected` (la shell si ricollega alla pipe); nessun 1760, nessun 1853, nessun avviso sul pannello.
4. [ ] **B4 – Riavvio normale (AG-08).** Come `Cliente`, Gestione attività → Dettagli → `Underdome.Shell.exe` → Termina attività. Atteso: nuova shell a schermo intero entro 3 s; evento 1754 `ShellRestarted` con `ElapsedMs` ≤ 3000 (annotalo); nessun evento 1853 e nessun avviso `pipe-client-rejected` sul pannello (la shell che si ricollega mentre l'agente pubblica il nuovo PID viene accettata alla seconda verifica, entro `Agent:Pipe:SupervisedShellWaitMilliseconds` = 2000 ms).

Esito: verde se B1–B4 sono verdi. Un 1853 durante B2–B4 o la shell chiusa in B3 sono rossi: annota eventi e orari e apri un problema con `SC-01`/`AG-08` e il piano 054.
