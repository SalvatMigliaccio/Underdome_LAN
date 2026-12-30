# 062 – `client-ui`: Home con catalogo, card animate, barra tempo/importo e menu sessione

## 1. Obiettivo

Realizzare la Home del mockup `docs/design/mockup/Main.dc.html`: barra superiore con postazione, sezioni LB/RB, tempo e importo; "❯ ❯ SELEZIONA IL TUO GIOCO" con card numerate e animazioni di selezione; riga "Launcher e app"; legenda del controller; avvio delle voci; menu sessione con "Chiama lo staff" e "Termina sessione" (Q100).

## 2. Requisiti

- Milestone: **M5**, caselle 1, 2, 3 e 4.
- **FE-02** (titolo, card numerate, "ENTRA →"), **FE-12** (card che si alza e si ingrandisce in ~220 ms, bordo verde con bagliore pulsante, "ENTRA →" che scorre, altre attenuate), **FE-05**, **FE-06**, **FE-09** (catalogo dalla fotografia dell'agente, che lo tiene in cache), **FE-10** (l'agente manda solo le voci installate), **FE-11** (immagini solo dal virtual host locale), **TR-07** (tempo e importo nella barra; prima del primo gioco "Il tempo parte con il primo gioco"), **TR-05** (pausa visibile), **AG-07** (avvio per id), **PN-05** (chiamata dello staff), **FE-04**, **NF-10**.

## 3. Lato

**Postazione** (frontend): `web/client-ui/src/screens/home/` (`HomeScreen.tsx`, `TopBar.tsx`, `GameCard.tsx`, `AppTile.tsx`, `SessionMenu.tsx`, `catalogSections.ts`, `mediaUrl.ts`, CSS e test), `i18n/it.ts`, stato dell'avvio in `src/app/launchState.ts`.

## 4. Implementatore

**`frontend-engineer`**. Dopo **060**. Il **063** usa lo stato dell'avvio definito qui.

## 5. Progettazione

### 5.1 Sezioni dal catalogo – `catalogSections.ts` (funzione pura)

- Raggruppa `snapshot.catalog` per `row`, mantenendo l'ordine ricevuto (l'agente ordina già per riga e `sortOrder`, piano 039).
- Righe note: `games` → sezione "GIOCHI" (griglia di card), `apps` → "LAUNCHER E APP" (riquadri). Altre righe (testo libero dal pannello) → sezioni a riquadri dopo `apps`, con il nome della riga in maiuscolo come titolo.
- Numerazione `01`, `02`… per posizione dentro la sezione GIOCHI.
- Sezioni vuote non si mostrano; catalogo tutto vuoto → riquadro "Nessun gioco disponibile su questa postazione: rivolgiti al banco".

### 5.2 Barra superiore – `TopBar.tsx` (96 px nera + striscia di pericolo 16 px)

- Sinistra: logo alto 64 px, "POSTAZIONE NN" (30 px, fosforo).
- Centro: "LB" · titoli delle sezioni · "RB"; la sezione che contiene il focus è sottolineata (4 px accent) e in fosforo. Clic su un titolo = vai a quella sezione.
- Destra (TR-07), dai valori del tick, mai calcolati:
  - **Tempo partito**: "TEMPO" / `formatElapsed(tick.effectiveSeconds)`; "IMPORTO · {formatRate(snapshot.rateCentsPerHour)}" / `formatCents(tick.estimatedAmountCents)` in giallo.
  - **Prima del primo gioco** (`timeStarted = false`): al posto del tempo "IL TEMPO PARTE CON IL PRIMO GIOCO" in giallo; importo secondo **Q104**.
  - `isPaused` → etichetta "IN PAUSA" accanto al tempo (TR-05). `isEstimate` → piccola etichetta "stima". `serverOnline = false` → icona `IconWifiOff` con testo "offline".

### 5.3 Card gioco – `GameCard.tsx` (griglia di 4 colonne, spazio 32 px, margini 52/96 px come il mockup)

