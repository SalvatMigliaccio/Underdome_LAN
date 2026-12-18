# 053 – Script d'installazione: radice dei dati in `%ProgramData%` protetta prima del primo avvio dell'agente

## 1. Obiettivo

Far creare (o verificare) a `Install-UnderdomeStation.ps1` la radice dei dati `%ProgramData%\Underdome` con la stessa ACL protetta del piano 052, prima che il servizio parta: la cartella non esiste mai con l'ACL ereditata da `ProgramData` (in cui un utente standard può creare cartelle), e una radice già creata dal cliente o sostituita da un collegamento ferma l'installazione con un messaggio chiaro invece di far uscire l'agente con codice 3 in ciclo.

## 2. Requisiti

- Milestone: **M4**, casella 1 (avvio automatico, installazione sul pilota), correzione I-2 della revisione M4.
- **SC-01**, **SC-07** (nessun file del cliente fuori dal profilo), **NF-08** (installazione ripetibile), **NF-09**, **D-15** (solo PC pilota), **CLAUDE.md** regola 6 (script con `-WhatIf` e Pester, mai eseguiti sul PC di sviluppo).

## 3. Lato

**Postazione** (script): `scripts/station/Install-UnderdomeStation.ps1`, `scripts/station/UnderdomeStation.psd1`, test Pester in `scripts/station/tests/`, guida `docs/guides/pilot-m4-agent-shell.md`.

## 4. Implementatore

**`lockdown-engineer`**. Dipende da **052** (struttura e ACL della radice, 052 §5.1, da riprodurre identiche). Ultimo piano di questo giro.

## 5. Progettazione

### 5.1 Parametro

Nuovo parametro `-DataRoot` (predefinito `Join-Path $env:ProgramData 'Underdome'`, come in `Uninstall-UnderdomeStation.ps1`), con gli stessi controlli di sicurezza di `-InstallRoot` (niente percorsi relativi, radici di unità, cartelle di sistema, `ProgramData` stessa). Lo script verifica che coincida con la cartella padre di `Agent:DataDirectory` del pacchetto (espansa); se diversa, errore con messaggio (l'agente userebbe un'altra radice).

### 5.2 Passo nuovo, dopo la copia dei programmi e prima della creazione del servizio

Funzione `Initialize-StationDataRoot` (dietro `ShouldProcess`):

