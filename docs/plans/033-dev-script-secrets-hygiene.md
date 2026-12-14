# 033 – `scripts/dev.ps1`: codice di registrazione fuori dalla riga di comando, regole del PIN dalla configurazione, rilascio dei SecureString

## 1. Obiettivo

Correggere tre punti di igiene dei segreti in `scripts/dev.ps1` emersi dalla revisione finale M2/M3: il codice di registrazione del FakeAgent non passa più sulla riga di comando (visibile nell'elenco dei processi) ma in una variabile d'ambiente del solo processo figlio; la lunghezza ammessa del PIN si legge dalla configurazione del server invece di essere scritta nello script; i `SecureString` del PIN vengono sempre rilasciati.

## 2. Requisiti

- Milestone: **M3 – Pannello MVP**, rilievi **m7** e **m8** della revisione finale `security-reviewer` di M2/M3.
- **SC-13** (codice di registrazione monouso non esposto), **SC-14** (PIN gestito solo come segreto), **NF-09** (regole del PIN da configurazione, non nello script), **D-03** (PowerShell 7 + Pester), regola 5 di `CLAUDE.md` (segreti mai in chiaro).
- Riferimenti: piano `028` (dev.ps1), piano `030` par. 5.3 (opzione `--code-env` del FakeAgent), piano `016` par. 5.5 (`Panel:Auth:MinPinLength`/`MaxPinLength`).

## 3. Lato

**Strumenti del repository** (`scripts/dev.ps1`, `scripts/tests/Scripts.Tests.ps1`, `docs/guides/local-dev-panel.md`). Nessun cambiamento a utenti, criteri o servizi di Windows (regola 6 di `CLAUDE.md`): lo script avvia solo processi di sviluppo.

## 4. Implementatore

**`lockdown-engineer`** (come il piano 028).

Dipendenze, da rispettare:
- **dopo la chiusura del piano 028**: `lockdown-engineer` sta correggendo ora `scripts/dev.ps1` per i difetti QA del 028 (guida, `--no-build`, anteprima `-WhatIf`); questo piano parte dal file risultante e non va eseguito in parallelo;
- **dopo il piano 030** (`server-engineer`), che aggiunge al FakeAgent l'opzione `--code-env <NOME>`.
Ordine completo nel piano 029, par. 4.

## 5. Progettazione

### 5.1 Codice di registrazione tramite variabile d'ambiente (m7)

- Nuova variabile di script `$enrollmentCodeVariable = 'UNDERDOME_FAKEAGENT_ENROLLMENT_CODE'`.
- `Get-FakeAgentCommand`: il parametro `-EnrollmentCode` è sostituito dallo switch `-UseEnrollmentCodeVariable` e dal parametro `-EnrollmentCodeVariable <string>`; con lo switch il comando contiene `--code-env <NOME>` e **mai** il valore del codice. Dopo il comando `dotnet run …` la stringa della finestra aggiunge `; Remove-Item -Path Env:<NOME> -ErrorAction SilentlyContinue` così, alla chiusura del FakeAgent, il valore sparisce anche dalla sessione della finestra (`-NoExit`).
- Avvio della finestra: `Start-Process -FilePath $pwshPath -WorkingDirectory $root -ArgumentList @('-NoExit', '-Command', $windowCommand) -Environment @{ <NOME> = $enrollmentCode }` (`-Environment` esiste da PowerShell 7.4, già richiesto da `#Requires -Version 7.4`). La variabile esiste solo nell'ambiente del processo figlio, non in quello di `dev.ps1`.
  - **Verifica obbligatoria sul PC di sviluppo** (con l'utente): la finestra si apre separata e il FakeAgent si registra. Solo se `-Environment` impedisce l'apertura di una finestra nuova, ripiegare su: `[Environment]::SetEnvironmentVariable(<NOME>, $enrollmentCode, 'Process')` subito prima di `Start-Process` e rimozione in un blocco `finally` subito dopo; annotare la scelta nel piano.
- Dopo l'avvio: `$enrollmentCode = $null` e `$codeResult = $null` (l'output della CLI contiene il codice).
- Anteprima `-WhatIf`: stampa il comando con `--code-env UNDERDOME_FAKEAGENT_ENROLLMENT_CODE` e la nota "il codice monouso verrà generato e passato al FakeAgent tramite variabile d'ambiente"; la costante `$enrollmentCodePlaceholder` non serve più.
- Il codice non viene mai scritto con `Write-Host`, `Write-Verbose` o in file.

### 5.2 Regole del PIN dalla configurazione (m8)

- Nuova funzione `Get-DevPinPolicy -RepoRoot <string>` → `[pscustomobject]@{ MinLength; MaxLength }`:
  1. legge `Panel.Auth.MinPinLength` e `Panel.Auth.MaxPinLength` da `src/Underdome.Server/appsettings.json`;
  2. se presenti, li sostituisce con quelli di `src/Underdome.Server/appsettings.Development.json` (stesso file già usato da `Get-DevServerUrl`);
  3. errore (`throw`) se un valore manca, non è intero, è `< 1`, o se `MinLength > MaxLength`.
- `Test-SecurePin` riceve `-MinLength` e `-MaxLength` (obbligatori) e costruisce l'espressione `^\d{min,max}$` dai due interi; messaggio `"Il PIN deve essere composto da $min a $max cifre."`.
- `Invoke-EnsureAdminOperator` legge la policy una volta e usa i valori nel prompt (`"PIN operatore Admin ($min-$max cifre, non visibile)"`).
- Il server resta l'autorità (eventuali override in `appsettings.Local.json` o variabili d'ambiente non sono letti dallo script): se `admin create-operator` rifiuta il PIN, lo script mostra lo stderr della CLI e si ferma, come oggi.
- La guida `docs/guides/local-dev-panel.md` sostituisce "6–8 cifre" con "lunghezza definita da `Panel:Auth:MinPinLength`/`MaxPinLength` (predefinito 6–8)".