- `button` nero, raggio 10 px, barra superiore 6 px (`--ud-green-dim`, accent se a fuoco), copertina 16:9 con margine 20 px, numero (56 px mono; `--ud-green-dim` decorativo, fosforo a fuoco), launcher (18 px muted, testo da `i18n.launchers`: Steam → "STEAM", Epic → "EPIC GAMES", Riot → "RIOT CLIENT", BattleNet → "BATTLE.NET", None → nessun testo), nome (34 px mono), descrizione (20 px, al massimo 2 righe con ellissi), "ENTRA →" solo a fuoco.
- **FE-12, a fuoco**: bordo 3 px fosforo; `transform: translateY(-12px) scale(1.04)` in `--ud-dur` con `--ud-ease`; bagliore pulsante 1,6 s su pseudo-elemento con `--ud-glow-box` animando solo `opacity`; linea "scanner" sulla copertina (`--ud-sweep`, `translateY` in 2,4 s; con Q106 = B non c'è); "ENTRA →" con scorrimento da sinistra (`translateX(-16px)` → 0 e opacità, 250 ms). Le altre card della sezione: opacità 0,75 (solo quando il focus è nella sezione GIOCHI).
- Animazioni ferme con `ud-paused` e `prefers-reduced-motion` (resta il bordo, niente movimento).
- **Copertina** – `mediaUrl.ts`: `mediaUrl(base, fileName)` restituisce un indirizzo solo se `base` è un `https://` con la stessa origine di `VITE_MEDIA_ORIGIN` e `fileName` corrisponde a `^[0-9a-f]{64}\.(png|jpg|webp)$`; altrimenti `null`. Senza indirizzo, o su `onError`, segnaposto nero con il nome del gioco in mono muted. Nessun'altra origine possibile (FE-11; la CSP del 043 lo impone anche).

### 5.4 Riquadri launcher e app – `AppTile.tsx`

260 × 96 px, bordo 2 px `--ud-green-dim`, icona 32 px: logo della voce (`logoFileName` con `mediaUrl`) oppure icona SVG a tratto (monitor, come il mockup) in `src/ui/icons.tsx`; nome 24 px mono. A fuoco: bordo fosforo, `translateY(-4px)`, sfondo `--ud-green-night`.

### 5.5 Avvio

- A su una card o un riquadro → `launchItem(id)`; elemento occupato fino alla risposta.
- Esito `Accepted`:
  - voce `Game` → `launchState.start(item)`: il 060 mostra la schermata Avvio (063) al posto della Home;
  - voce `Launcher`/`App` → `Notice` "Apertura di {nome}…"; nessun cambio di schermata.
- Esito negativo → `Notice` con `errorText(code)`.
- Con **Q99 = B** A apre prima la schermata Dettaglio (piano a parte); con Q99 = A va diretto.

### 5.6 Menu sessione – `SessionMenu.tsx` (Q100)

- Si apre con **Start** sul controller, con `Escape` dalla Home (nessun "indietro" a quel livello) e col clic sulla voce "MENU" della legenda. Ambito modale del 059.
- Aspetto del mockup Overlay (riquadro 760 px nero, barra 6 px, "❯ ❯ MENU SESSIONE", tre riquadri POSTAZIONE / TEMPO / IMPORTO dagli stessi valori della barra), senza lo sfondo del gioco: in M5 si apre solo sopra la Home, nella shell già in primo piano.
- Voci M5: "Torna alla home" (chiude il menu), "Chiama lo staff" (→ `callStaff`; esito positivo → `Notice` "Lo staff è stato avvisato"), "Termina sessione" (hazard → `ConfirmDialog` "Terminare la sessione? Il conto si paga al banco." → `endSession`). Le altre voci del mockup ("Passa a Discord", "Chiudi gioco", "Torna al gioco") sono M8.
- Barra in basso del menu: "A Conferma · B Chiudi".

### 5.7 Legenda – `ControllerLegend`

"A Gioca", "B Indietro", "LB RB Cambia sezione", "START Menu sessione" (cliccabile: apre il menu); a destra "Chiama lo staff dal menu sessione".

## 6. Criteri di accettazione

1. Le voci della fotografia sono divise in GIOCHI (card numerate 01…), LAUNCHER E APP e righe aggiuntive, nell'ordine ricevuto; catalogo vuoto → messaggio. [FE-02, FE-09]
2. All'ingresso il focus è sulla prima card; LB/RB passano tra le sezioni; la sezione del focus è evidenziata nella barra. [FE-05]
3. La card a fuoco ha bordo fosforo, `translateY(-12px) scale(1.04)`, bagliore pulsante, "ENTRA →" visibile; le altre della sezione hanno opacità 0,75; transizione ≤ 250 ms. [FE-12, FE-04]
4. In pausa o con movimento ridotto nessuna animazione è attiva. [FE-04]
5. Copertine e loghi si caricano solo da `mediaBaseUrl` con nomi validi; nomi o basi non validi e immagini mancanti mostrano il segnaposto. [FE-11]
6. Tempo partito: tempo e importo formattati dal tick; prima del primo gioco "IL TEMPO PARTE CON IL PRIMO GIOCO"; pausa, stima e offline visibili. [TR-07, TR-05]
7. A su un gioco invia `launchItem` con il solo id e apre lo stato di avvio; su un launcher mostra "Apertura di…"; errori tradotti. [AG-07, NF-10]
8. Il menu sessione si apre con Start, Esc e clic; "Chiama lo staff" invia `callStaff`; "Termina sessione" chiede conferma (focus su Annulla) e solo dopo invia `endSession`. [PN-05, FE-05]
9. Catalogo cambiato (`catalogChanged`) mentre la Home è aperta: la griglia si aggiorna e il focus resta sulla stessa voce se c'è ancora. [FE-09]
10. Solo token; testi in `i18n`; mouse e tastiera funzionano come il controller. [FE-01, NF-10, FE-06]

## 7. Casi di test

| Criterio | Tipo | Input | Atteso |
| --- | --- | --- | --- |
| 1 | Vitest `catalogSections.test.ts` | 4 giochi `games`, 5 voci `apps`, 1 voce `simulatori` | 3 sezioni in quest'ordine; giochi "01"…"04". `describe('FE-02 …')` |
| 1 | Vitest + Testing Library | catalogo vuoto | messaggio "Nessun gioco disponibile…" |
| 2 | Vitest + Testing Library | ingresso; `PageDown`; `PageUp` | focus su "01"; poi primo riquadro app, barra con "LAUNCHER E APP" attiva; poi di nuovo "01" |
| 3 | Vitest + Testing Library | focus sulla card 2 | card 2 con `data-focused` e classe di selezione, "ENTRA →" presente; card 1, 3, 4 con classe attenuata. `describe('FE-12 …')` |
| 3 | Vitest (lettura del CSS compilato) | regole della card | `transition` su `transform`/`opacity` con `var(--ud-dur)`; nessuna animazione di `box-shadow` |
| 4 | Vitest | `ud-paused` sulla radice; `matchMedia('(prefers-reduced-motion: reduce)')` | regole CSS che fermano animazioni presenti; nessuna linea "scanner" montata con movimento ridotto |
| 5 | Vitest `mediaUrl.test.ts` | base giusta + `<64 hex>.png`; `../x.png`; `https://evil.example/`; `http://media…`; `<64 hex>.svg` | indirizzo; `null` negli altri quattro casi. `describe('FE-11 …')` |
| 5 | Vitest + Testing Library | `img` con evento `error` | segnaposto con il nome |
| 6 | Vitest | tick `timeStarted: true`, 4320 s, 360 c (caso 7 di `billing-rules`) | "1 h 12 min", "3,60 €". `describe('TR-07 …')` |
| 6 | Vitest | tick 6000 s, 667 c, tariffa 400 (caso 5) | "1 h 40 min", "6,67 €", "IMPORTO · 4,00 €/h" |
| 6 | Vitest | tick `timeStarted: false` | "IL TEMPO PARTE CON IL PRIMO GIOCO"; importo secondo Q104 |
| 6 | Vitest | `isPaused`, `isEstimate`, `serverOnline: false` | "IN PAUSA", "stima", "offline" |
| 7 | Vitest (ponte finto) | A su un gioco; A su Discord (`App`); risposta `Rejected/not-installed` | `launchItem` con solo `catalogItemId`; stato di avvio aperto; "Apertura di Discord…"; "Gioco non installato su questa postazione". `describe('AG-07 …')` |
| 8 | Vitest | Start (gamepad finto); `Escape`; voce "Termina sessione" → `confirm` subito | menu aperto; conferma con focus su "Annulla"; nessun `endSession` finché non si sceglie "Conferma"; poi `endSession` inviato una volta. `describe('PN-05 …')` |
| 9 | Vitest | focus su "03", `catalogChanged` con nuova fotografia (voce "01" rimossa) | focus ancora sulla stessa voce (ora "02") |
| 10 | Lint + test `no-literal-colors` | `src/screens/home` | nessun colore letterale |

### Collaudo sul PC pilota (guida `docs/guides/pilot-m5-client-ui.md`)

1. Catalogo reale con copertine caricate dal pannello (anche da URL, piano 049): immagini visibili, nessuna richiesta verso internet (strumenti di rete del router o `netstat` della shell).
2. Animazioni fluide a 60 fps sul PC meno potente della sala (FE-04): ispezione a occhio e contatore FPS di sviluppo, se disponibile.
3. Gioco avviato dalla card, tempo partito; ritorno alla shell: barra con tempo e importo uguali al pannello (tolleranza 1 s).
4. Menu sessione: "Chiama lo staff" → avviso sul tablet; "Termina sessione" → conto sul pannello.

## 8. Vincoli e rischi

- **Importi**: solo `formatCents` sui centesimi ricevuti; vietato ricavare l'importo dalla tariffa nel frontend (regola 4).
- **FE-11**: immagini solo dal virtual host; CSP `img-src 'self' <origine media>` del 043.
- **Prestazioni**: bagliore e linea "scanner" solo sulla card a fuoco; animazioni solo `transform`/`opacity`.
- **Molti giochi**: oltre 8 giochi la griglia scorre in verticale (`scrollIntoView` del 059); da guardare sul pilota con un catalogo lungo.
- Il menu in M5 non è l'overlay di FE-08: niente lettura del controller col gioco in primo piano, niente finestre sopra i giochi (AG-11).

## 9. Fuori ambito

- Schermata Avvio (063); overlay sopra il gioco e voci "Passa a Discord", "Chiudi gioco", "Torna al gioco" (M8); schermata Dettaglio se Q99 = B (piano a parte).

## 10. Stato

`testato` (2026-12-29, `qa-engineer`, ricontrollo del rilavoro dopo QA M5). Righe riservate `games`/`apps` senza distinguere maiuscole e spazi ai bordi: test in `catalogSections.test.ts` verdi; nessun altro confronto sul nome della riga fuori da `catalogSections.ts` (`HomeScreen` e `LaunchScreen` usano `key`/`kind`). `./scripts/ci.ps1` verde: build Release 0 avvisi; xUnit 2 755 (2 754 passati, 0 falliti, 1 saltato `PublishedStation_HasOnlyAllowedNativeBinaries_AndNoDrivers`); Vitest 662 (design-system 101, client-ui 316, panel 245); Pester 259; PSScriptAnalyzer pulito.

`testato` (2026-12-29, `qa-engineer`). Criteri 1–10 verificati; la navigazione in diagonale segnalata nelle note è corretta dal piano 068. Test QA: importo della barra e del menu sessione mostrato così come arriva (TR-02). Collaudo: sezione 062 della guida.

`implementato` (2026-12-29, `frontend-engineer`). Approvato il 2026-12-29; risposte dell'utente a Q97–Q106: tutte le opzioni consigliate (A), approvate in blocco.

### Note di implementazione per criterio

File in `web/client-ui/src/`: `screens/home/` (`HomeScreen.tsx`, `TopBar.tsx`, `GameCard.tsx`, `AppTile.tsx`, `SessionMenu.tsx`, `catalogSections.ts`, `mediaUrl.ts`, `HomeScreen.css`, `GameCard.css`, `SessionMenu.css`, test `HomeScreen.test.tsx`, `catalogSections.test.ts`, `mediaUrl.test.ts`), `app/launchState.ts` (+ test), `ui/icons.tsx` (`IconMonitor`), `ui/usePrefersReducedMotion.ts`, `i18n/it.ts` (`home`, `sessionMenu`, `launchers`; `not-installed` → "Gioco non installato su questa postazione: rivolgiti al banco", come nel caso di test 7). Collegamento con il 060: `app/StationApp.tsx` (riga `home` → `HomeScreen`, `useLaunchState`), `app/screenFor.ts` (il secondo parametro ora è "stato dell'avvio aperto": tolta `isLaunchInProgress` del 060 e il suo test, sostituita da `launchState`), `ui/ControllerLegend.tsx` (voce cliccabile, par. 5.7). Supporto ai test: `test/stationHarness.tsx`.

1. `catalogSections.ts`: `games`, poi `apps`, poi le altre righe nell'ordine in cui compaiono; numeri `01…`; catalogo vuoto → `it.home.emptyCatalog`. Test: `catalogSections.test.ts`, `HomeScreen.test.tsx` ("FE-02 / FE-09").
2. Focus iniziale sulla prima voce della prima sezione; LB/RB del 059; sezione attiva nella barra (`aria-current`) aggiornata dalla card o dal riquadro a fuoco; clic sul titolo → focus sulla prima voce della sezione. Test: "FE-05 focus e sezioni".
3. `GameCard.tsx`/`GameCard.css`: classe `game-card--selected` (bordo fosforo, `translateY(-12px) scale(1.04)`, transizione `transform`/`opacity` in `--ud-dur`), bagliore 1,6 s su `::after` con `--ud-glow-box` animando l'opacità, linea "scanner" con `--ud-sweep` (2,4 s), "ENTRA →" in 250 ms; `game-card--dimmed` (opacità 0,75) solo con il focus nella sezione GIOCHI. Test: "FE-12" (classi e lettura del CSS).
4. Pausa: regola `ud-paused` del 059. Movimento ridotto: `@media (prefers-reduced-motion)` ferma animazioni e movimento; la linea "scanner" non viene montata (`usePrefersReducedMotion`). Test: "movimento ridotto…", lettura del CSS.
5. `mediaUrl.ts` (stessa origine di `VITE_MEDIA_ORIGIN`, `https`, nome `^[0-9a-f]{64}\.(png|jpg|webp)$`); `Cover` e `AppTile` passano al segnaposto senza indirizzo o su `error`. Test: `mediaUrl.test.ts`, "FE-11 copertine".
6. `TopBar.tsx`: tempo e importo solo con `formatElapsed`/`formatCents`/`formatRate` sui valori ricevuti; prima del primo gioco "IL TEMPO PARTE CON IL PRIMO GIOCO" e "MINIMO {importo}" (Q104); "IN PAUSA", "stima", `IconWifiOff` + "offline". Test: "TR-07 / TR-05" (casi 5 e 7 di `billing-rules`).
7. `HomeScreen.tsx`: `launchItem(id)` con una sola richiesta alla volta (guardia `useRef` + `aria-busy`); `Game` accettato → `launchState.start` (la riga `launch` del 060; la schermata Avvio è del 063); `Launcher`/`App` → avviso "Apertura di {nome}…"; esiti negativi → `errorText`. Test: "AG-07".
8. `SessionMenu.tsx`: ambito modale del 059, aperto da `useNavAction('menu')` (Start; Esc grazie al ripiego `back` → `menu` del 059) e dal clic sulla legenda; voci "Torna alla home", "Chiama lo staff", "Termina sessione" → `ConfirmDialog` (focus su Annulla; Annulla torna al menu sulla stessa voce; Conferma → una sola `endSession`). Test: "PN-05" (Start da gamepad finto, clic, B, `callStaff`, conferma).
9. Le voci sono registrate con il loro id del catalogo: dopo `catalogChanged` la riparazione del focus del 059 ritrova lo stesso id. Test: "FE-09 catalogo cambiato…".
10. Solo `var(--ud-*)` (test `no-literal-colors` verde); testi in `i18n/it.ts` (anche "LB"/"RB" della barra); mouse (passaggio = focus, clic = conferma) e tastiera come il controller.

Scostamenti e note:
- "Chiama lo staff" chiude il menu dopo la risposta, così l'avviso ("Lo staff è stato avvisato" o l'errore) resta visibile sopra la Home: il piano non dice se il menu resta aperto.
- Nel menu, con il tempo non ancora partito, il riquadro TEMPO mostra "Non partito" e IMPORTO "MINIMO x,xx €" (gli stessi valori della barra, in forma breve).
- Finché il 063 non c'è, dopo un avvio accettato la riga `launch` mostra il segnaposto con il nome dello stato fino all'uscita da `SessionOpen`/`InGame`: chiusure dello stato dell'avvio e "Torna alla home" (Q101) sono nel 063.
- Nei componenti la prop si chiama `initialFocus` (regola `jsx-a11y/no-autofocus`).
- **Navigazione in diagonale (dal 059), verificata con la geometria della Home** (`findNext` con le misure del par. 5.3: card 408 × ~440 px, 4 colonne, spazio 32 px; riquadri 260 × 96 px con spazio 24 px; 6 giochi e 5 app): "sinistra" dalla prima card di ogni riga (01 e 05) va al primo riquadro delle app; "destra" dall'ultima card di una riga incompleta (06) va al riquadro sotto (app 3); "destra" dall'ultimo riquadro (app 5) risale alla card 04; "giù" dalle card 03 e 04 (riga sotto incompleta) salta la riga 2 e va ai riquadri 4 e 5; "su" dai riquadri 4 e 5 va alla card 03 della **prima** riga, saltando la riga 2. Il piano 062 non prevede modifiche a `findNext` (regola del 059: centro nel semipiano, punteggio con peso 2), quindi non l'ho cambiata: serve una decisione (per esempio: per sinistra/destra solo candidati che si sovrappongono in verticale all'elemento corrente; per su/giù preferire la riga più vicina).
- Collaudo sul PC pilota: sezione "Piano 062" in `docs/guides/pilot-m5-client-ui.md`.

