# 064 – `client-ui`: schermate "Fine sessione" (conto e pulizia) e "Manutenzione"

## 1. Obiettivo

Realizzare le due schermate che non hanno un mockup nel canvas, derivate dal design system e dalla composizione dei mockup Blocco e Avvio (Q97): **Fine sessione** (tempo totale, importo del server, "Paga al banco", poi "Pulizia in corso") e **Manutenzione** ("Postazione in aggiornamento" con avanzamento indeterminato, Q98).

## 2. Requisiti

- Milestone: **M5**, caselle 1 e 4.
- Tabella delle schermate (Fine sessione, Manutenzione), **TR-07**, **TR-02** (importo del server, nessun calcolo), **PN-06** (stesso conto del pannello), **D-19** (la pulizia parte alla chiusura del conto), **SC-06** (il cliente sa che i suoi account vengono scollegati), **MN-01** (in manutenzione "Postazione in aggiornamento", niente clienti), **FE-04**, **FE-01**, **NF-10**.

## 3. Lato

**Postazione** (frontend): `web/client-ui/src/screens/SessionEndScreen.tsx`, `src/screens/MaintenanceScreen.tsx` (CSS e test), `i18n/it.ts`; collegamento in `screenFor` (060).

## 4. Implementatore

**`frontend-engineer`**. Dopo **058** (tick finale, Q105 = A) e **060**. Indipendente da 061–063.

## 5. Progettazione

### 5.1 Fine sessione – stato `Closing`

Composizione come Blocco (strisce di pericolo 24 px sopra e sotto, sfondo militare con scanlines), al centro:
- `UnderdomeLogo` 360 px e "POSTAZIONE NN" (30 px fosforo).
- Titolo "❯ ❯ SESSIONE TERMINATA" (48 px fosforo con bagliore).
- Due riquadri neri affiancati (raggio 10 px, barra superiore 6 px accent, 420 px ciascuno): "TEMPO TOTALE" (18 px muted) / `formatElapsed(tick.effectiveSeconds)` (56 px testo); "IMPORTO" / `formatCents(tick.estimatedAmountCents)` (72 px giallo).
- Riga sotto (22 px muted): "Tariffa {formatRate(snapshot.rateCentsPerHour)} · minimo {snapshot.minimumMinutes} minuti".
- Riquadro "PAGA AL BANCO" (bordo 3 px hazard, 44 px mono hazard, spaziatura 4 px).
- Se `tick.isFinal` è falso: "Importo indicativo: il conto definitivo è al banco." (22 px muted). Se manca il tick (`Q105 ≠ A` o nessun dato): niente riquadri, solo titolo e "PAGA AL BANCO" con "Il conto è al banco.".
- Barra in basso (64 px nera): "Grazie per aver giocato all'Underdome".
- Nessun elemento interattivo; il controller non fa nulla (nessun suono).

### 5.2 Fine sessione – stato `Cleaning`

Stessa cornice; titolo "❯ ❯ PULIZIA IN CORSO"; barra indeterminata con runner (come Avvio); testo (24 px): "Stiamo scollegando i tuoi account e ripulendo la postazione. Non spegnere il PC."; sotto "Grazie e a presto!". Nessun importo (il conto è chiuso al banco, D-19).

### 5.3 Manutenzione – stato `Maintenance`

Cornice della `StatusScreen` (060) in variante hazard: logo 640 px, "POSTAZIONE NN", titolo "POSTAZIONE IN AGGIORNAMENTO" (MN-01, 44 px hazard), barra indeterminata **hazard a strisce animate** (`--ud-hazard-stripes`, scorrimento con `translateX`, nessuna percentuale), testo "Non è possibile usare la postazione durante l'aggiornamento. Rivolgiti al banco.". Nessun elemento interattivo. La percentuale per gioco (MN-11) arriverà con la manutenzione in M8.

### 5.4 Allineamento col canvas

Con Q97 = A, a lavoro fatto la sessione principale chiede all'utente se riportare le due schermate nel canvas "Mockup UI postazioni – Underdome" (fuori da questo piano). Con Q97 = B il piano aspetta i mockup e il paragrafo 5 si aggiorna con le misure del canvas prima dell'approvazione.

