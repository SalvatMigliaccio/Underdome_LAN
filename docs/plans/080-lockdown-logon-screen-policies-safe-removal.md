# 080 – Lockdown: criteri della schermata di accesso (M-3), ripristino e disinstallazione prudenti (M-4, M-7)

## 1. Obiettivo

Completare il lockdown del 072 con i criteri della schermata di accesso indicati dalla revisione di sicurezza di M6 (niente spegnimento senza accesso, soglia di blocco degli account, nomi utente non mostrati, niente esecuzione automatica dai supporti) e rendere prudenti rimozione e disinstallazione: il backup del lockdown si archivia solo se tutto è stato ripristinato, e la disinstallazione con `-RemoveData` non cancella i backup del lockdown o di AppLocker.

## 2. Requisiti

- Milestone **M6**, casella 1 (script di lockdown) e "Rilievi di sicurezza" (revisione dei piani 069–075: **M-3**, **M-4**, **M-7**).
- **AG-13**, **SC-01**, **SC-02**, **SC-03**, **SC-04**, **AG-05**, **NF-08**, **NF-09**, **NF-10**, **D-15**.

## 3. Lato

**Postazione**: `scripts/lockdown/`, `scripts/station/Uninstall-UnderdomeStation.ps1`, test Pester; guida `docs/guides/pilot-m6-lockdown.md` §2, §9.

## 4. Implementatore

**`lockdown-engineer`**. Dopo il **079** (stessi file `UnderdomeLockdown.psd1`/`.psm1`, `Test-UnderdomeLockdown.ps1`).

## 5. Progettazione

### 5.1 M-3: voci di registro nuove (`UnderdomeLockdown.psd1`, tabella del 072 §5.4)

| Funzione | Ambito | Voce | Valore | Req |
| --- | --- | --- | --- | --- |
| Niente spegnimento dalla schermata di accesso | `Machine` | `SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\System\ShutdownWithoutLogon` | `0` (DWORD) | AG-13 |
| Nome dell'ultimo utente non mostrato | `Machine` | `…\Policies\System\DontDisplayLastUserName` | `1` | SC-02 |
| Niente elenco degli utenti locali | `Machine` | `SOFTWARE\Policies\Microsoft\Windows\System\EnumerateLocalUsers` | `0` | SC-02 |
| Niente esecuzione automatica | `Machine` | `SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\Explorer\NoDriveTypeAutoRun` | `255` (`0xFF`) | SC-04 |
| Niente esecuzione automatica | `Machine` | `…\Policies\Explorer\NoAutorun` | `1` | SC-04 |

Stesso meccanismo delle voci del 072 (backup del valore precedente, scrittura idempotente, `Test-` e `Remove-`). Nessun codice nuovo oltre ai dati, salvo i test.

### 5.2 M-3: soglia di blocco degli account (criterio di sicurezza locale)