## 11. Domande decise

| # | Domanda | Proposta consigliata | Alternative |
| --- | --- | --- | --- |
| Q99 | **Schermata "Dettaglio gioco".** È nella tabella delle schermate della specifica, ma non nell'elenco di M5 né nel canvas; nel mockup Main "A Gioca" porta direttamente all'Avvio. Il catalogo non ha un campo "il primo avvio chiede l'accesso". | **(A) Niente Dettaglio in M5**: A sulla card avvia il gioco; la nota sull'accesso all'account è già nella schermata Avvio. Il Dettaglio si valuta in M8. | **(B) Dettaglio in M5** (piano in più, derivato dal design system): copertina grande, launcher, "Gioca", nota generica sull'accesso. **(C)** Dettaglio con un campo nuovo nel catalogo "richiede accesso all'account" (server, pannello, agente: tre piani in più). |
| Q100 | **Come termina la sessione e chiama lo staff il cliente in M5?** L'overlay con Select+Start sopra il gioco è M8, ma senza un menu il cliente non ha modo di farlo dalla postazione. | **(A) Menu sessione dentro la Home** (stesso aspetto del mockup Overlay), aperto con **Start**, Esc o clic su "MENU": "Torna alla home", "Chiama lo staff", "Termina sessione" con conferma. In M8 lo stesso menu si aprirà sopra il gioco con la combinazione configurata. | **(B) Due pulsanti fissi** nella barra superiore ("Chiama lo staff", "Termina sessione"), senza menu. **(C) Menu aperto con Select+Start tenuti 1 s** già in M5, combinazione fissa nel codice finché M8 non la legge dalla configurazione. |
| Q104 | **Importo nella barra prima del primo gioco.** L'agente manda già l'importo minimo (es. 1,50 €), che si paga anche senza giocare (TR-02). | **(A) Mostrarlo come "MINIMO 1,50 €"** accanto a "Il tempo parte con il primo gioco": chiaro e vero. | **(B) Nascondere l'importo** finché il tempo non parte (si vede solo il messaggio). **(C) Mostrarlo come importo normale** ("IMPORTO 1,50 €"), come dopo. |

## Rilavoro dopo QA M5

2026-12-29, `frontend-engineer`.

- `web/client-ui/src/screens/home/catalogSections.ts`: le righe riservate `games` e `apps` si riconoscono senza distinguere maiuscole/minuscole e ignorando gli spazi ai bordi (`"Games"`, `" APPS "`), così una riga scritta dal pannello con la maiuscola non diventa una sezione di riquadri. Le altre righe restano raggruppate per nome esatto, come prima.
- Test in `catalogSections.test.ts`, `describe('FE-02 / FE-09 righe riservate senza distinguere maiuscole e spazi')`.
- Token `--ud-text-muted` schiarito a `#a3b1c4` (vedi nota nel piano 064): vale anche per le etichette della Home.

**Stato finale: `chiuso` (2026-12-29).** M5 chiusa: QA "verificato" (anche sul rilavoro dopo la revisione), revisione di sicurezza approvata. Collaudo sul PC pilota: `docs/guides/pilot-m5-client-ui.md`.
