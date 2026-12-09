# scripts/lockdown — CLIENT (postazione), solo PC pilota

Script PowerShell 7 per utente cliente standard, shell personalizzata, criteri e registro per le scorciatoie, AppLocker/WDAC, pulizia profili e launcher (SC-01..10, AG-06, AG-13).

**Non eseguire mai sul PC di sviluppo.** Ogni script usa `SupportsShouldProcess`/`-WhatIf` e ha test Pester; si esegue solo sul PC pilota, dall'utente o con la sua conferma esplicita (D-15).
