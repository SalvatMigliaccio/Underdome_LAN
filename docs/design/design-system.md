# Design system Underdome

Fonte unica per frontend della postazione e pannello del gestore. I token sono in `tokens.css`: il pacchetto `web/design-system` li importa così come sono.
Mood: "terminale da bunker". Verde militare e nero, verde fosforo con leggero bagliore, strisce di pericolo giallo-nere, titoli in monospazio maiuscolo.

## Palette

| Token | Valore | Uso |
| --- | --- | --- |
| `--ud-green-phosphor` | #4ADE80 | Titoli, voce attiva, focus, stato "in gioco" |
| `--ud-green-accent` | #22C55E | Bordi card, barra superiore delle sezioni (6 px), pulsante primario |
| `--ud-green-dim` | #0D5F2D | Disattivato, bordi secondari, separatori |
| `--ud-green-military` | #224734 | Sfondo di Blocco/Home/Avvio con scanlines |
| `--ud-green-night` | #0D2717 | Sfondo del pannello e delle zone di contenuto |
| `--ud-black` | #000000 | Barre, card, overlay, tabelle |
| `--ud-black-raised` | #0F0F0F | Pulsanti e card non selezionate, campi input |
| `--ud-yellow` | #F4DD16 | Logo, tempo e importo, richieste di accesso |
| `--ud-hazard` | #E49B22 | Strisce, avvisi, aggiornamenti in corso, "Termina sessione" |
| `--ud-text` | #D1D5DB | Testo principale |
| `--ud-text-muted` | #A3B1C4 | Testo secondario, legende (≥ 4,5:1 anche su `--ud-green-military`) |
| `--ud-slate` | #475569 | Postazione spenta/offline, pulsanti secondari |

Stati postazione nel pannello: in gioco = phosphor, aperta in attesa = muted, pronta = accent, richiesta = yellow (con anello pulsante), aggiornamento = hazard, spenta = slate.

## Tipografia

- Titoli, numeri, etichette di menu, tempo e importo: `--ud-font-mono`, maiuscolo, letter-spacing 2–6 px. Prefisso `❯ ❯` sui titoli di sezione.
- Testo descrittivo e form: `--ud-font-sans`.
- Il nome esatto del font monospazio va confermato dal CSS del sito (punto aperto). Il logo è un'immagine (`assets/underdome-logo.png`, provvisorio a bassa risoluzione).

Scale:
- Postazione (1920×1080, letta da ~1 m): titolo 48 px, nome gioco 34 px, numero card 56 px, testo 20–24 px, minimo 18 px.
- Pannello (tablet): titolo 26 px, testo 15 px, etichette 13 px, target touch ≥ 44 px.

## Componenti

- **Barra superiore**: nera, 96 px sulla postazione; sotto, una striscia di pericolo da 16 px (`--ud-hazard-stripes`).
- **Card gioco**: nera, raggio 10 px, barra superiore da 6 px, copertina 16:9, numero `01…`, nome, launcher, descrizione. Selezionata: bordo 3 px phosphor, `translateY(-12px) scale(1.04)`, bagliore pulsante, "ENTRA →" con slide-in. Non selezionate: bordo dim, opacità .75.
- **Pulsante primario**: accent pieno con testo nero. Secondario: nero con bordo accent e testo phosphor. Distruttivo: bordo e testo hazard.
- **Legenda controller**: barra nera in basso, cerchio verde pieno per A, cerchio contornato per B, riquadri per LB/RB e SELECT+START.
- **Banner richiesta (pannello)**: nero con bordo yellow e anello pulsante, pulsanti Accetta/Rifiuta.
- **Barre di avanzamento**: indeterminata con "runner" verde luminoso (Avvio); determinata hazard con strisce animate (aggiornamenti).

## Movimento

- Transizioni 150–220 ms con `--ud-ease`. Bagliore pulsante 1,6 s. Niente animazioni mentre un gioco è in primo piano (FE-04).
- Linea "scanner" della card selezionata (mockup Main): sfondo `--ud-sweep` (trasparente → fosforo al 12% → trasparente), animata solo con `transform`.
- Barra di avvio indeterminata (mockup Avvio): runner fosforo con `--ud-glow-runner`, animato solo con `transform`. Il bagliore pulsante della card usa `--ud-glow-box` animando solo l'opacità (Q106).
- Passaggio tra schermate della postazione: dissolvenza in `--ud-dur-fast`, solo `opacity`.
- Rispettare `prefers-reduced-motion`.

## Accessibilità

- Contrasto testo ≥ 4.5:1 (il verde phosphor su nero e il testo chiaro su nero lo superano; non usare `--ud-green-dim` per testo leggibile).
- Elementi interattivi veri (`button`, `a`), focus sempre visibile anche con mouse/tastiera.
- Colore mai unico portatore di significato: gli stati hanno anche un'etichetta testuale.
