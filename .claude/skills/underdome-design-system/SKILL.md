---
name: underdome-design-system
description: Palette, font, componenti, animazioni e regole di layout dello stile Underdome per l'interfaccia della postazione (10-foot UI, controller) e per il pannello del gestore (tablet touch). Usala prima di scrivere o modificare qualsiasi interfaccia in web/.
---

# Design system Underdome

Leggi `docs/design/design-system.md` (riferimento completo) e usa `docs/design/tokens.css` così com'è, importato da `web/design-system`. I mockup sono in `docs/design/mockup/` (vedi il README lì).

## In breve
- **Mood**: terminale da bunker. Sfondo verde militare `#224734` con scanlines, superfici nere, verde fosforo `#4ADE80` con bagliore per titoli e focus, strisce di pericolo `#E49B22`/nero come separatori, giallo `#F4DD16` per tempo, importo e richieste.
- **Font**: titoli, numeri ed etichette in monospazio maiuscolo (`--ud-font-mono`, provvisoriamente Share Tech Mono, da confermare dal CSS del sito); testo in Inter (`--ud-font-sans`). Titoli di sezione con prefisso `❯ ❯`.
- **Logo**: immagine, `docs/design/assets/underdome-logo.png` (provvisorio). Non ricrearlo con un font.

## Postazione (`web/client-ui`)
- Viewport 1920×1080, scalabile a 2560×1440 (FE-03). Testo minimo 18 px, titoli 48 px.
- Layout della home: barra superiore nera (logo, "POSTAZIONE NN", sezioni LB/RB, tempo e importo) + striscia di pericolo + "❯ ❯ SELEZIONA IL TUO GIOCO" + griglia di card numerate 01…N + riga "Launcher e app" + legenda del controller in basso.
- Card selezionata: bordo 3 px fosforo, `translateY(-12px) scale(1.04)`, bagliore pulsante 1,6 s, linea "scanner" sulla copertina, "ENTRA →" con slide-in. Le altre a opacità .75 (FE-12).
- Focus sempre visibile; un solo elemento a fuoco; navigazione spaziale prevedibile (FE-05).
- Animazioni solo `transform`/`opacity`, 150–220 ms; ferme con un gioco in primo piano (FE-04).

## Pannello (`web/panel`)
- Sfondo `#0D2717`, intestazione nera con logo, "PANNELLO GESTIONE", schede POSTAZIONI / AGGIORNAMENTI / CATALOGO / CASSA / IMPOSTAZIONI, operatore e ora; striscia di pericolo da 8 px.
- Card postazione: barra di stato colorata, numero grande in monospazio, etichetta di stato, dettaglio, tempo e importo in giallo, azione principale + menu.
- Colori di stato: in gioco = fosforo; aperta in attesa = muted; pronta = accent; richiesta = giallo con anello pulsante; aggiornamento = arancio; spenta = slate. Sempre con etichetta testuale.
- Target touch ≥ 44 px; layout fluido che funziona anche da telefono (PN-15).

## Divieti
Colori fuori dai token, gradienti decorativi, emoji come icone (usa SVG a tratto), testo leggibile in `#0D5F2D`, loghi ufficiali di giochi e launcher incorporati nel codice (le immagini arrivano dal catalogo).
