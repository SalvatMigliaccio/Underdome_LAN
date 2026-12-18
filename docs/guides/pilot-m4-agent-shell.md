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
| Radice dei dati | `%ProgramData%\Underdome` creata **già protetta** (nessun istante con l'ACL ereditata da `ProgramData`), oppure ACL riallineata se diversa: `SYSTEM` e `Administrators` controllo completo ereditato, `Cliente` solo lettura ed esecuzione sulla sola cartella, ereditarietà disattivata (piano 053). `Agent`, `Cache` e `Cache\media` le crea l'agente al primo avvio (piano 052) |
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
6. [ ] Piano 053: dopo l'installazione e prima dell'avvio del servizio, `icacls "$env:ProgramData\Underdome"` mostra solo le tre voci del paragrafo 4, senza `(I)`; come `Cliente` non si crea nulla nella radice. Poi avvio del servizio e verifica delle sottocartelle `Agent`, `Cache`, `Cache\media` (collaudo del piano 052, passo 2). Una reinstallazione non cambia l'ACL della radice (già quella attesa).
7. [ ] Piano 053, rifiuto (solo con l'utente, a servizio fermo): rinominare `C:\ProgramData\Underdome` in `Underdome.prova`, creare una junction (`New-Item -ItemType Junction -Path C:\ProgramData\Underdome -Target C:\ProgramData\Underdome.prova`) e rilanciare `Install-UnderdomeStation.ps1 -WhatIf`: lo script si ferma con "è un collegamento", senza modifiche (`icacls` di `Underdome.prova` uguale prima e dopo). Ripristinare (`[System.IO.Directory]::Delete('C:\ProgramData\Underdome')` toglie solo la junction, poi rinominare `Underdome.prova` in `Underdome`).

Vedi anche i collaudi dei piani 051 (ambiente della shell) e 052 (cartelle in `ProgramData`) nei rispettivi piani in `docs/plans/`.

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
