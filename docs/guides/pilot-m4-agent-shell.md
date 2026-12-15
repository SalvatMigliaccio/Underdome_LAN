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

PowerShell 7 **come amministratore**, nella cartella `station-scripts`:

```powershell
./Install-UnderdomeStation.ps1 -PackagePath <cartella>\station -ClientUserName Cliente -WhatIf
```

Controlla l'elenco "What if": verifiche, arresto del servizio (solo se esiste), copia in `%ProgramFiles%\Underdome`, ACL, `Agent\appsettings.Local.json`, servizio, ripristino, sorgenti del registro eventi. Poi:

```powershell
./Install-UnderdomeStation.ps1 -PackagePath <cartella>\station -ClientUserName Cliente
```

Lo script chiede conferma per ogni passo (rispondi `S`, o `T` per "Sì a tutti"). Cosa fa:

| Passo | Risultato |
| --- | --- |
| Verifiche | amministratore; pacchetto completo; `Cliente` esiste e **non** è in Administrators (confronto per SID); WebView2 presente (altrimenti avviso); cartella d'installazione nuova, vuota o già nostra (marcatore `.underdome-station`) |
| Copia | `%ProgramFiles%\Underdome\Agent`, `\Shell`, `\ClientUi` sostituiti per intero; un `appsettings.Local.json` già installato resta |
| ACL | `SYSTEM` e `Administrators` controllo completo, `Users` lettura ed esecuzione, ereditarietà disattivata |
| Configurazione | `Agent\appsettings.Local.json` (solo se manca) con `Agent:ClientUserName` e `Agent:Shell:ExecutablePath`; nessun segreto, nessun consenso alla pulizia parziale |
| Servizio | `Underdome.Agent` (nome da `Agent:ServiceName`), `LocalSystem`, avvio automatico; ripristino: riavvio dopo 1 s, 1 s, 5 s (azzeramento dopo 24 h), anche quando l'agente esce con codice diverso da 0 (`failureflag`) |
| Registro eventi | sorgenti `Underdome.Agent` e `Underdome.Shell` nel registro Application |

Il servizio **non** parte: prima va registrata la postazione. Parametri facoltativi: `-InstallRoot` (altra cartella; i percorsi nell'`appsettings.json` della shell vengono allineati), `-ServiceName`, `-Start`.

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

Poi le prove sul pilota dei piani 036–045 (sezione "Collaudo sul PC pilota" di ciascun piano: registrazione, collegamento e coda offline, comandi e pulizia, catalogo, supervisione della shell, pipe, WebView2, frontend, avvio dei giochi, chiusura delle app) e la verifica anticheat del piano 047.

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
- Riavvio con `failureflag`: un'uscita con codice diverso da 0 (per esempio configurazione non valida, codice 3) fa ripartire il servizio ogni 5 s finché non si corregge; per fermarlo `Stop-Service Underdome.Agent`.
