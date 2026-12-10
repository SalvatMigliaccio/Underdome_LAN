# 004 – Script di build, test, sviluppo e CI locale; Pester per `scripts/lockdown`

## 1. Obiettivo

Scrivere `scripts/build.ps1`, `scripts/test.ps1`, `scripts/dev.ps1` e `scripts/ci.ps1` (PowerShell 7, si fermano al primo errore) e preparare `scripts/lockdown` per Pester con test di convenzione che non toccano il sistema, così che la CI locale (build + test) sia verde.

## 2. Requisiti

- Milestone: **M1 – Fondamenta del repository**, caselle 3 (script che fanno tutto) e 4 (CI locale verde). Chiude la milestone insieme a 001–003.
- **D-03** stack; **D-15** e regola 6 di `CLAUDE.md` (gli script di lockdown non si eseguono sul PC di sviluppo); **SC-01** come vincolo (gli script futuri di lockdown dovranno dichiarare `SupportsShouldProcess`).
- **NF-09**: gli script non contengono porte né percorsi di prodotto; le porte di sviluppo stanno nei file di configurazione dei progetti (piani 001 e 003).

## 3. Lato

**Strumenti del repository** (sviluppo); `scripts/lockdown` è lato **postazione**, ma qui si crea solo l'infrastruttura di test.

## 4. Implementatore

**`lockdown-engineer`** (unico agente con competenza PowerShell + Pester). Dipende da **001, 002, 003**: gli script chiamano la soluzione completa e il workspace web. È l'ultimo piano di M1.

## 5. Progettazione

### 5.1 File

```
scripts/
├─ common.ps1                       # funzioni condivise, dot-sourced dagli altri script
├─ build.ps1
├─ test.ps1
├─ ci.ps1                           # secondo Q23
├─ dev.ps1
├─ PesterConfiguration.psd1
├─ PSScriptAnalyzerSettings.psd1    # solo se Q22 approva PSScriptAnalyzer
├─ tests/
│  └─ Scripts.Tests.ps1
└─ lockdown/
   ├─ README.md                     # esistente: aggiungere solo la sezione "Test"
   └─ tests/
      └─ LockdownConventions.Tests.ps1
```

`scripts/setup-claude.ps1` resta invariato.

### 5.2 Intestazione comune a tutti gli script

```powershell
#Requires -Version 7.4
[CmdletBinding()]            # dev.ps1: [CmdletBinding(SupportsShouldProcess)]
param(...)
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true
. (Join-Path $PSScriptRoot 'common.ps1')
```

Più help basato su commenti (`.SYNOPSIS`, `.EXAMPLE`) in italiano. Gli script lavorano dalla radice del repository ricavata da `$PSScriptRoot` (`Push-Location`/`Pop-Location` in `try/finally`), quindi funzionano da qualunque cartella corrente.

### 5.3 `common.ps1`