## 6. Criteri di accettazione

1. In `Closing` con tick finale si vedono "SESSIONE TERMINATA", tempo totale e importo del server, tariffa e minimo dalla fotografia, "PAGA AL BANCO". [TR-07, TR-02, PN-06]
2. Con tick non finale compare "Importo indicativo…"; senza tick compaiono solo titolo e "PAGA AL BANCO". [TR-07]
3. In `Cleaning` si vede "PULIZIA IN CORSO" con il testo sugli account, senza importi. [D-19, SC-06]
4. In `Maintenance` si vede "POSTAZIONE IN AGGIORNAMENTO" con la barra a strisce, senza elementi interattivi. [MN-01]
5. Nessuna delle tre schermate reagisce al controller; animazioni ferme in pausa e con movimento ridotto. [FE-04, FE-05]
6. Solo token; testi in `i18n`. [FE-01, NF-10]

## 7. Casi di test

Per il conto valgono i valori dei casi obbligatori di `billing-rules` (calcolati dal server, qui solo mostrati):

| Criterio | Tipo | Input | Atteso |
| --- | --- | --- | --- |
| 1 | Vitest + Testing Library | `Closing`, tick finale 1200 s / 150 c, tariffa 300, minimo 30 (caso 1) | "20 min", "1,50 €", "Tariffa 3,00 €/h · minimo 30 minuti", "PAGA AL BANCO". `describe('TR-07 …')` |
| 1 | Vitest | tick finale 1200 s / 200 c, tariffa 400 (caso 2) | "20 min", "2,00 €", "4,00 €/h" |
| 1 | Vitest | tick finale 6000 s / 500 c (caso 4); 6000 s / 667 c con 400 (caso 5) | "1 h 40 min", "5,00 €"; "6,67 €" |
| 1 | Vitest | tick finale `timeStarted: false`, 0 s / 150 c (caso 9) | "0 min", "1,50 €" |
| 1 | Vitest | tick finale 2430 s / 203 c (caso 19) | "40 min", "2,03 €" (nessun arrotondamento nel frontend) |
| 2 | Vitest | tick `isFinal: false`; nessun tick | "Importo indicativo…"; solo titolo e "PAGA AL BANCO" |
| 3 | Vitest | `stateChanged Cleaning` | "PULIZIA IN CORSO", testo sugli account, nessun "€" nel DOM |
| 4 | Vitest | fotografia `Maintenance` | "POSTAZIONE IN AGGIORNAMENTO"; nessun `button` |
| 5 | Vitest (gamepad finto) | A, B, Start sulle tre schermate | nessun messaggio inviato, nessun suono |
| 6 | Lint + test `no-literal-colors` | file delle due schermate | nessun colore letterale |

### Collaudo sul PC pilota (guida `docs/guides/pilot-m5-client-ui.md`)

1. Sessione con gioco di circa 20 minuti terminata dal menu sessione: la schermata mostra lo stesso tempo e lo stesso importo del conto aperto sul pannello (PN-06).
2. Chiusura del conto ("Pagato" o "Da pagare dopo"): "PULIZIA IN CORSO", poi schermata di blocco (CV-02).
3. "Manutenzione" dal pannello su una postazione Pronta: "POSTAZIONE IN AGGIORNAMENTO"; uscita dalla manutenzione → pulizia → blocco.

## 8. Vincoli e rischi

- **Importo**: solo quello del tick; i valori definitivi arrivano dal server tramite l'agente (058). Nessuna moltiplicazione o arrotondamento nel frontend (regola 4).
- Il tick finale arriva solo se il server è raggiungibile alla chiusura; altrimenti la schermata lo dice ("indicativo").
- Nessun mockup nel canvas: rischio di divergenza visiva, attenuato da Q97.

## 9. Fuori ambito

- Avanzamento per gioco della manutenzione (MN-08..11, M8). Ricevuta o QR del conto.

## 10. Stato