### 5.3 Rilascio dei `SecureString`

- `Invoke-EnsureAdminOperator`: blocco `try/finally` che chiama `.Dispose()` su `$candidate` e `$confirmation` di ogni tentativo scartato e su `$pinSecure` dopo `Invoke-ServerAdminCli` (anche in caso di eccezione o di uscita dopo 3 tentativi).
- `Invoke-ServerAdminCli` e `Test-SecurePin`: `ZeroFreeBSTR` già in `finally` (invariato); dopo l'uso `$plain`, `$pinText`, `$confirmText` = `$null` (la stringa gestita non si può azzerare: limite documentato in un commento).

### 5.4 File da modificare

`scripts/dev.ps1`, `scripts/tests/Scripts.Tests.ps1`, `docs/guides/local-dev-panel.md`.

## 6. Criteri di accettazione

1. Con token DPAPI assente, l'avvio di un FakeAgent passa il codice solo nell'ambiente del processo figlio: l'`ArgumentList` di `Start-Process` contiene `--code-env UNDERDOME_FAKEAGENT_ENROLLMENT_CODE` e non contiene il codice; il codice non compare in nessun output dello script. [SC-13]
2. Con `-WhatIf` l'anteprima mostra il comando con `--code-env` senza generare codici, senza rete e senza leggere da console (regressione criterio 1 del piano 028). [SC-13, D-03]
3. Prova dal vivo `./scripts/dev.ps1 -Only PanelTest -FakeAgents 7` (token assente): la finestra si apre, il FakeAgent si registra e salva il token; nell'elenco processi (`Get-CimInstance Win32_Process | Select CommandLine`) il codice non compare. [SC-13]
4. Nessuna lunghezza del PIN scritta nello script (niente `\d{6,8}`, niente "6-8"/"6–8"); i valori vengono da `appsettings.json` con override di `appsettings.Development.json`; configurazione incoerente → errore chiaro. [NF-09]
5. I `SecureString` del PIN vengono rilasciati in tutti i percorsi (successo, PIN non coincidenti, 3 tentativi falliti, errore della CLI). [SC-14]
6. PSScriptAnalyzer senza warning/errori, Pester verde, `./scripts/ci.ps1` verde. [D-03]

## 7. Casi di test