- `Get-RepoRoot` → percorso della radice.
- `Invoke-Native { … } -Step 'descrizione'`: scrive `==> descrizione`, esegue il blocco, e se `$LASTEXITCODE -ne 0` lancia un'eccezione con passo e codice. (Doppia protezione rispetto a `$PSNativeCommandUseErrorActionPreference`.)
- `Assert-Tool -Name dotnet|node|npm -MinimumVersion …`: se lo strumento manca o è più vecchio, errore con messaggio in italiano che dice cosa installare. **Non installa nulla.** Versioni minime: .NET SDK 10.0, Node secondo Q12, PowerShell 7.4.
- `Assert-PesterVersion`: Pester ≥ 6.0 (Q22), altrimenti errore che dice come installarlo (lo fa l'utente).

### 5.4 `build.ps1`

Parametri: `-Configuration Debug|Release` (default `Release`), `-Clean` (switch).
Passi, ognuno con `Invoke-Native`:
1. `Assert-Tool` per dotnet, node, npm.
2. Se `-Clean`: `dotnet clean`, rimozione di `web/node_modules` e delle `dist`.
3. `dotnet restore Underdome.sln --locked-mode` (se Q08 approva i lock file; altrimenti `dotnet restore`).
4. `dotnet build Underdome.sln -c $Configuration --no-restore` (i warning sono già errori da `Directory.Build.props`).
5. `npm ci --prefix web` se `web/node_modules` manca o con `-Clean`.
6. Secondo Q23: `npm --prefix web run lint`, `run typecheck`, `run format:check`.
7. `npm --prefix web run build`.
8. Riepilogo finale: `Build OK (<configurazione>, <durata>)`.

### 5.5 `test.ps1`

Parametri: `-Configuration` (default `Release`), `-NoBuild` (switch, passato a `dotnet test`).
1. `dotnet test Underdome.sln -c $Configuration [--no-build] --logger "console;verbosity=normal"`.
2. `npm --prefix web test` (gli script dei pacchetti usano già `vitest run`: niente `-- --run`).
3. Se Q22 approva PSScriptAnalyzer: `Invoke-ScriptAnalyzer -Path scripts -Recurse -Settings scripts/PSScriptAnalyzerSettings.psd1`; qualunque risultato di gravità `Warning` o `Error` fa fallire lo script.
4. `Assert-PesterVersion`; `$cfg = New-PesterConfiguration -Hashtable (Import-PowerShellDataFile scripts/PesterConfiguration.psd1)`; `Invoke-Pester -Configuration $cfg`; se `FailedCount -gt 0` o `Result -ne 'Passed'` → errore.
5. Riepilogo finale con i conteggi di Pester (passati, falliti, saltati). I conteggi di `dotnet test` e Vitest restano nel loro output.

Si ferma al primo passo che fallisce (regola della skill `build-and-test`).

### 5.6 `ci.ps1` (secondo Q23)

`build.ps1 -Configuration Release` poi `test.ps1 -Configuration Release -NoBuild`; codice d'uscita ≠ 0 al primo errore; riga finale `CI locale: OK` con la durata. Nessun hook di git.

### 5.7 `dev.ps1`

`[CmdletBinding(SupportsShouldProcess)]`, parametro `-Only All|Server|Panel|Client` (default `All`). Secondo Q24, per ogni componente scelto un `Start-Process pwsh -ArgumentList '-NoExit','-Command', …` in una finestra separata, protetto da `$PSCmdlet.ShouldProcess`:
- Server: `dotnet watch --project src/Underdome.Server run` (porta da `appsettings.Development.json`, piano 001);
- Panel: `npm --prefix web run dev --workspace @underdome/panel`;
- Client: `npm --prefix web run dev --workspace @underdome/client-ui`.

Nessun numero di porta nello script: stampa solo quali componenti ha avviato; gli URL li mostrano `dotnet` e Vite nelle rispettive finestre.

### 5.8 Pester

`scripts/PesterConfiguration.psd1`:
- `Run.Path = @('scripts/tests', 'scripts/lockdown')`, `Run.PassThru = $true`, `Run.Exit = $false`;
- `Output.Verbosity = 'Detailed'`;
- `TestResult.Enabled = $true`, `TestResult.OutputFormat = 'NUnitXml'`, `TestResult.OutputPath = 'TestResults/pester.xml'` (cartella già ignorata da git).

Tutti i test lavorano **solo** con l'AST (`[System.Management.Automation.Language.Parser]::ParseFile`) o con `Mock`; nessun test esegue davvero uno script di `scripts/lockdown`. Compatibili con **Pester 6** (versione installata 6.3.0): l'implementatore verifica sulla documentazione di Pester 6 le differenze rispetto alla 5 e usa solo sintassi supportata dalla 6.

`scripts/tests/Scripts.Tests.ps1`:
- `Describe 'D-03 convenzioni degli script del repository'`, con `-ForEach` su ogni `scripts/*.ps1` (incluso `setup-claude.ps1`) scoperto in `BeforeDiscovery`: contiene `#Requires -Version 7…`, `Set-StrictMode -Version Latest`, `$ErrorActionPreference = 'Stop'`, `[CmdletBinding(`.
- `Describe 'D-03 Invoke-Native'`: con `pwsh -NoProfile -Command 'exit 3'` lancia un'eccezione che cita il passo e il codice 3; con `exit 0` non lancia.
- `Describe 'D-03 dev.ps1'`: con `Mock Start-Process` e `-Only Panel -WhatIf` → `Start-Process` chiamato 0 volte; con `-Only Panel` senza `-WhatIf` → chiamato 1 volta con argomenti che contengono `@underdome/panel`; con `-Only All` → 3 volte.
- `Describe 'NF-09 nessuna porta negli script'`: nessuno script in `scripts/*.ps1` contiene un numero di porta (`\b(5443|5173|5174)\b`).

`scripts/lockdown/tests/LockdownConventions.Tests.ps1`:
- `Describe 'SC-01 / D-15 convenzioni degli script di lockdown'`, `-ForEach` sugli script `scripts/lockdown/**/*.ps1` esclusi i `*.Tests.ps1` (oggi nessuno: zero casi, previsto): ogni script ha `[CmdletBinding(SupportsShouldProcess…)]`, `#Requires -Version 7`, `Set-StrictMode -Version Latest`.
- `Describe 'D-15 avvertenza PC di sviluppo'`: `scripts/lockdown/README.md` esiste e contiene `Non eseguire mai sul PC di sviluppo` (garantisce almeno un test eseguito nella cartella).

`scripts/lockdown/README.md`: aggiungere solo una sezione "Test" che spiega `Invoke-Pester` con la configurazione e la regola "i test analizzano o simulano, non eseguono".

### 5.9 `PSScriptAnalyzerSettings.psd1` (se Q22)

Regole predefinite con `Severity = @('Error','Warning')`; esclusione motivata di `PSAvoidUsingWriteHost` solo per gli script di build (output per l'utente), con commento.

## 6. Criteri di accettazione

1. `./scripts/build.ps1` termina con codice 0 sul repository completato da 001–003: build .NET Release senza warning, lint/typecheck/format web (se Q23), build web. [D-03]
2. `./scripts/test.ps1` termina con codice 0 ed esegue xUnit (tutti i progetti di test), Vitest (tutti i pacchetti), PSScriptAnalyzer (se Q22) e Pester (`scripts/tests` e `scripts/lockdown`); stampa i conteggi di Pester. [D-03]
3. `./scripts/ci.ps1` esegue build e test in sequenza e termina con `CI locale: OK`. [D-03]
4. Ogni script si ferma al primo errore con codice ≠ 0: un test xUnit reso fallito apposta fa uscire `test.ps1` con codice ≠ 0 senza eseguire i passi successivi; un errore di TypeScript fa fallire `build.ps1`. [D-03]
5. Gli script funzionano lanciati da una cartella diversa dalla radice (es. da `web/`). [D-03]
6. Se manca uno strumento o la versione è troppo vecchia, lo script si ferma con un messaggio che dice cosa installare, senza installare nulla. [CLAUDE.md, prerequisiti]
7. `dev.ps1 -WhatIf` non avvia alcun processo; `dev.ps1 -Only Panel` avvia solo il pannello. [D-03]
8. Nessuno script contiene numeri di porta o percorsi di prodotto. [NF-09]
9. I test Pester di `scripts/lockdown` non eseguono alcuno script di lockdown né modificano utenti, registro o criteri; sono compatibili con Pester 6. [D-15, SC-01]
10. `test.ps1` produce `TestResults/pester.xml` (ignorato da git). [D-03]
11. Ogni `Describe` Pester inizia con un ID di requisito o decisione. [requirements-traceability]
12. La CI locale è verde anche da un clone pulito: `git clone` del repository in una cartella temporanea, poi `./scripts/ci.ps1`. [D-03]

## 7. Casi di test

| Criterio | Tipo | Input | Atteso |
| --- | --- | --- | --- |
| 1 | Comando (qa) | `./scripts/build.ps1` | Codice 0, `Build OK` |
| 2 | Comando (qa) | `./scripts/test.ps1` | Codice 0; conteggi: xUnit (5 test, 6 con Q09), Vitest (6 file), Pester (tutti verdi) |
| 3 | Comando (qa) | `./scripts/ci.ps1` | Codice 0, `CI locale: OK` |
| 4 | Manuale (qa) | (a) `Assert.Fail()` temporaneo in un test xUnit; (b) `const x: number = 'a'` temporaneo in `App.tsx` | (a) `test.ps1` esce ≠ 0 e non esegue Vitest/Pester; (b) `build.ps1` esce ≠ 0. Ripristino → verde |
| 5 | Comando (qa) | `cd web; ../scripts/test.ps1` | Codice 0 |
| 6 | Pester + manuale | `Mock Get-Command` per `node` assente in un test di `Assert-Tool`; prova manuale non necessaria | Eccezione con messaggio di installazione |
| 7 | Pester | `Scripts.Tests.ps1`, `Describe 'D-03 dev.ps1'` | Conteggi delle chiamate attesi |
| 8 | Pester | `Describe 'NF-09 nessuna porta negli script'` | Verde |
| 9 | Ispezione (qa) + Pester | Lettura dei test in `scripts/lockdown/tests` | Solo AST/lettura file; nessun `&`/`.` su script di lockdown |
| 10 | Comando (qa) | `Test-Path TestResults/pester.xml`; `git check-ignore TestResults/pester.xml` | Presente e ignorato |
| 11 | Ispezione (qa) | `Grep "Describe '"` in `scripts/` | Ogni `Describe` con ID |
| 12 | Comando (qa) | `git clone . $env:TEMP\ud-ci-check; cd $env:TEMP\ud-ci-check; ./scripts/ci.ps1` | Codice 0 (richiede Q01 = sì; altrimenti copia della cartella senza `bin/obj/node_modules`) |

Casi obbligatori di `billing-rules`: non applicabili.

## 8. Vincoli e rischi

- **Regola 6 di CLAUDE.md**: nessun test esegue script di lockdown; nessuno script di questo piano tocca utenti, criteri, registro o servizi. `dev.ps1` avvia solo processi di sviluppo nella sessione dell'utente.
- **Pester 6**: la skill `build-and-test` e `04-progettazione-tecnica.md` §9 citano Pester 5. Il piano richiede Pester ≥ 6.0; l'allineamento dei documenti spetta alla sessione principale (Q22).
- **`$PSNativeCommandUseErrorActionPreference`** richiede PowerShell 7.4+ (installata 7.7.1): per questo `#Requires -Version 7.4`.
- **Prerequisiti**: gli script non installano mai strumenti o moduli (`PSScriptAnalyzer`, Pester, certificato di sviluppo): lo fa l'utente.
- **Durata**: `test.ps1` esegue tutto in sequenza; se diventa lento si valuterà in seguito un'esecuzione parziale.
- Nessun impatto su anticheat; nessuna verifica sul PC pilota.

## 9. Fuori ambito

- Script di lockdown veri (`Install-Station.ps1` ecc., M6).
- CI su servizi remoti, hook di git, pubblicazione di pacchetti, installer.
- Avvio del server come servizio di Windows.

## 10. Domande decise

Approvate dall'utente il 2026-12-09 così come proposte.

| # | Domanda | Decisione |
| --- | --- | --- |
| Q22 | Pester 6 e PSScriptAnalyzer. Sul PC c'è Pester 6.3.0, mentre skill e progettazione dicono Pester 5. PSScriptAnalyzer: non so se è installato. | Pester ≥ 6.0 come minimo dichiarato, con aggiornamento della skill `build-and-test` e di §9 della progettazione. PSScriptAnalyzer **sì**, obbligatorio in `test.ps1`: lo installi tu (`Install-PSResource PSScriptAnalyzer -Scope CurrentUser`); se manca, lo script si ferma e lo dice. |
| Q23 | Dove stanno lint, controllo dei tipi e formattazione, e cosa è la "CI locale". | `build.ps1` = build .NET + lint, typecheck, `format:check` e build web (un errore di stile blocca la build, come per i warning .NET). `test.ps1` = solo test. `ci.ps1` = `build.ps1` + `test.ps1 -NoBuild`, da lanciare prima di ogni commit. Nessun hook di git automatico. |
| Q24 | Come `dev.ps1` avvia server, pannello e frontend. | Tre finestre PowerShell separate (output leggibile, si chiudono una per una), con `-Only` per avviarne solo una. Alternativa: job in background con output mescolato in una sola finestra. |

Domande trasversali (Q01..Q10, Q25) nel piano 001.

## 11. Stato

`approvato` (2026-12-09)

`implementato, in attesa di qa-engineer` (2026-12-09, `lockdown-engineer`). Note di implementazione:
- **Pester 6**: un `Describe -ForEach` con array vuoto è un errore di discovery; il `Describe` sugli script di lockdown usa `-AllowNullOrEmptyForEach` (zero casi oggi, previsto). Asserzioni solo `Should -…` e `Should -Invoke` (niente `Assert-MockCalled`).
- **PSScriptAnalyzer non installato** su questa macchina: `test.ps1` (e quindi `ci.ps1`) si ferma al controllo dei prerequisiti con il comando da lanciare. Il controllo dei moduli (Pester, PSScriptAnalyzer) è fatto **all'inizio** di `test.ps1` insieme agli altri prerequisiti, non al passo 3, per non far girare i test .NET e web prima di scoprire che manca. Le impostazioni dell'analizzatore non sono state provate con il modulo vero: il flusso è stato provato solo con un modulo finto nella cartella temporanea.
- `PSScriptAnalyzerSettings.psd1`: oltre all'esclusione di `PSAvoidUsingWriteHost` (applicata da `test.ps1` solo a `scripts/*.ps1`, perché il file di impostazioni non può limitarla a dei percorsi) è escluso `PSUseBOMForUnicodeEncodedFile`, che contraddice Q03 (UTF-8 senza BOM) su ogni file con accenti, compreso `setup-claude.ps1`.
- Test NF-09: le porte non sono scritte nel test, si leggono da `appsettings.Development.json` e dai `vite.config.ts` (con un test che verifica di averne trovate 3), così nemmeno `scripts/tests` contiene numeri di porta.
- Aggiunti test Pester per `Assert-Tool` (strumento mancante, troppo vecchio, sufficiente) e per `Assert-PesterVersion`/`Assert-ScriptAnalyzer` (caso 6 di §7).
- Versioni minime di .NET e Node lette da `global.json` e `web/.nvmrc` (una sola fonte); npm ≥ 10.
- `build.ps1`, `test.ps1` e `ci.ps1` terminano sempre con `exit 0`/`exit 1`, così il codice di uscita è affidabile sia con `pwsh -File` sia lanciandoli da una sessione aperta; `ci.ps1` legge `$LASTEXITCODE` dei due script.

`verificato in parte` (2026-12-10, `qa-engineer`): i criteri 2, 3 e 12 aspettano PSScriptAnalyzer o il commit dell'utente. Esito per criterio:
- 1: `./scripts/build.ps1` → codice 0, `Build OK (Release)`; build .NET con 0 avvisi; lint, typecheck, format:check e build web passati.
- 2: **bloccato, manca PSScriptAnalyzer**: `test.ps1` si ferma subito con il messaggio di installazione e codice 1. Suite eseguite a parte: xUnit 6/6, Vitest 20/20 (6 file), Pester 48 passati, 0 falliti, 0 saltati.
- 3: **bloccato, manca PSScriptAnalyzer**: `ci.ps1` esegue `build.ps1` (OK), poi `test.ps1` fallisce, e termina con `CI locale: FALLITA` e codice 1. Si fermerebbe comunque al primo errore.
- 4: (a) **bloccato via `test.ps1`**: lo script si ferma ai prerequisiti prima di xUnit. `Assert.Fail` temporaneo: `dotnet test` esce con 1; l'uscita su codice ≠ 0 è coperta dal test Pester `Invoke-Native`. File ripristinato, hash `00b2e056…6cc6c` uguale prima e dopo. (b) `export const qaProbe: number = 'a'` in `App.tsx`: `build.ps1` si ferma a `npm run typecheck` (TS2322) con codice 1 e non esegue i passi successivi; file ripristinato con lo stesso hash.
- 5: `../scripts/build.ps1 -Configuration Debug` lanciato da `web/` → codice 0. `test.ps1` lanciato da `web/` si ferma ai prerequisiti (bloccato come al punto 2).
- 6: con PSScriptAnalyzer davvero assente lo script si ferma e dice come installarlo; i test Pester coprono `node` mancante o troppo vecchio e Pester < 6.
- 7, 8: test Pester verdi (`dev.ps1` con `Start-Process` simulato: 0, 1 e 3 chiamate; nessuna porta negli script).
- 9: `LockdownConventions.Tests.ps1` usa solo AST e lettura di file; nessuno script di lockdown viene eseguito. Compatibile con Pester 6.3.0.
- 10: `TestResults/pester.xml` prodotto da `Invoke-Pester` con `scripts/PesterConfiguration.psd1` e ignorato da git. Il percorso via `test.ps1` è bloccato come al punto 2.
- 11: tutti i `Describe` iniziano con un ID (`D-03`, `NF-09`, `SC-01 / D-15`, `D-15`).
- 12: **da fare dopo il commit dell'utente** (clone pulito e `ci.ps1`, con PSScriptAnalyzer installato).

`corretto` (2026-12-10, `lockdown-engineer`), dopo l'installazione di PSScriptAnalyzer 1.25.0. Note:
- **Causa**: `ci.ps1` falliva con `Value System.Object[] for key excluderules has the wrong data type`. PSScriptAnalyzer accetta per `-Settings` solo `string[]` in `ExcludeRules`/`IncludeRules`/`Severity`, mentre `Import-PowerShellDataFile` e `@(... | Where-Object ...)` producono `object[]`.
- **Correzione**: nuova funzione `Get-ScriptAnalyzerConfiguration` in `scripts/common.ps1` (legge il `.psd1`, converte quelle chiavi in `[string[]]`, aggiunge `-AdditionalExcludeRules` per una sola chiamata). `test.ps1` la usa per le tre chiamate a `Invoke-ScriptAnalyzer`. Regole invariate: `PSUseBOMForUnicodeEncodedFile` esclusa ovunque, `PSAvoidUsingWriteHost` esclusa solo per `scripts/*.ps1`; nessuna esclusione nuova.
- **Segnalazioni dell'analizzatore vero**, corrette negli script: `PSUseSingularNouns` sul primo nome della funzione (`Get-ScriptAnalyzerSettings` → `Get-ScriptAnalyzerConfiguration`); `PSReviewUnusedParameter` su `Test-AstHasCommand` in `scripts/tests/Scripts.Tests.ps1` (il parametro era usato solo nel predicato di `FindAll`, che l'analizzatore non vede: il filtro ora è in un `foreach`). Nessuna segnalazione sugli altri script.
- **Test nuovi** (`Describe 'Q22 impostazioni di PSScriptAnalyzer (tipi string[])'`): tipo `string[]` di `ExcludeRules` e `Severity` per le due configurazioni, contenuto delle esclusioni, `test.ps1` che costruisce le impostazioni solo con la funzione (AST), e il modulo vero che accetta le impostazioni su uno script di prova (saltato se il modulo manca). `test.ps1` non viene eseguito dai test.
- **`pwsh -NoProfile -File ./scripts/ci.ps1`**: codice 0, `CI locale: OK`. xUnit 6/6 (3 progetti × 2), Vitest 20/20 (6 file), PSScriptAnalyzer nessun problema, Pester 52 passati, 0 falliti, 0 saltati. Criteri 2 e 3 ora da riverificare da `qa-engineer`; il 12 resta dopo il commit dell'utente.

**Stato finale: `chiuso` (2026-12-10).** CI locale verde nel repository e su un clone pulito (`ci.ps1`: 6 xUnit, 20 Vitest, 52 Pester, PSScriptAnalyzer senza problemi).

`modifica` (2026-12-10, `lockdown-engineer`, approvata dall'utente): temporanei delle corse fuori dal disco di sistema.
- `scripts/common.ps1`: `Use-RepoTempDirectory` crea `<radice>\.tmp` (ricavata da `Get-RepoRoot`, nessun percorso fisso) e imposta `$env:TEMP`/`$env:TMP` solo per il processo dello script e i suoi figli (`dotnet test`, `npm`, Pester); `Restore-TempEnvironment` rimette i valori originali; `Clear-RepoTempDirectory` svuota solo il contenuto di `.tmp` senza seguire junction o link simbolici e senza lanciare eccezioni (gli elementi in uso restano, con un avviso). Nessuna variabile di utente o di sistema viene toccata.
- `build.ps1`, `test.ps1`, `ci.ps1` usano la funzione e ripristinano TEMP/TMP nel `finally`; `test.ps1` e `ci.ps1` svuotano `.tmp` nel `finally`, anche con test falliti. `dev.ps1` no: i processi che avvia vivono più dello script, quindi non c'è un momento sicuro per svuotare `.tmp` o ripristinare TEMP.
- `.gitignore`: `.tmp/` prima di `!*.example`.
- Test Pester (AST e Mock, nessuno script eseguito): i tre script chiamano la funzione e ripristinano nel `finally`; `test.ps1`/`ci.ps1` svuotano nel `finally`; la funzione crea e punta TEMP/TMP solo dentro la radice; lo svuotamento non tocca file fuori da `.tmp` né la destinazione di una junction; nessuno script contiene lettere di unità fisse, `SetEnvironmentVariable` o `setx`.
- Limite noto: processi che restano vivi dopo la corsa (per esempio il server di compilazione `VBCSCompiler`, avviato durante la corsa) mantengono TEMP su `.tmp`; i loro file eventualmente in uso si ripuliscono alla corsa successiva.