1. **Radice assente** → creazione con ACL protetta già al momento della creazione (`New-Item` seguito da `Set-Acl` **non** va bene perché esiste un istante con l'ACL ereditata: usare `[System.IO.Directory]::CreateDirectory(path, DirectorySecurity)` / `DirectoryInfo.Create(DirectorySecurity)`), con:
   - `SYSTEM` (`S-1-5-18`) e `Administrators` (`S-1-5-32-544`) controllo completo, eredità a sottocartelle e file;
   - SID dell'utente cliente `ReadAndExecute` **solo su questa cartella** (`InheritanceFlags.None`);
   - protezione dall'ereditarietà attiva, nessun'altra voce. Solo SID noti, come `New-StationAcl`.
2. **Radice presente**:
   - è un reparse point (`(Get-Item -LiteralPath $path -Force).Attributes -band ReparsePoint`, senza seguirlo) → **errore**, nessuna modifica, messaggio: "La cartella dei dati è un collegamento: controllarla e rimuoverla a mano prima di installare";
   - proprietario diverso da `SYSTEM` o `Administrators` (`(Get-Acl).GetOwner([SecurityIdentifier])`) → **errore**, nessuna modifica, messaggio analogo ("creata da un altro utente");
   - altrimenti, se l'ACL non è quella attesa → riapplicazione (`Set-Acl`), altrimenti nulla.
3. Le sottocartelle `Agent`, `Cache`, `media` **non** si creano qui: le crea l'agente (piano 052) dentro la radice già protetta.

Le costanti (nomi, SID, diritti) stanno in `UnderdomeStation.psd1` (NF-09), come le altre impostazioni dello script.

### 5.3 Guida `docs/guides/pilot-m4-agent-shell.md`

- Prima dell'installazione: se `C:\ProgramData\Underdome` esiste da prove precedenti, rimuoverla (il pilota non ha ancora dati da conservare; una nuova registrazione con `enroll` è comunque prevista).
- Dopo l'installazione: `icacls C:\ProgramData\Underdome` con l'esito atteso; prova da utente cliente che non può creare file nella radice.
- Rimando ai collaudi dei piani 051 e 052.

## 6. Criteri di accettazione

1. Con `-WhatIf` non si crea né si modifica nulla (Mock non invocati). [CLAUDE.md regola 6]
2. Radice assente → creata con l'ACL di 5.2 al momento della creazione (nessun `Set-Acl` dopo `New-Item`), prima della creazione del servizio. [SC-01, SC-07]
3. Radice reparse point o con proprietario non fidato → errore con messaggio, nessuna modifica, nessun servizio creato o avviato. [SC-01]
4. Radice presente e sicura con ACL già attesa → nessuna modifica; con ACL diversa → riapplicata. [NF-08]
5. `-DataRoot` non valido (relativo, radice di unità, `ProgramData` stessa, diverso dalla radice di `Agent:DataDirectory` del pacchetto) → errore prima di qualunque modifica. [NF-09]
6. PSScriptAnalyzer pulito, Pester verde, test esistenti dei piani 046 invariati. [NF-08]

## 7. Casi di test

Solo Pester con Mock e `TestDrive` (nessuno script eseguito davvero, CLAUDE.md regola 6).

| Criterio | Tipo | Input | Atteso |
| --- | --- | --- | --- |
| 1 | Pester `Install-UnderdomeStation.Tests.ps1` | `-WhatIf` con Mock della creazione della cartella, `Set-Acl`, `New-Service` | nessun Mock invocato. `Describe 'SC-01 data root …'` |
| 2 | Pester | radice assente (`TestDrive`), funzione di costruzione dell'ACL isolata (`New-StationDataRootSecurity`) | ACL protetta con SYSTEM e Administrators `FullControl` ereditato, SID cliente `ReadAndExecute` con `InheritanceFlags None`; nessun `Users`/`Everyone`/`Authenticated Users`/`CREATOR OWNER`; creazione chiamata con l'oggetto di sicurezza (Mock del metodo di creazione verificato con i parametri); ordine: dopo la copia, prima di `New-Service`. `Describe 'SC-07 …'` |
| 3 | Pester (teoria) | `Get-Item` (Mock) con attributo `ReparsePoint`; `Get-Acl` (Mock) con proprietario `S-1-5-21-…-1001` | errore con il messaggio atteso; `Set-Acl`, `New-Service`, `Start-Service` non invocati |
| 4 | Pester | ACL presente uguale all'attesa; ACL con `Users` in più | `Set-Acl` non invocato; invocato una volta |
| 5 | Pester (teoria) | `-DataRoot` `relativo\x`, `C:\`, `$env:ProgramData`, `D:\Altro` con `Agent:DataDirectory` del pacchetto sotto `%ProgramData%\Underdome` | errore, nessuna modifica |
| 6 | Comando (qa) | `./scripts/test.ps1` | PSScriptAnalyzer pulito, Pester verde |

Casi obbligatori di `billing-rules`: non applicabili.

**Collaudo sul PC pilota (con l'utente):** guida 5.3; `icacls C:\ProgramData\Underdome` dopo l'installazione e prima dell'avvio del servizio: voci protette di 5.2; poi avvio del servizio e verifica delle sottocartelle (piano 052, collaudo passo 2).

## 8. Vincoli e rischi

- **PC di sviluppo**: lo script non si esegue qui; solo Pester con Mock.
- **Coerenza con l'agente**: l'ACL della radice deve essere identica a quella del piano 052, altrimenti a ogni avvio l'agente la riapplicherebbe. Il test di 7.2 confronta le voci con quelle del 052; se in revisione emergono differenze, vince il 052.
- **Installazioni precedenti**: una radice creata in passato dall'agente vecchio (proprietario SYSTEM, ACL ereditata) è "sicura" per il proprietario e viene riallineata; eventuali file lasciati dal cliente restano (il pilota non è ancora installato: la guida chiede di rimuovere la radice).
- **Privilegi (SC-01)**: lo script richiede l'amministratore (`Test-IsAdministrator`, piano 046).
- **Segreti**: nessuno.
- Revisione **`security-reviewer`**: sì (ACL, installazione).

## 9. Fuori ambito

- Creazione di `Agent`, `Cache`, `media` (le crea l'agente, piano 052).
- Disinstallazione (invariata: `-RemoveData` del piano 046).
- Utente cliente, criteri, AppLocker (M6).

## 10. Domande decise

| # | Domanda | Proposta consigliata | Alternative |
| --- | --- | --- | --- |
| Q90 | **Serve anche questa modifica allo script d'installazione**, visto che l'agente del piano 052 crea già la radice protetta al primo avvio? | **(A) Sì, in questo giro**: la radice è protetta già prima del primo avvio del servizio e una radice manomessa si scopre durante l'installazione, con un messaggio chiaro, invece che con l'agente che esce in ciclo con codice 3. Lavoro piccolo, solo script e Pester. | **(B) Rimandarla all'installer della Fase 2** (NF-08): basta il piano 052; tra installazione e primo avvio del servizio passa poco tempo e sul pilota c'è l'utente davanti. |

## 11. Stato

`approvato` (2026-12-18). Risposte dell'utente: Q90 = A (tutte le opzioni consigliate, approvate in blocco).
