# web/client-ui — CLIENT (frontend postazione)

**Lato:** client/postazione. React + TypeScript + Vite, eseguito dentro `Underdome.Shell` (WebView2).

UI "10-foot" a 1920×1080 guidata dal controller (FE-01..12): schermate Blocco, Home, Dettaglio, Avvio, Overlay, Fine sessione, Manutenzione. Catalogo ricevuto dal server tramite agente, con cache locale (FE-09..11). Barra tempo/importo (TR-07).
Non parla direttamente col server: passa dalla shell e dall'agente. Mockup: `docs/design/mockup/` (Main, Blocco, Avvio, Overlay).
