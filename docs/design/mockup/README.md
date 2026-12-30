# Mockup

Sorgenti dei mockup del canvas "Mockup UI postazioni – Underdome" (Claude Design, dalla chat "Sala Lan Max"): https://claude.ai/artifact/XG1AYjc3cqF1NL7UWnvofw

Ultimo allineamento con il canvas: 2026-12-29 (file identici, salvo il percorso del logo, riscritto in `../assets/underdome-logo.png`; `--ud-text-muted` portato a `#a3b1c4` sia qui sia nel canvas, piano 064; nel canvas mancano ancora "Fine sessione", "Manutenzione" e il campo URL delle copertine del piano 049). Prima di implementare un'interfaccia, ricontrollare il canvas e aggiornare queste copie se è cambiato.

I file `.dc.html` sono componenti del canvas: richiedono il runtime del canvas (`support.js`) e **non** si aprono da soli nel browser. Servono come riferimento preciso di layout, testi, colori, dimensioni e animazioni. Da qui si leggono valori e struttura e si riscrivono come componenti React in `web/`. Il markup non va copiato così com'è.

## Postazione cliente (1920×1080)

| File | Schermata | Requisiti |
| --- | --- | --- |
| `Blocco.dc.html` | Schermata di blocco con "Richiedi accesso" e stato "Richiesta inviata" | CV-03, TR-07 |
| `Main.dc.html` | Home: card giochi numerate con animazioni di selezione, launcher e app, barra tempo/importo, legenda controller | FE-02, FE-05, FE-12, TR-07 |
| `Avvio.dc.html` | Avvio del gioco con barra animata e passaggi | tabella schermate, TR-03 |
| `Overlay.dc.html` | Menu sessione (Select+Start) | FE-08 |

## Pannello del gestore (tablet, pagina fluida ~1440 px)

| File | Schermata | Requisiti |
| --- | --- | --- |
| `Gestore.dc.html` | Mappa delle 11 postazioni, richiesta di accesso, comandi | PN-01..05 |
| `GestoreAggiornamenti.dc.html` | Controllo giornaliero e avanzamento aggiornamenti | MN-08..11 |
| `GestoreCatalogo.dc.html` | Catalogo, "Da approvare", finestra "Aggiungi gioco" | PN-10, PN-11 |

Note: copertine dei giochi e icone dei launcher sono segnaposto (nel prodotto le carica il gestore). I valori numerici nel pannello sono esempi coerenti con le tariffe. Il logo in `../assets/` è provvisorio, a bassa risoluzione.
