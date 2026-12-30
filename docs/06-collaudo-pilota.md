# 06 – Collaudo sul PC pilota

Registro degli esiti delle prove sul PC pilota (D-15, skill `pilot-pc-checklist`). Le prove le esegue l'utente o Max; Claude prepara i passi e registra qui gli esiti che gli vengono riferiti. Una tabella per collaudo, compilata in ordine, senza cancellare i collaudi precedenti: una nuova versione si collauda in una nuova tabella.

Regole:
- **Esito**: `passato`, `fallito`, `rimandato` (solo dove la procedura lo prevede) o `non eseguito`.
- **Versione**: data della build del pacchetto (`publish-station.ps1`) o commit.
- **Note**: misure (tempi, CPU, memoria), messaggi esatti, nomi e percorsi dei processi; per un esito `fallito`, l'ID del requisito e il riferimento al problema aperto.
- Il collaudo è `passato` solo con tutte le voci verdi. Altrimenti non si estende a 3 postazioni.

## M4 – agente e shell (piani 036–056)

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
| 15 | | | "Riprova pulizia" (050, 052, 056; SC-10, CV-01, D-22), sezione "Riprova pulizia" di `docs/guides/pilot-m4-agent-shell.md`: (1) `Bloccata`, consenso impostato, "Riprova pulizia" → `Pulizia` → `Pronta`; (2) cavo staccato **prima** di premere, attesa di almeno 60 s (comando scaduto), cavo ricollegato → resta `Bloccata`, evento 1364 assente o senza collegamento; nuovo "Riprova pulizia" → `Pronta`; (3) senza consenso → `Pulizia` → `Bloccata` con avviso. L'esito perso dopo una pulizia vera è coperto dai test automatici | | Caso 2, evento 1364: assente / motivo ___ |
| 16 | | | Registro del 429 (050; NF-06, PN-14): dal pannello oltre `Catalog:RemoteFetch:RateLimit:PermitLimit` importazioni da indirizzo in una finestra → messaggio "troppi scaricamenti" e **una sola** voce `MediaFetchFailed` (`rate-limited`) nel registro per quella finestra, senza indirizzo | | |
| 17 | | | Ambiente ad elenco ammesso (054, I-A; SC-01, SC-03, SC-04, Q87), paragrafo 13 della guida, passi A1–A6: da `Cliente` `setx` anche di `NODE_OPTIONS`, `ELECTRON_RUN_AS_NODE`, `QT_PLUGIN_PATH`, `JAVA_TOOL_OPTIONS`, `__COMPAT_LAYER`, `PATHEXT=.COM;.EXE;.EVIL`; nuovo accesso; in Process Explorer (scheda Environment) di `Underdome.Shell.exe`, Discord e un launcher nessuna di quelle variabili, `PATHEXT` e `ProgramFiles` della macchina, `USERPROFILE`/`APPDATA`/`TEMP` del cliente; poi pulizia con `reg delete` | | Variabile passata (nome, processo): ___ |
| 18 | | | Sette launcher con l'ambiente filtrato (054, A4; AG-07, Q87): Steam, Epic, Riot, Battle.net, EA app, Ubisoft Connect, Discord avviati dalla home: parte / schermata di accesso / avvia un gioco. Un launcher rotto non si corregge allargando l'elenco senza un piano | | Steam ___; Epic ___; Riot ___; Battle.net ___; EA ___; Ubisoft ___; Discord ___; variabile mancante: ___ |
| 19 | | | Shell sorvegliata e pipe (054, I-B; SC-01, AG-06, AG-08, Q93), paragrafo 15 della guida: B1 copia avviata a mano con `COR_ENABLE_PROFILING=1` chiusa entro 3 s (evento 1760, avviso `foreign-shell` una volta), B2 seconda copia esce senza 1853, B3 `Restart-Service Underdome.Agent` con la shell aperta → stessa shell adottata (1755, 1855, nessun 1760), B4 riavvio normale ≤ 3 s senza 1853 né `pipe-client-rejected` | | B4 `ElapsedMs`: ___ ms; B3 stesso PID: sì/no |
| 20 | | | Cambio utente e ritorno (054, scostamento 4 delle note; SC-01, AG-08): con la shell aperta, Cambia utente → amministratore, poi ritorno a `Cliente`. Comportamento atteso dal codice: la shell rimasta nella sessione del cliente viene chiusa e sostituita (evento 1760 e avviso `foreign-shell`), entro 3 s. Annotare se lo schermo nero o l'avviso sono accettabili per Max | | Evento 1760: sì/no; tempo: ___ s |
| 21 | | | Proprietari delle cartelle dei dati (054 C1, 055; SC-01, SC-07, D-31): installazione pulita, **prima** dell'avvio `(Get-Acl C:\ProgramData\Underdome).Owner` = `BUILTIN\Administrators`; dopo l'avvio `Agent`, `Cache`, `Cache\media` = `NT AUTHORITY\SYSTEM`; nessun evento 1013 `DataDirectoryUnsafe` | | Proprietari: radice ___, Agent ___, Cache ___, media ___ |
| 22 | | | Installazione con l'account Administrator integrato (055; SC-01, NF-08), se attivo sul pilota: radice rimossa prima, installazione, proprietario della radice `BUILTIN\Administrators`, l'agente parte senza 1013 `untrusted-owner`. Se l'account non è attivo: `non eseguito` con nota "non provato" | | |
| 23 | | | Radice fuori da ProgramData rifiutata (054, 055; NF-09, Q94): `Install-UnderdomeStation.ps1 -WhatIf -DataRoot D:\Dati\Underdome` (o un'altra unità) si ferma con "-DataRoot deve stare direttamente in ProgramData"; nessuna modifica | | |

**Esito complessivo M4**: prova generale riuscita (data: entro il 2026-12-29, riferita dall'utente). Server installato sul tablet e agente con shell su un PC di Max: dopo un'installazione lunga, il sistema ha funzionato. Le singole voci della tabella non sono state riportate e restano da compilare. Problemi aperti: nessuno segnalato; restano i requisiti rimandati a M6 (vedi `docs/02-piano-di-lavoro.md`, M6).