`testato` (2026-12-29, `qa-engineer`, ricontrollo del rilavoro dopo QA M5). `--ud-text-muted` = `#a3b1c4`, identico in `docs/design/tokens.css` e `web/design-system/src/tokens.css`; contrasto ricalcolato in modo indipendente: 4,78:1 su verde militare, 7,31:1 su verde notte, 9,64:1 su nero, 8,80:1 su nero rialzato (prima 4,06 / 6,21 / 8,19 / 7,48); `contrast.test.ts` verde. Le copie `docs/design/mockup/*.dc.html` non contengono più `#94a3b8` (resta da allineare il canvas, fuori dal repository). `./scripts/ci.ps1` verde: build Release 0 avvisi; xUnit 2 755 (2 754 passati, 0 falliti, 1 saltato `PublishedStation_HasOnlyAllowedNativeBinaries_AndNoDrivers`); Vitest 662 (design-system 101, client-ui 316, panel 245); Pester 259; PSScriptAnalyzer pulito.

`testato` (2026-12-29, `qa-engineer`). Criteri 1–6 verificati; il criterio 5 ("nessun suono") è completato dal QA con la spia su Web Audio in `src/qa/m5Verification.test.tsx`. Da portare all'utente lo scostamento (b) sul contrasto di `--ud-text-muted` su sfondo militare (design system). Collaudo: sezione 064 della guida.

`approvato` (2026-12-29). Risposte dell'utente a Q97–Q106: tutte le opzioni consigliate (A), approvate in blocco.

`implementato` (2026-12-29, `frontend-engineer`). In `web/`: `npm test` (client-ui 295, design-system 90, panel 245), `npm run build`, `npx eslint .`, `npx prettier --check .` puliti.

Note per criterio:

1. `web/client-ui/src/screens/SessionEndScreen.tsx` e `.css`, fase `closing`. Collegata in `src/app/StationApp.tsx` per `kind === 'sessionEnd'`, che `screenFor` già restituiva per `Closing`/`Cleaning`. Tempo e importo passano solo da `formatElapsed`/`formatCents` del tick, senza calcoli; tariffa e minimo vengono dalla fotografia. Test in `src/screens/SessionEndScreen.test.tsx`, `describe('TR-07 / TR-02 / PN-06 …')`: casi 1, 2, 4, 5, 9, 19 e la fixture d'oro `variants/sessionTick-final.json` ricevuta dopo un tick non finale.
2. Con `isFinal` falso compare "Importo indicativo…" con la stima ferma. Senza tick restano solo titolo, "PAGA AL BANCO" e "Il conto è al banco.". Test `describe('TR-07 conto non ancora definitivo o assente')`.
3. Fase `cleaning` con barra indeterminata, testo sugli account e nessun importo. Test `describe('D-19 / SC-06 pulizia')`, con il controllo che nel DOM non ci sia "€".
4. `src/screens/MaintenanceScreen.tsx` usa `StatusScreen` con la nuova variante `hazard` (titolo 44 px arancione, barra a strisce). Barra: `src/ui/HazardBar.tsx` e `.ud-hazard-bar` in `src/ui/ui.css`, scorrimento solo con `translateX`, nessuna percentuale. Test `describe('MN-01 manutenzione')`.
5. Nessun elemento navigabile né gestore di indietro o menu: il controller non fa nulla. Test con gamepad finto (A, B, Start) sulle tre schermate: nessun messaggio inviato, DOM invariato. Il harness non espone la spia dei suoni: senza elementi navigabili né gestori il controller non suona comunque. La pausa usa la regola globale `ud-paused`. Con movimento ridotto le strisce sono ferme (`ui.css`) e il runner era già gestito. Test `describe('FE-04 / FE-01 animazioni')`.
6. Testi in `it.sessionEnd` e `it.maintenance`, solo token. Il test `no-literal-colors` del design-system copre già client-ui.

