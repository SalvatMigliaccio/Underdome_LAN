# scripts/lockdown — CLIENT (postazione), solo PC pilota

Script PowerShell 7 per utente cliente standard, shell personalizzata, criteri e registro per le scorciatoie, AppLocker/WDAC, pulizia profili e launcher (SC-01..10, AG-06, AG-13).

**Non eseguire mai sul PC di sviluppo.** Ogni script usa `SupportsShouldProcess`/`-WhatIf` e ha test Pester; si esegue solo sul PC pilota, dall'utente o con la sua conferma esplicita (D-15).

## Test

I test Pester stanno in `scripts/lockdown/tests/` (Pester ≥ 6.0). Si lanciano con tutto il resto da `./scripts/test.ps1`, oppure da soli dalla radice del repository:

```powershell
Invoke-Pester scripts/lockdown -Output Detailed
# oppure con la configurazione del repository (scripts/tests + scripts/lockdown, risultati in TestResults/pester.xml):
Invoke-Pester -Configuration (New-PesterConfiguration -Hashtable (Import-PowerShellDataFile scripts/PesterConfiguration.psd1))
```

Regola: **i test analizzano o simulano, non eseguono.** Leggono gli script con l'AST di PowerShell (`[System.Management.Automation.Language.Parser]::ParseFile`) o li provano con `Mock` di cmdlet e registro; nessun test lancia davvero uno script di lockdown né modifica utenti, registro, criteri o servizi su questa macchina (regola 6 di `CLAUDE.md`, D-15). `LockdownConventions.Tests.ps1` controlla che ogni script di questa cartella dichiari `[CmdletBinding(SupportsShouldProcess)]`, `#Requires -Version 7` e `Set-StrictMode -Version Latest`.
