# 06 – Collaudo sul PC pilota

Registro degli esiti delle prove sul PC pilota (D-15, skill `pilot-pc-checklist`). Le prove le esegue l'utente o Max; Claude prepara i passi e registra qui gli esiti che gli vengono riferiti. Una tabella per collaudo, compilata in ordine, senza cancellare i collaudi precedenti: una nuova versione si collauda in una nuova tabella.

Regole:
- **Esito**: `passato`, `fallito`, `rimandato` (solo dove la procedura lo prevede) o `non eseguito`.
- **Versione**: data della build del pacchetto (`publish-station.ps1`) o commit.
- **Note**: misure (tempi, CPU, memoria), messaggi esatti, nomi e percorsi dei processi; per un esito `fallito`, l'ID del requisito e il riferimento al problema aperto.
- Il collaudo è `passato` solo con tutte le voci verdi. Altrimenti non si estende a 3 postazioni.

## M4 – agente e shell (piani 036–053)

Procedura: `docs/guides/pilot-m4-agent-shell.md`, paragrafo 12.

PC pilota: postazione n. ___, MAC ___, Windows ___ (build ___), WebView2 Runtime ___, .NET Desktop Runtime ___.

| # | Data | Versione | Prova | Esito | Note |
| --- | --- | --- | --- | --- | --- |
| 1 | | | Installazione e avvio senza accesso (046; AG-01, SC-01, NF-08) | | |
| 2 | | | Registrazione, collegamento, cavo staccato 2 min (036, 037; AG-02, TR-04, WL-01) | | |
| 3 | | | Richiesta, accettazione, fine sessione, conto, pulizia con e senza consenso (038; AG-03..05) | | |
| 4 | | | Catalogo e installati, catalogo senza tablet (039; FE-09, FE-10) | | |
| 5 | | | Shell: schermo intero, non elevata, riavvio ≤ 3 s (3 misure), ciclo di crash (040, 042; AG-06, AG-08, SC-01) | | Misure (`ElapsedMs` dell'evento 1754): ___ ms, ___ ms, ___ ms; eventi 1753 `ShellStartFailed`: nessuno / codice Win32 ___ |
| 6 | | | Pipe: client estraneo rifiutato, secondo utente negato (041; SC-01) | | |
| 7a | | | Fortnite (EAC): avvio, tempo solo al gioco, partita completa senza anticheat, chiusura (044, 045; NF-01, TR-03, AG-07, AG-09..11) | | Ritardo tempo: ___ s; processo: ___; percorso: ___; QueryFullProcessImageName: riuscito/negato; PROCESS_TERMINATE: concesso/negato; chiusura con WM_CLOSE/terminazione |
| 7b | | | League of Legends (Vanguard): come 7a | | come 7a |
| 7c | | | Warzone (Ricochet): come 7a | | come 7a |
| 7d | | | Rocket League: come 7a | | come 7a |
| 8 | | | Spegni, Wake-on-LAN, Riavvia, Termina sessione e spegni (045; WL-05, WL-03, D-20) | | Tempo di spegnimento: ___ s; Online dopo WoL: ___ min |
| 9 | | | CPU e memoria di agente e shell durante una partita, prima misura (NF-03) | | Agente: ___% / ___ MB; shell: ___% / ___ MB; WebView2: ___ MB; gioco: ___ |
| 10 | | | Prove di fuga (Win, Ctrl+Alt+Canc, AppLocker) | rimandato | Rimandate a M6 (AG-13, SC-03, SC-04) |
| 11 | | | Radice dei dati creata dallo script (053; SC-01, SC-07): prima dell'installazione rimuovere `C:\ProgramData\Underdome` di prove vecchie; dopo l'installazione e **prima** dell'avvio del servizio `icacls "%ProgramData%\Underdome"` = solo `SYSTEM` e `Administrators` `(OI)(CI)(F)` e `Cliente:(RX)`, nessuna `(I)`; proprietario (`(Get-Acl C:\ProgramData\Underdome).Owner`) `BUILTIN\Administrators` o `NT AUTHORITY\SYSTEM`; dopo il primo avvio dell'agente `icacls` identico (l'agente non la riapplica) | | Proprietario: ___; `icacls` prima/dopo l'avvio uguali: sì/no |
| 12 | | | Cartelle dell'agente (052; SC-01, SC-07, FE-11): `icacls` di `…\Agent`, `…\Cache`, `…\Cache\media` come nel piano 052 §5.1, nessuna `(I)` da `ProgramData`; come `Cliente` `echo x > C:\ProgramData\Underdome\x.txt` e `mkdir C:\ProgramData\Underdome\Cache\media2` negati; la shell mostra le copertine | | |
| 13 | | | Rifiuto dei collegamenti (052, 053; SC-01): a servizio fermo, junction al posto di `Cache\media` → avviso `unsafe-cache-directory` sul pannello, nessuna copertina, `icacls` della cartella di prova invariato; junction al posto della radice → `Install-UnderdomeStation.ps1 -WhatIf` si ferma con "è un collegamento". Ripristinare | | |
| 14 | | | Ambiente del cliente (051; SC-01, SC-12, Q87): da `Cliente` `setx` di `DOTNET_STARTUP_HOOKS`, `WEBVIEW2_ADDITIONAL_BROWSER_ARGUMENTS=--remote-debugging-port=9222`, `DOTNET_ENVIRONMENT=Development`, `ProgramFiles`, `COR_ENABLE_PROFILING`; nuovo accesso: shell normale, `netstat -ano \| findstr 9222` vuoto, ambiente di `Underdome.Shell.exe` e di un gioco (Process Explorer da amministratore) senza quelle variabili e con `ProgramFiles=C:\Program Files`; Steam, Epic, Riot, Battle.net partono; file trascinato sulla shell non si apre; poi `reg delete HKCU\Environment /v <nome> /f` | | Launcher rotti dal filtro di `Path`: ___ |
| 15 | | | "Riprova pulizia" con esito perso (050, 052; SC-10, CV-02, D-22): postazione `Bloccata` senza consenso alla pulizia parziale, poi consenso, cavo staccato, "Riprova pulizia" dal pannello, cavo ricollegato dopo più di 30 s → la postazione torna `Pronta` sul pannello senza altri comandi (registro: `RetryCleanupReconciled`); ripetere senza consenso → resta `Bloccata` | | |
| 16 | | | Registro del 429 (050; NF-06, PN-14): dal pannello oltre `Catalog:RemoteFetch:RateLimit:PermitLimit` importazioni da indirizzo in una finestra → messaggio "troppi scaricamenti" e **una sola** voce `MediaFetchFailed` (`rate-limited`) nel registro per quella finestra, senza indirizzo | | |

**Esito complessivo M4**: ___ (data ___). Problemi aperti: ___.