Scostamenti:
- (a) `src/app/StationApp.test.tsx` (060) controllava il titolo segnaposto di `Cleaning` (`it.stationStates.Cleaning`). Ora controlla `it.sessionEnd.cleaningTitle`, perché questo piano sostituisce il segnaposto.
- (b) Testo secondario sullo sfondo militare: uso `--ud-text` e non `--ud-text-muted`. Muted su `--ud-green-military` dà circa 4,1:1, sotto il 4,5:1 richiesto. Muted resta solo su nero (etichette dei riquadri, barra in basso). Lo stesso problema riguarda le note della schermata Avvio (063, come il mockup) e il design system: da segnalare.
- (c) I test delle due schermate stanno in un solo file, `SessionEndScreen.test.tsx`, montato con il harness della postazione.
- (d) `StatusScreen` ha una nuova prop facoltativa `variant`, che vale `'default'` se non indicata.

Guida: `docs/guides/pilot-m5-client-ui.md`, sezione "Piano 064".

## 11. Domande decise

| # | Domanda | Proposta consigliata | Alternative |
| --- | --- | --- | --- |
| Q97 | **"Fine sessione" e "Manutenzione" non hanno un mockup nel canvas.** | **(A) Derivarle dal design system** con la composizione di Blocco e Avvio, come descritto in questo piano; a lavoro finito si possono riportare nel canvas per tenerlo allineato. | **(B) Progettarle prima nel canvas** (lo fa l'utente con Claude Design), poi aggiornare questo piano con le misure: più fedeltà, ma il piano resta fermo finché i mockup non ci sono. |
| Q98 | **"Avanzamento" della manutenzione.** La tabella delle schermate chiede "Postazione in aggiornamento e avanzamento", ma i dati sull'avanzamento degli aggiornamenti arrivano solo con la manutenzione (MN-11, Fase 2). | **(A) In M5 barra indeterminata** a strisce, senza percentuale; la percentuale per gioco arriva in M8. | **(B) Nessuna barra**, solo il messaggio. **(C) Anticipare in M5 un messaggio di avanzamento** dall'agente (contratti, agente e server: fuori dalla milestone, sconsigliato). |

**Decisione dell'utente (2026-12-29), contrasto:** `--ud-text-muted` sul verde militare (`--ud-green-military`) arriva a circa 4,1:1. Si schiarisce il token nel design system (`docs/design/tokens.css` e la copia in `web/design-system/src/tokens.css`) fino ad almeno 4,5:1 anche sul verde militare, con un test automatico che misura il contrasto. La modifica la fa `frontend-engineer` dopo il QA di M5; poi va aggiornato il canvas.

## Rilavoro dopo QA M5

2026-12-29, `frontend-engineer`, dalla decisione dell'utente sul contrasto (par. 11).

- `--ud-text-muted` passa da `#94a3b8` a `#a3b1c4` in `docs/design/tokens.css` e in `web/design-system/src/tokens.css` (restano identici, test di allineamento `tokens.test.ts` verde) e nella tabella di `docs/design/design-system.md`.
- Contrasto WCAG calcolato (luminanza relativa): su `--ud-green-military` 4,78:1 (prima 4,06:1); su `--ud-green-night` 7,31:1; su `--ud-black` 9,64:1; su `--ud-black-raised` 8,80:1; nero sul badge muted 9,64:1. Resta più tenue di `--ud-text` (su nero 9,64:1 contro 14,25:1).
- Nuovo test `web/design-system/src/contrast.test.ts`: legge i token da `tokens.css` e verifica ≥ 4,5:1 per `--ud-text-muted` e `--ud-text` sui quattro sfondi principali, il nero sul badge muted e che muted resti più tenue del testo principale.
- `SessionEndScreen.css`: aggiornato solo il commento sulla nota su sfondo militare (resta `--ud-text`, nessun cambio di comportamento).
- Da fare fuori dal codice: aggiornare il canvas e le copie in `docs/design/mockup/*.dc.html`, che usano ancora `#94a3b8`.

**Stato finale: `chiuso` (2026-12-29).** M5 chiusa: QA "verificato" (anche sul rilavoro dopo la revisione), revisione di sicurezza approvata. Collaudo sul PC pilota: `docs/guides/pilot-m5-client-ui.md`.