| Criterio | Tipo | Input | Atteso |
| --- | --- | --- | --- |
| 1 | Pester `Scripts.Tests.ps1` (mock di `Start-Process`, `Invoke-ServerAdminCli` che restituisce `codice di registrazione ABCD-EFGH`, `Wait-ServerHealth`, `Invoke-Native`) | `dev.ps1 -Only Server -FakeAgents 3 -EnsureAdmin:$false` con token assente | `Start-Process` chiamato con `-Environment` contenente `UNDERDOME_FAKEAGENT_ENROLLMENT_CODE = 'ABCD-EFGH'`; `ArgumentList` senza `ABCD-EFGH`; output catturato (`*>&1`) senza `ABCD-EFGH`. Trait `SC-13` |
| 2 | Pester | `dev.ps1 -Only PanelTest -FakeAgents 1,7 -WhatIf` | Output con `--code-env`; `Invoke-ServerAdminCli`, `Read-Host`, `Invoke-WebRequest`, `Start-Process` mai chiamati. |
| 3 | Collaudo manuale (utente, PC di sviluppo) | Cancellare `%LOCALAPPDATA%\Underdome\FakeAgent.Dev\station-7.dpapi`, poi `./scripts/dev.ps1 -Only PanelTest -FakeAgents 7` da PowerShell come Amministratore (D-29) | Registrazione riuscita, token salvato; `Get-CimInstance Win32_Process -Filter "Name='dotnet.exe' or Name='pwsh.exe'" \| Select-Object CommandLine` senza il codice. |
| 4 | Pester (analisi testo/AST + funzione con cartella temporanea) | Testo di `dev.ps1`; `Get-DevPinPolicy` con `appsettings.json` 6/8 e `Development` 4/10; con Min 9 / Max 8; `Test-SecurePin` con PIN di 4 e di 11 cifre | Nessun letterale di lunghezza; policy 4/10; errore per 9/8; 4 cifre accettate, 11 rifiutate. Trait `NF-09` |
| 5 | Pester (mock di `Read-Host` che restituisce `SecureString` tracciati, mock di `Invoke-ServerAdminCli` che fallisce) | Tentativi non coincidenti x3; successo; CLI con codice di uscita 1 | `Dispose` verificato su ogni `SecureString` creato (es. sottoclasse/wrapper o controllo che l'accesso dopo dispose lanci `ObjectDisposedException`). Trait `SC-14` |
| 6 | `./scripts/ci.ps1` | – | Verde. |

Casi obbligatori di `billing-rules`: non applicabili.

## 8. Vincoli e rischi

- **Regola 6 di `CLAUDE.md`**: lo script non tocca utenti, registro, criteri o servizi; avvia solo processi di sviluppo nella sessione dell'utente.
- **Variabile d'ambiente**: resta leggibile da altri processi dello stesso utente finché il FakeAgent non la rimuove dal proprio ambiente (piano 030) e nella finestra fino alla chiusura del FakeAgent; il codice è monouso e scade in 10 minuti (Q22). Rischio residuo accettato per uno strumento di sviluppo.
- **`Start-Process -Environment`**: comportamento con finestra nuova da verificare sul PC di sviluppo (par. 5.1, ripiego indicato).
- **Override non letti**: `appsettings.Local.json` e variabili `Panel__Auth__*` non sono considerati dallo script; il server li applica e rifiuta un PIN non conforme.

## 9. Fuori ambito

- Modifiche al FakeAgent (piano **030**).
- Correzioni QA del piano 028 (in corso, prerequisito).
- Esclusione del FakeAgent dall'installer (Fase 2, rilievo m5).

## 10. Stato

`approvato` (2026-12-14). Risposte dell'utente alle domande del piano: Q60 = proposta consigliata (lunghezza PIN letta da Panel:Auth:MinPinLength/MaxPinLength in appsettings.json con override Development).

`implementato` (2026-12-14, `lockdown-engineer`). Note di implementazione:
- par. 5.1: usato `Start-Process -Environment` (soluzione principale); il ripiego con `SetEnvironmentVariable` non è stato applicato. La verifica dal vivo (criterio 3: finestra separata, registrazione, codice assente da `Win32_Process.CommandLine`) resta **da fare con l'utente sul PC di sviluppo**; se `-Environment` impedisse la finestra nuova, il ripiego va concordato perché il test esistente "non modifica variabili di ambiente di utente o di sistema" vieta ogni `SetEnvironmentVariable` negli script.
- il comando `Remove-Item -Path Env:<NOME>` è aggiunto da `Get-FakeAgentCommand` stesso, così l'anteprima `-WhatIf` coincide con il comando reale;
- il codice si estrae con `[regex]::Match` invece di `-match`, per non lasciarlo in `$Matches`;
- `./scripts/ci.ps1` (criterio 6) non eseguito dall'implementatore: verificati Pester su `scripts/tests` e PSScriptAnalyzer come in `scripts/test.ps1`.

`testato` (2026-12-14, qa-engineer) – esito: verificato (criterio 3 da collaudare). Scostamenti coerenti: `Remove-Item Env:` aggiunto da `Get-FakeAgentCommand` (anteprima uguale al comando reale); `[regex]::Match` invece di `-match` (il codice non resta in `$Matches`); ripiego `SetEnvironmentVariable` non applicato e da concordare solo se il collaudo lo richiede.

| Criterio | Test | Esito |
| --- | --- | --- |
| 1 – codice solo in `-Environment`, `--code-env` negli argomenti, mai in output | Pester `Piano 033 …` "passa il codice con -Environment e --code-env, mai negli argomenti né in output", "il codice non è mai scritto con Write-Host…"; **nuovo** "output inatteso della CLI: errore senza ripetere l output" | passato |
| 2 – `-WhatIf` con `--code-env`, senza codici, rete o console | "con -WhatIf non genera codici e mostra --code-env"; regressione Pester piano 028 criterio 1 | passato |
| 3 – prova dal vivo, codice assente da `Win32_Process.CommandLine` | manuale | da collaudare sul PC di sviluppo |
| 4 – lunghezza del PIN dalla configurazione | "dev.ps1 non contiene lunghezze del PIN scritte a mano", `Get-DevPinPolicy` (override, base, valori reali, 6 casi di errore), `Test-SecurePin` 4/10; **nuovo** controllo della guida (`MinPinLength`/`MaxPinLength`) | passato |
| 5 – `SecureString` rilasciati in ogni percorso | contesto "criterio 5" (successo, 3 tentativi falliti, tentativo scartato + valido, CLI codice 1, eccezione della CLI) | passato |
| 6 – PSScriptAnalyzer, Pester, `ci.ps1` verdi | `ci.ps1` (2026-12-14): PSScriptAnalyzer nessun problema, Pester 124/124 | passato |

Da collaudare a mano sul PC di sviluppo (utente):
1. Cancellare `%LOCALAPPDATA%\Underdome\FakeAgent.Dev\station-7.dpapi`; da PowerShell 7 **come Amministratore** (D-29) `./scripts/dev.ps1 -Only PanelTest -FakeAgents 7` → la finestra FakeAgent si apre **separata** (verifica di `Start-Process -Environment`), il FakeAgent si registra e salva il token.
2. Mentre la finestra è aperta: `Get-CimInstance Win32_Process -Filter "Name='dotnet.exe' or Name='pwsh.exe'" | Select-Object CommandLine` → il codice non compare; nella finestra FakeAgent, dopo `quit`, `$env:UNDERDOME_FAKEAGENT_ENROLLMENT_CODE` è vuota.
3. Primo Admin con PIN di lunghezza fuori dai limiti di `Panel:Auth` → messaggio "Il PIN deve essere composto da <min> a <max> cifre."; dopo 3 tentativi lo script si ferma.

**Stato finale: `chiuso` (2026-12-14).** Verificato da `qa-engineer` e approvato da `security-reviewer` (2026-12-14). Criterio 3 (prova dal vivo, codice assente da `Win32_Process.CommandLine`) da eseguire con l'utente.

## Domande decise

| # | Domanda | Proposta consigliata | Alternative |
| --- | --- | --- | --- |
| Q60 | **Da dove `dev.ps1` legge la lunghezza ammessa del PIN?** Oggi "6–8 cifre" è scritto nello script; se cambia la configurazione del server, lo script resta indietro. | **Leggere `Panel:Auth:MinPinLength`/`MaxPinLength` da `appsettings.json` con override di `appsettings.Development.json`** (gli stessi file che lo script legge già per l'URL); il server resta comunque l'autorità e rifiuta un PIN non valido. | (a) Nuovo comando `admin pin-policy` del server che stampa i valori effettivi (precisione massima, ma serve lavoro di `server-engineer`); (b) nessun controllo nello script, solo il messaggio d'errore del server. |