- Dati nel psd1: `AccountLockout = @{ LockoutBadCount = 10; LockoutDuration = 10; ResetLockoutCount = 10 }` (minuti; valori predefiniti di Windows 11 per le installazioni nuove; `ResetLockoutCount` ≤ `LockoutDuration`, verificato dal modulo). Req `SC-02`.
- Lettura: `secedit.exe /export /areas SECURITYPOLICY /cfg <file>` in una cartella temporanea dentro `%ProgramData%\Underdome\Lockdown` (cartella protetta del 072); si leggono solo le tre chiavi della sezione `[System Access]` (nomi non localizzati, a differenza dell'uscita di `net accounts`).
- Scrittura, solo se diverso: INF minimo con `[Unicode]`, `[Version]` e `[System Access]` con le tre chiavi → `secedit.exe /configure /db <sdb temporaneo> /cfg <inf> /areas SECURITYPOLICY`. File temporanei cancellati in `finally`. Wrapper unico `Invoke-UdlSeceditExe` che ammette solo `/export` e `/configure` con `/areas SECURITYPOLICY` (come `Invoke-UdlScExe` del 073), con `ShouldProcess`.
- Backup: i tre valori precedenti in `backup.json` (tipo di voce nuovo `AccountLockout`); `Remove-` li riscrive con lo stesso wrapper. `Test-`: tre righe `OK`/`KO` con `Req`.
- L'amministratore predefinito (RID 500) per Windows non si blocca: annotato nella guida.

### 5.3 M-4: archiviazione del backup solo dopo un ripristino completo

- `Invoke-UdlRestore` restituisce l'esito per voce (`Restored` | `Skipped` (rifiutata con `-Confirm`/`-WhatIf`) | `Failed`, con la chiave della voce); `Invoke-UdlAutoLogonRemoval` lo stesso per i suoi due passi.
- `Remove-UnderdomeLockdown.ps1`: `Invoke-UdlBackupArchive` solo se **tutte** le voci sono `Restored`. Altrimenti il backup resta al suo posto, si scrive l'elenco delle voci non ripristinate (chiavi, mai valori) e lo script termina con un errore che chiede di correggere e rieseguire `Remove-`; una seconda esecuzione ripristina solo ciò che resta (le voci già al valore salvato risultano `Restored` senza scrivere).
- Con `-WhatIf` nessuna archiviazione (già oggi; test esplicito).

### 5.4 M-7: disinstallazione con `-RemoveData`

`Uninstall-UnderdomeStation.ps1`, passo 4: prima di cancellare la cartella dei dati, se in `<DataRoot>\Lockdown` esiste `backup.json` (072) o `applocker-backup.json` (073) — i file archiviati `backup-<data>.json`/`applocker-backup-<data>.json` non contano — lo script si ferma **prima di qualunque cancellazione dei dati** con un messaggio che indica di eseguire prima `Remove-UnderdomeAppLocker.ps1` e `Remove-UnderdomeLockdown.ps1` (o di spostare i file a mano se è voluto). I passi 1–3 della disinstallazione (servizio, file del programma) restano come oggi; il controllo si fa all'inizio dello script, insieme agli altri controlli, così niente viene disinstallato a metà. Il testo della descrizione dello script (riga "Con -RemoveData si perde anche il backup del lockdown") si aggiorna.

### 5.5 Guida

- §2: nuove voci di §5.1–5.2 e verifiche (§7.2).
- §9: rimozione che si ferma se una voce non si ripristina; disinstallazione con `-RemoveData` dopo la rimozione di lockdown e AppLocker.

### 5.6 File

- **Modificare**: `scripts/lockdown/{UnderdomeLockdown.psd1,UnderdomeLockdown.psm1,Set-UnderdomeLockdown.ps1,Test-UnderdomeLockdown.ps1,Remove-UnderdomeLockdown.ps1,README.md}`, `scripts/station/{Uninstall-UnderdomeStation.ps1,README.md}`; test `scripts/lockdown/tests/*` (Set, Test, Remove, psd1), `scripts/station/tests/Uninstall-UnderdomeStation.Tests.ps1`.

## 6. Criteri di accettazione

1. Le cinque voci di §5.1 sono nel psd1 con `Req`, scritte in `HKLM`, salvate nel backup, controllate da `Test-` e ripristinate da `Remove-`. [AG-13, SC-02, SC-04]
2. La soglia di blocco si legge e si scrive solo con `secedit` tramite il wrapper, solo se diversa, con backup dei valori precedenti, verifica in `Test-` e ripristino in `Remove-`; nessun file temporaneo resta. [SC-02, NF-08]
3. `Remove-UnderdomeLockdown` archivia il backup solo se tutte le voci sono state ripristinate; altrimenti lascia il backup, elenca le voci mancanti ed esce con errore. [NF-08]
4. `Uninstall-UnderdomeStation -RemoveData` con `backup.json` o `applocker-backup.json` presenti si ferma prima di qualunque modifica; con i soli archivi procede. [NF-08]
5. Convenzioni, `-WhatIf` senza modifiche, seconda esecuzione senza scritture. [D-15, NF-08]

## 7. Casi di test

### 7.1 Automatici (Pester, Mock; nessun registro, `secedit`, servizio o file reale fuori da `TestDrive`)

| Criterio | Input | Atteso |
| --- | --- | --- |
| 1 | psd1; registro finto con valori assenti; poi già corretti | voci presenti con `Req` nel formato `XX-NN`; scritte e salvate nel backup come "assenti"; seconda esecuzione nessuna scrittura; `Remove-` le elimina. Tag `AG-13` |
| 2 | Mock di `Invoke-UdlSeceditExe`: esportazione con `LockoutBadCount = 0`; con valori già attesi; `/configure` che fallisce; chiamata con un'area diversa | INF con le tre chiavi e `/configure` una volta, backup con `0`; nessun `/configure`; errore e file temporanei cancellati; wrapper che rifiuta. `ResetLockoutCount > LockoutDuration` nel psd1 → errore. Tag `SC-02` |
| 3 | backup con tre voci: tutte ripristinate; una `Failed`; una rifiutata con `-Confirm`; `-WhatIf` | archiviato; non archiviato + errore con la chiave; non archiviato; non archiviato. Tag `NF-08` |
| 4 | `TestDrive` con `Lockdown\backup.json`; con `Lockdown\applocker-backup.json`; con solo `backup-20261230.json`; senza `-RemoveData` | arresto senza chiamate di rimozione (servizio, file, dati) ×2; disinstallazione completa; nessun controllo (dati conservati come oggi). Tag `NF-08` |
| 5 | `LockdownConventions.Tests.ps1`, PSScriptAnalyzer, `-WhatIf` di `Set-` | verdi; nessun Mock di scrittura chiamato. Tag `D-15` |

Casi `billing-rules`: non applicabili.

### 7.2 Collaudo sul PC pilota (guida §2 e §9)

1. `Set-UnderdomeLockdown` → riavvio → schermata di accesso ("Cambia utente"): nessun pulsante di spegnimento, nessun elenco di utenti né ultimo nome mostrato; `Test-UnderdomeLockdown` tutto `OK`.
2. **Accesso automatico dopo la pulizia con `DontDisplayLastUserName = 1`**: fine sessione → logout → nuovo accesso automatico del cliente (071). Verificare dopo il ciclo che `Winlogon\DefaultUserName` sia ancora valorizzato. Se l'accesso automatico non riparte, togliere `DontDisplayLastUserName` dal psd1 (solo dati), riapplicare e annotare (rischio di §8).
3. `net accounts` (lettura): soglia 10, durata 10, finestra 10.
4. Chiavetta USB con `autorun.inf` inserita durante una sessione: nessuna esecuzione o finestra.
5. `Remove-UnderdomeLockdown` → valori di prima, backup archiviato; prova con una voce resa non scrivibile (ACL temporanea da amministratore): backup non archiviato, elenco della voce, poi correzione e seconda esecuzione → archiviato.
6. `Uninstall-UnderdomeStation -RemoveData` con il lockdown ancora attivo → si ferma con il messaggio; dopo le rimozioni procede.

## 8. Vincoli e rischi

- **`DontDisplayLastUserName` e accesso automatico**: alcune versioni di Windows svuotano `DefaultUserName` al logout con questo criterio, e l'accesso automatico dopo la pulizia (071) smetterebbe di funzionare (`fresh-session-timeout` → Bloccata). Da verificare per primo (§7.2 punto 2); il ripiego è solo nei dati.
- **Blocco dell'account cliente come disturbo**: chi è alla console può bloccare l'utente cliente sbagliando la password 10 volte da "Cambia utente" (il nome non è mostrato, ma si può indovinare): per 10 minuti l'accesso automatico fallisce e la postazione finisce Bloccata dopo la pulizia; poi "Riprova pulizia". Accettato (valori predefiniti di Windows); annotato nella guida. Lo stesso vale per l'account del gestore.
- **`secedit`**: strumento di Windows, nessuna dipendenza esterna; vale anche su Home. Mai eseguito sul PC di sviluppo.
- **Anticheat**: solo criteri e registro (AG-13).
- Revisione **`security-reviewer`**: sì.

## 9. Fuori ambito

- AppLocker (079); agente (077, 078); account di manutenzione di Fase 2.

## 10. Domande aperte

Nessuna.

## 11. Stato

`testato` (2026-12-30, `qa-engineer`). Verifica qa: criteri 1–5 coperti dai test Pester esistenti (secedit sempre simulato, wrapper che rifiuta aree e forme diverse, archiviazione solo con ripristino completo, -WhatIf, -RemoveData bloccato con backup attivi). DontDisplayLastUserName con l'accesso automatico da verificare per primo sul pilota (guida §2.1).

Prima: `implementato` (2026-12-30, `lockdown-engineer`; prima `approvato` il 2026-12-30, decisioni dell'utente sotto).

### Nota di implementazione

- **Dove sono i criteri.** 1: `UnderdomeLockdown.psd1` (`RegistryEntries`, Id `Logon.ShutdownWithoutLogon`, `Logon.DontDisplayLastUserName`, `Logon.EnumerateLocalUsers`, `AutoRun.NoDriveTypeAutoRun`, `AutoRun.NoAutorun`), stesso meccanismo del 072 (nessun codice nuovo). 2: `UnderdomeLockdown.psm1`, sezione "Soglia di blocco degli account con secedit" (`Get-UdlAccountLockoutSetting`, `Invoke-UdlSeceditExe`, `Read-/Write-UdlAccountLockout`, `New-/Remove-UdlSeceditWorkFolder`, `Invoke-UdlAccountLockoutStep`, `Get-UdlAccountLockoutReportRow`, `Restore-UdlAccountLockout`), passo 5b di `Set-UnderdomeLockdown.ps1`, riga in `Get-UdlLockdownReport`. 3: `Invoke-UdlRestore`/`Invoke-UdlRestoreItem`/`Invoke-UdlAutoLogonRemoval` (esiti per voce) e passo 4 di `Remove-UnderdomeLockdown.ps1`. 4: controllo iniziale di `scripts/station/Uninstall-UnderdomeStation.ps1`. 5: test Pester e PSScriptAnalyzer verdi (661 passati, 0 falliti, 7 saltati come prima).
- **Scostamenti minori.** (a) Nomi dei file di backup e testo del messaggio di M-7 in `scripts/station/UnderdomeStation.psd1` (`LockdownBackup`, NF-09/NF-10), non nello script: il test esistente "non tocca ... AppLocker" vieta la parola nello script; un test nuovo controlla la coerenza con i psd1 di `scripts/lockdown`. (b) Anche la lettura con `secedit /export` passa da `ShouldProcess` (crea file temporanei): con `-WhatIf` `Set-` non la esegue e `Test-` mostra `NON VERIFICATO`, come per l'hive del profilo predefinito. (c) `/configure` con `/quiet` (nessuna richiesta interattiva); il wrapper ammette solo le due forme complete con percorsi assoluti. (d) Le voci sensibili esistenti (`DefaultPassword` in chiaro, mai salvata) risultano `Restored` con l'avviso di sempre, altrimenti il backup non si archivierebbe mai. (e) Con una soglia precedente di 0 il ripristino riscrive solo `LockoutBadCount` (durata e azzeramento non si applicano). (f) `-WhatIf` di `Remove-`: nessuna archiviazione e nessun errore, solo un messaggio; un rifiuto con `-Confirm` invece termina con l'errore (§5.3).
- **Test esistente modificato** per il cambio di comportamento voluto da M-4: `Remove-UnderdomeLockdown.Tests.ps1`, caso "unload chiamato anche se un ripristino nell hive fallisce" (ora l'errore è "Ripristino incompleto" con la chiave e le altre voci proseguono).
- **DA VERIFICARE SUL PC PILOTA** (guida §2.1 e §9, skill `pilot-pc-checklist`): `DontDisplayLastUserName` con l'accesso automatico (per primo); formato Unicode dell'INF esportato e chiavi presenti con soglia 0; codici di uscita di `secedit`; applicazione insieme delle tre chiavi.

## Decisioni dell'utente (2026-12-30)

- M-3: criteri della schermata di accesso — `ShutdownWithoutLogon = 0`, soglia di blocco degli account, `DontDisplayLastUserName`/`EnumerateLocalUsers`, `NoDriveTypeAutoRun`. I valori della soglia (10 tentativi, 10 minuti) sono i predefiniti di Windows 11, scelti in questo piano.
- M-4: `Remove-UnderdomeLockdown` archivia il backup solo se tutte le voci sono state ripristinate.
- M-7: `Uninstall-UnderdomeStation -RemoveData` si ferma se esiste il backup del lockdown (o di AppLocker).
- Correggere subito, in M6.

**Stato finale: `chiuso` (2026-12-30).** M6 chiusa nello sviluppo: QA "verificato", revisione di sicurezza approvata (con riserve annotate). Collaudo sul PC pilota: `docs/guides/pilot-m6-lockdown.md`.
