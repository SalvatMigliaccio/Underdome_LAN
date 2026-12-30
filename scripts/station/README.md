# scripts/station — installazione di agente e shell, solo PC pilota

Script PowerShell 7 che installano, aggiornano e disinstallano agente (`Underdome.Agent`, servizio `LocalSystem`), shell (`Underdome.Shell`) e frontend (`web/client-ui`) **sul PC pilota** (piano 046, M4; AG-01, SC-01, NF-08). Sono il ponte verso l'installer vero, previsto in Fase 2 (NF-07, NF-08).

**Non eseguire mai sul PC di sviluppo.** Ogni script usa `SupportsShouldProcess` (`-WhatIf`, conferma per ogni passo) e ha test Pester con Mock; si esegue solo sul PC pilota, dall'utente, da PowerShell 7 avviato come amministratore (regola 6 di `CLAUDE.md`, D-15). Guida passo per passo: [`docs/guides/pilot-m4-agent-shell.md`](../../docs/guides/pilot-m4-agent-shell.md).

Non toccano utenti, shell di Windows, accesso automatico, criteri o AppLocker: quelli sono M6 (`scripts/lockdown`). Prima di disinstallare, annullare AppLocker e il lockdown con `scripts/lockdown/Remove-UnderdomeAppLocker.ps1` e `Remove-UnderdomeLockdown.ps1`; con `-RemoveData` la disinstallazione si ferma prima di qualunque modifica se in `%ProgramData%\Underdome\Lockdown` c'è ancora `backup.json` o `applocker-backup.json` (piano 080, M-7; gli archivi `*-<data>.json` non contano).

## File

| File | Cosa fa |
| --- | --- |
| `Install-UnderdomeStation.ps1` | Verifiche (amministratore, pacchetto, utente cliente esistente e non amministratore, WebView2), arresto del servizio, copia in `-InstallRoot`, ACL, `Agent\appsettings.Local.json` (solo se assente), radice dei dati `-DataRoot` (direttamente in `%ProgramData%`, predefinita `%ProgramData%\Underdome`) creata già protetta con proprietario `Administrators` e riverificata subito dopo la creazione (piano 055), oppure riallineata senza cambiarne il proprietario, con la stessa ACL che si aspetta l'agente; si ferma prima di ogni modifica se la radice o `Agent`, `Cache`, `Cache\media` sono collegamenti o di un altro proprietario (piano 053), servizio automatico con riavvio dopo errore, sorgenti del registro eventi, avvio con `-Start` |
| `Uninstall-UnderdomeStation.ps1` | Arresto e rimozione del servizio, rimozione di `-InstallRoot` e delle sorgenti del registro eventi; con `-RemoveData` anche `%ProgramData%\Underdome`, ma solo se non contiene un backup attivo del lockdown (`LockdownBackup` in `UnderdomeStation.psd1`, piano 080) |
| `UnderdomeStation.psd1` | Nomi delle cartelle e degli eseguibili, SID dell'ACL della radice dei dati, testi del servizio, azioni di ripristino, sorgenti del registro eventi, chiavi del WebView2 Runtime (NF-09, NF-10) |
| `tests/` | Test Pester: tutto simulato con Mock, file solo in `TestDrive` |

Il pacchetto lo produce `scripts/publish-station.ps1` sul PC di sviluppo, in `artifacts/station/` (`Agent\`, `Shell\`, `ClientUi\`, `SessionHost\`). `SessionHost\Underdome.SessionHost.exe` è il segnaposto che `scripts/lockdown/Set-UnderdomeLockdown.ps1` imposta come shell di Winlogon del cliente (piani 069 e 072): è obbligatorio nel pacchetto, si copia con la stessa ACL della shell (Users lettura ed esecuzione, ereditata da `-InstallRoot`) e si rimuove con la disinstallazione.

## Ordine di esecuzione (sul PC pilota)

1. `Install-UnderdomeStation.ps1 -PackagePath <pacchetto> -ClientUserName <utente> -WhatIf`, poi senza `-WhatIf`. Alla prima installazione rimuovere prima una `%ProgramData%\Underdome` rimasta da prove precedenti (guida, paragrafo 4).
2. `Underdome.Agent.exe enroll --server … --ca-file … --ca-sha256 …` da prompt elevato: il codice monouso si digita quando richiesto (mai sulla riga di comando).
3. `Start-Service Underdome.Agent` (o reinstallazione con `-Start`).

## Rollback

`Uninstall-UnderdomeStation.ps1` (dati conservati: una reinstallazione non chiede una nuova registrazione) oppure `Uninstall-UnderdomeStation.ps1 -RemoveData` (tutto rimosso: serve un nuovo `enroll`). La cartella d'installazione si cancella per intero solo se contiene il marcatore `.underdome-station` scritto dall'installazione; altrimenti si rimuovono solo `Agent`, `Shell` e `ClientUi`.

## Test

Dalla radice del repository, insieme agli altri con `./scripts/test.ps1`, oppure da soli:

```powershell
Invoke-Pester scripts/station -Output Detailed
```

I test caricano le funzioni degli script dall'AST e li eseguono solo con Mock di `New-Service`, `Set-Service`, `Stop-Service`, `Start-Service`, `Remove-Service`, `sc.exe`, `Set-Acl`, `Get-Acl`, creazione della cartella protetta, utenti, gruppi e registro eventi; le copie di file avvengono solo in `TestDrive` e nessun test legge o scrive il vero `%ProgramData%`.
