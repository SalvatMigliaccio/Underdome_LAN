# Underdome.Shell — CLIENT (postazione, utente standard)

**Lato:** client/postazione. Processo WPF + WebView2 a schermo intero che sostituisce explorer.exe per l'utente cliente (AG-06).

Responsabilità:
- ospitare il frontend compilato di `web/client-ui`;
- inoltrare le richieste del frontend all'agente tramite named pipe (avvio voci del catalogo AG-07, chiusura AG-10);
- portarsi in primo piano per l'overlay, senza disegnare sopra i giochi (AG-11, FE-08).

Gira con privilegi da utente standard (SC-01): tutto ciò che richiede privilegi passa dall'agente.
Dipende da: `Underdome.Contracts`.
