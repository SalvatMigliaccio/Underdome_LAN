# 055 – Script d'installazione: proprietario esplicito e verifica dopo la creazione della radice dei dati

## 1. Obiettivo

Allineare `Install-UnderdomeStation.ps1` alle correzioni minori 1 e 2 della seconda revisione di M4 (stesse regole dell'agente nel piano 054, 5.3): la radice `%ProgramData%\Underdome` nasce con un **proprietario esplicito** (`Administrators`) e viene **riverificata subito dopo la creazione** (tipo, proprietario, ACL); se nel frattempo è stata sostituita o creata da altri, l'installazione si ferma prima del servizio. Senza proprietario esplicito, installando con l'account Administrator integrato il proprietario diventa quell'utente e l'agente esce in ciclo con `untrusted-owner`.

## 2. Requisiti

- Milestone: **M4**, casella 1 (installazione e avvio automatico sul pilota), correzioni della seconda revisione.
- **SC-01**, **SC-07**, **NF-08** (installazione ripetibile), **NF-09**, **D-15**, **CLAUDE.md** regola 6 (script con `-WhatIf` e Pester, mai eseguito sul PC di sviluppo).

## 3. Lato

**Postazione** (script): `scripts/station/Install-UnderdomeStation.ps1`, `scripts/station/UnderdomeStation.psd1`, `scripts/station/tests/`, guida `docs/guides/pilot-m4-agent-shell.md` (paragrafi 4 e 8).

## 4. Implementatore

**`lockdown-engineer`**. Dopo il **054** (regole del proprietario e della verifica dopo la creazione, 054 §5.3; validatore della radice, 054 §5.4). Indipendente dal **056**.

## 5. Progettazione

### 5.1 Proprietario esplicito alla creazione

- `UnderdomeStation.psd1` → `DataRoot`: nuova chiave `CreationOwnerSid = 'S-1-5-32-544'` (Administrators), commentata: un amministratore elevato può assegnare il gruppo Administrators come proprietario senza privilegi aggiuntivi (il gruppo è nel token con l'attributo di proprietario); SYSTEM richiederebbe `SeRestorePrivilege`. `TrustedOwnerSids` invariato (SYSTEM e Administrators: l'agente, piano 054, crea le sottocartelle con proprietario SYSTEM).
- `New-StationDataRootSecurity`: nuovo parametro facoltativo `-OwnerSid`; se presente, `$acl.SetOwner([SecurityIdentifier]::new($OwnerSid))`. Le voci di accesso non cambiano.
- In `Initialize-StationDataRoot` (righe 431–434) la **creazione** usa l'oggetto con proprietario (`-OwnerSid $settings.DataRoot.CreationOwnerSid`); la **riapplicazione** di una radice esistente (riga 443, `Set-Acl`) usa l'oggetto **senza** proprietario, come oggi: il proprietario di una radice già fidata non si cambia. Il chiamante (riga 797 e la costruzione di `$dataRootSecurity`) passa quindi due oggetti, oppure `Initialize-StationDataRoot` riceve i parametri per costruirli (`-FullControlSids`, `-ClientSid`, `-CreationOwnerSid`): scegliere la seconda forma, così la funzione è autosufficiente e testabile.
- `New-StationProtectedDirectory` invariata (`FileSystemAclExtensions.Create` con il descrittore, che ora contiene il proprietario).

### 5.2 Verifica subito dopo la creazione

`FileSystemAclExtensions.Create` su una cartella che esiste già non fa nulla e non applica l'ACL: se un utente crea la radice in `ProgramData` tra la verifica (riga 427) e la creazione, oggi lo script prosegue. Subito dopo `New-StationProtectedDirectory`:

1. `Get-StationDirectoryProblem` (collegamento, file, proprietario fuori da `TrustedOwnerSids`);
2. `Test-StationDirectoryAcl -Actual (Get-Acl -LiteralPath $Path) -Expected <oggetto senza proprietario>`;
3. proprietario **uguale** a `CreationOwnerSid` (lo script l'ha appena impostato: un valore diverso indica che la cartella non è quella creata dallo script).

Se uno dei tre non torna → `throw` con messaggio: "La radice dei dati '<percorso>' è cambiata durante la creazione (motivo: <collegamento|proprietario|ACL>): controllarla e rimuoverla a mano prima di ripetere l'installazione. Servizio non creato." Nessun `Set-Acl` correttivo, nessun servizio creato o avviato (il passo 7 non si raggiunge). Con `-WhatIf` la verifica dopo la creazione non si esegue (la cartella non esiste).

### 5.3 Posizione della radice (coerenza con 054 §5.4, solo se Q94 = A)

`Assert-SafeDataRoot`: errore prima di ogni modifica se la cartella padre di `-DataRoot` non è esattamente `[Environment]::GetFolderPath('CommonApplicationData')` (confronto senza maiuscole e senza separatore finale). Messaggio: "-DataRoot deve stare direttamente in ProgramData (come richiede l'agente)". Se Q94 = B, questo paragrafo si toglie.

### 5.4 Guida `docs/guides/pilot-m4-agent-shell.md` (secondo Q96, opzione A)

- Paragrafo 4, riga della tabella "Radice dei dati": aggiungere "proprietario `BUILTIN\Administrators` impostato dallo script; verifica subito dopo la creazione".
- Paragrafo 8, passo 6 (piano 053): aggiungere `(Get-Acl "$env:ProgramData\Underdome").Owner` → `BUILTIN\Administrators`; dopo l'avvio del servizio, `Agent`, `Cache`, `Cache\media` con proprietario `NT AUTHORITY\SYSTEM` (rimando al passo C1 del 054, già scritto per esteso dal 054).
- Paragrafo 11 ("Da verificare sul PC pilota"): installazione eseguita **anche** una volta con l'account Administrator integrato, se attivo sul pilota (altrimenti annotare "non provato"): l'agente parte, nessun `DataDirectoryUnsafe` con `untrusted-owner`.

## 6. Criteri di accettazione

1. Con `-WhatIf` nessuna creazione, nessun `Set-Acl`, nessun servizio (Mock non invocati), come oggi. [CLAUDE.md regola 6]
2. Radice assente → creata con un descrittore che ha proprietario `S-1-5-32-544` e le voci di accesso del 053, in una sola chiamata di creazione. [SC-01, SC-07]
3. Dopo la creazione si verificano tipo, proprietario (uguale a `CreationOwnerSid`) e ACL; se la cartella risulta collegamento, di un altro proprietario o con ACL diversa → errore con messaggio, nessun `Set-Acl`, nessun `New-Service`/`Start-Service`. [SC-01]
4. Radice esistente e sicura: comportamento del 053 invariato (nessuna modifica se l'ACL è quella attesa, `Set-Acl` senza proprietario se diversa; il proprietario non cambia). [NF-08]
5. Se Q94 = A: `-DataRoot` con padre diverso da `ProgramData` → errore prima di ogni modifica. [NF-09]
6. La guida ha i passi di 5.4. [D-15]
7. PSScriptAnalyzer pulito, Pester verde, test del 046 e del 053 invariati salvo gli adattamenti dei Mock. [NF-08]

## 7. Casi di test

Solo Pester con Mock e `TestDrive` (lo script non si esegue sul PC di sviluppo, CLAUDE.md regola 6).

| Criterio | Tipo | Input | Atteso |
| --- | --- | --- | --- |
| 1 | Pester `Install-UnderdomeStation.Tests.ps1` | `-WhatIf`, Mock di `New-StationProtectedDirectory`, `Set-Acl`, `New-Service`, `Get-StationDirectoryProblem` | nessun Mock di modifica invocato; nessuna verifica dopo la creazione. `Describe 'SC-01 data root owner …'` |
| 2 | Pester | `New-StationDataRootSecurity -OwnerSid S-1-5-32-544` (oggetto in memoria) | `GetOwner([SecurityIdentifier]).Value` = `S-1-5-32-544`; voci di accesso identiche a quelle senza proprietario (stesso `Get-StationAclKey`); senza `-OwnerSid` nessun proprietario. `Describe 'SC-07 …'` |
| 2 | Pester | radice assente, Mock di `New-StationProtectedDirectory` che registra i parametri | chiamata una volta con il descrittore che ha il proprietario; `Set-Acl` non invocato |
| 3 | Pester (teoria) | dopo la creazione (Mock) `Get-StationPathAttribute` restituisce `ReparsePoint`; `Get-Acl` con proprietario `S-1-5-21-…-1001`; con proprietario `S-1-5-18` (fidato ma diverso da `CreationOwnerSid`); ACL con `Users` in più | errore con il messaggio di 5.2 e il motivo; `Set-Acl`, `New-Service`, `Start-Service` non invocati |
| 3 | Pester | creazione riuscita e verifiche coerenti (Mock) | nessun errore; servizio creato dopo la radice (ordine copia → radice → servizio invariato) |
| 4 | Pester | radice esistente, proprietario `S-1-5-18`, ACL attesa; poi ACL diversa | nessuna modifica; poi `Set-Acl` con un oggetto **senza** proprietario (`GetOwner` nullo) |
| 5 | Pester (teoria) | `-DataRoot` `D:\Dati\Underdome`, `C:\ProgramData\X\Underdome`, `$env:ProgramData\Underdome` (con `Agent:DataDirectory` coerente) | errore ×2, terzo valido |
| 6 | Revisione (qa) | guida | passi presenti |
| 7 | Comando (qa) | `./scripts/test.ps1` | PSScriptAnalyzer pulito, Pester verde |

Un eventuale test che crea davvero una cartella con proprietario `Administrators` in `TestDrive` richiede un processo elevato: va marcato `-Skip` con motivo se Pester non gira da amministratore (sul PC di sviluppo non gira da amministratore).

Casi obbligatori di `billing-rules`: non applicabili.

**Collaudo sul PC pilota (con l'utente, dopo `security-reviewer`):** passi di 5.4; `icacls` e `(Get-Acl).Owner` della radice dopo l'installazione e prima dell'avvio del servizio.

## 8. Vincoli e rischi

- **PC di sviluppo**: lo script non si esegue qui; solo Pester con Mock.
- **Coerenza con l'agente**: proprietari fidati uguali (SYSTEM, Administrators); l'agente non cambia il proprietario della radice creata dallo script (riapplica solo la DACL se diversa, 052).
- **Account Administrator integrato**: con `Administrators` come proprietario esplicito il caso è coperto; resta da provare sul pilota se l'account è attivo.
- **Corsa con un utente che crea la radice**: chiusa dalla verifica dopo la creazione; la radice manomessa resta com'è e va rimossa a mano (nessuna cancellazione automatica di oggetti di altri utenti da parte di un amministratore).
- **Privilegi (SC-01)**: lo script richiede l'amministratore (`Test-IsAdministrator`, 046).
- **Segreti**: nessuno.
- Revisione **`security-reviewer`**: sì (ACL, installazione).

## 9. Fuori ambito

- Creazione di `Agent`, `Cache`, `media` (agente, 052/054).
- Disinstallazione (invariata).
- Utente cliente, criteri, AppLocker (M6).

## 10. Stato

`testato` (2026-12-29, `qa-engineer`: esito verificato; Pester verde, tabella delle regole sulla radice uguale a quella dell'agente in `QaDataRootCoherence.Tests.ps1`). Prima: `implementato` (2026-12-18, `lockdown-engineer`). Risposte dell'utente: Q94 = A, Q96 = A (opzioni consigliate, approvate in blocco).

Note dell'implementazione:

- **5.1** `UnderdomeStation.psd1` → `DataRoot.CreationOwnerSid = 'S-1-5-32-544'` (commentato). `New-StationDataRootSecurity -OwnerSid` facoltativo. `Initialize-StationDataRoot` ha la forma autosufficiente (`-FullControlSids`, `-ClientSid`, `-CreationOwnerSid`, `-TrustedOwnerSids`): costruisce l'oggetto con proprietario per la creazione e quello senza proprietario per il confronto e per `Set-Acl` su una radice esistente.
- **5.2** Nuova funzione `Get-StationCreatedDirectoryProblem` (sola lettura), chiamata subito dopo `New-StationProtectedDirectory` dentro lo stesso `ShouldProcess` (con `-WhatIf` non gira). Ordine come l'agente (054 §5.3): collegamento → cartella (assente o file al suo posto) → proprietario fidato **e** uguale a `CreationOwnerSid` → ACL (`Test-StationDirectoryAcl`, proprietario escluso). Messaggio: "La radice dei dati '<percorso>' è cambiata durante la creazione (changed-during-create, motivo: <collegamento|non è una cartella|cartella assente|proprietario '<SID>'|ACL>): controllarla e rimuoverla a mano prima di ripetere l'installazione. Servizio non creato." Scostamento minimo dal testo di 5.2: aggiunti il codice `changed-during-create` (come l'agente) e i motivi "non è una cartella" e "cartella assente".
- **5.3** (Q94 = A) `Assert-SafeDataRoot` riceve `-ProgramDataFolder` da `Get-StationProgramDataFolder` (`[Environment]::GetFolderPath('CommonApplicationData')`, sostituibile nei test) e `-PackageCacheDirectory`. Oltre al padre della radice uguale a ProgramData, allineato a tutto 054 §5.4: `CacheDirectory` diversa da `DataDirectory`, nessuna dentro l'altra (prefisso con `\`), padre di `CacheDirectory` uguale alla radice; confronti senza maiuscole e senza separatore finale. I controlli su `CacheDirectory` si applicano solo se il pacchetto la contiene (come prima, una `CacheDirectory` assente non ferma lo script: la rifiuta l'agente).
- **5.4** Guida `docs/guides/pilot-m4-agent-shell.md`: paragrafo 4 (riga "Radice dei dati"), paragrafo 8 passo 6, paragrafo 11 (account Administrator integrato). Aggiunte anche la riga corrispondente nella skill `pilot-pc-checklist` (`.skill/` e copia in `.claude/`) e una frase nel `scripts/station/README.md`.
- Test: `scripts/station/tests/Install-UnderdomeStation.Tests.ps1`, nuovi `Describe` 'SC-07 data root: descrittore con proprietario esplicito', 'SC-01 data root owner e verifica dopo la creazione', 'NF-09 / Q94 -DataRoot direttamente in ProgramData'. Adattamenti dei test del 053: Mock di `Get-StationProgramDataFolder` (TestDrive) con `-RealDataRoot`, Mock di `Get-StationCreatedDirectoryProblem` nel test della creazione, nuovi parametri di `Initialize-StationDataRoot`. `QaDataRootCoherence.Tests.ps1` invariato e verde. Nessun test crea davvero una cartella con proprietario `Administrators` (servirebbe un processo elevato): non aggiunto.
- `Invoke-Pester scripts/station scripts/tests`: 246 superati, 0 falliti. PSScriptAnalyzer su `scripts/station` e `scripts/tests`: nessun risultato.

## 11. Domande decise

Nessuna propria. Dipende da **Q94** (piano 054: radice solo in `ProgramData`, paragrafo 5.3) e da **Q96** (piano 054: chi scrive la guida, paragrafo 5.4).

**Stato finale: `chiuso` (2026-12-29).** M4 chiusa: QA verificato, revisione di sicurezza approvata con riserve (rilievi rimandati a M6 in `docs/02-piano-di-lavoro.md`), prova generale tablet + PC di Max riuscita (`docs/06-collaudo-pilota.md`).
