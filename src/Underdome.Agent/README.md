# Underdome.Agent — CLIENT (postazione, servizio SYSTEM)

**Lato:** client/postazione. Servizio di Windows con privilegi di sistema (AG-01, SC-01).

Responsabilità:
- connessione in uscita al server e riconnessione automatica, coda eventi offline (AG-02, TR-04);
- esecuzione dei comandi validati del server (AG-03) e segnalazioni (AG-04);
- avvio della shell nella sessione del cliente e suo riavvio entro 3 s (AG-06, AG-08);
- riconoscimento dei processi di gioco del catalogo (AG-09, TR-03), chiusura applicazioni (AG-10);
- preparazione e pulizia del profilo cliente (AG-05, SC-06, SC-07, SC-10).

**Vincoli anticheat (AG-11..13):** solo API standard (servizi, WTS, elenco processi, finestra in primo piano). Vietati hook globali, iniezione, driver, `ReadProcessMemory`/`WriteProcessMemory`, overlay.
Dipende da: `Underdome.Contracts`, `Underdome.Domain`.
