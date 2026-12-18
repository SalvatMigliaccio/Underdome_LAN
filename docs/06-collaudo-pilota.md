# 06 – Collaudo sul PC pilota

Registro degli esiti delle prove sul PC pilota (D-15, skill `pilot-pc-checklist`). Le prove le esegue l'utente o Max; Claude prepara i passi e registra qui gli esiti che gli vengono riferiti. Una tabella per collaudo, compilata in ordine, senza cancellare i collaudi precedenti: una nuova versione si collauda in una nuova tabella.

Regole:
- **Esito**: `passato`, `fallito`, `rimandato` (solo dove la procedura lo prevede) o `non eseguito`.
- **Versione**: data della build del pacchetto (`publish-station.ps1`) o commit.
- **Note**: misure (tempi, CPU, memoria), messaggi esatti, nomi e percorsi dei processi; per un esito `fallito`, l'ID del requisito e il riferimento al problema aperto.
- Il collaudo è `passato` solo con tutte le voci verdi. Altrimenti non si estende a 3 postazioni.

## M4 – agente e shell (piani 036–047)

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

**Esito complessivo M4**: ___ (data ___). Problemi aperti: ___.
