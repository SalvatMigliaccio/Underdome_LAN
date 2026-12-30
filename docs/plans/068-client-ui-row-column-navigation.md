# 068 – `client-ui`: navigazione spaziale a righe e colonne (correzione di `findNext` del 059)

## 1. Obiettivo

Sostituire la regola di `findNext` del piano 059 (centro nel semipiano, punteggio con peso 2), che sulla Home del 062 fa spostamenti in diagonale tra card e riquadri, con la regola **a righe e colonne** decisa dall'utente: sinistra e destra restano nella riga; su e giù vanno alla riga più vicina e, dentro quella riga, alla colonna più vicina.

## 2. Requisiti

- Milestone: **M5**, casella 2 (navigazione col controller, già spuntata per il 059: questo piano la corregge) e casella della Home (062).
- **FE-05** (croce/stick per muoversi, focus sempre visibile): lo spostamento deve andare all'elemento che il cliente si aspetta.
- **FE-12** (la card a fuoco si alza e si ingrandisce): l'ingrandimento cambia il rettangolo misurato della card a fuoco e non deve cambiare la riga a cui appartiene.

## 3. Lato

**Postazione** (frontend), `docs/04-progettazione-tecnica.md` §1: `web/client-ui/src/navigation/` e un test della Home in `web/client-ui/src/screens/home/`.

## 4. Implementatore

**`frontend-engineer`**, da solo. Dipendenze: dopo 059 e 062 (entrambi implementati). Si fa **dopo il 067**, che lo stesso agente sta implementando: i due piani non toccano gli stessi file, ma la suite va eseguita intera alla fine di ciascuno.

## 5. Progettazione

### 5.1 Layout reale della Home (verificato)

- `HomeScreen.css`: `.home__main` è una colonna (`flex-direction: column`, `gap: 28px`, `padding: 52px 96px 40px`, `overflow-y: auto`); le sezioni sono **una sotto l'altra**: prima GIOCHI (`.home__grid`, 4 colonne, spazio 32 px), poi "LAUNCHER E APP" (`.home__tiles`, `flex-wrap: wrap`, spazio 24 px), poi eventuali righe aggiuntive, sempre sotto.
- Mockup `docs/design/mockup/Main.dc.html`: stessa disposizione (griglia a 4 colonne, poi il titolo "❯ ❯ LAUNCHER E APP" e i riquadri sotto).
- Quindi il passaggio tra card e riquadri avviene **solo in verticale** (su/giù). Sinistra/destra non passano mai da una sezione all'altra, salvo layout futuri con sezioni affiancate (par. 8).
- Barra superiore (`TopBar`): i titoli delle sezioni sono cliccabili ma **non** sono elementi della navigazione (`useFocusable` non c'è): "su" dalla prima riga di card non va da nessuna parte.

Geometria di riferimento per i test (palco 1920 × 1080, larghezza utile 1728 px), con 6 giochi e 5 app:

| Elemento | Rettangolo (left, top, width, height) | Centro x |
| --- | --- | --- |
| Card 01, 02, 03, 04 (riga 1) | left 96 / 536 / 976 / 1416, top 260, 408 × 440 | 300 / 740 / 1180 / 1620 |
| Card 05, 06 (riga 2) | left 96 / 536, top 732, 408 × 440 | 300 / 740 |
| App 1…5 (una riga, fino a 6 per riga) | left 96 + i·284, top 1296, 260 × 96 | 226 / 510 / 794 / 1078 / 1362 |
| Card a fuoco (FE-12: `translateY(-12px) scale(1.04)`) | come la card, ma left −8,16, top −20,8, 424,32 × 457,6 | invariato |

Il top preciso delle sezioni non conta per la regola: contano solo le sovrapposizioni e gli spazi tra le righe (32 px tra le card, 24 px tra le righe di riquadri, oltre 100 px tra le sezioni).

### 5.2 Nuova regola – `web/client-ui/src/navigation/findNext.ts`

Firma invariata: `findNext(current: Rect, candidates: readonly Candidate[], dir: Direction): string | null`. Funzione pura, nessuna costante in pixel, nessuna dipendenza nuova. Si toglie `ORTHOGONAL_WEIGHT`.

**Definizioni** (asse verticale; per l'orizzontale è lo stesso con `left`/`width`):

- `top(r) = r.top`, `bottom(r) = r.top + r.height`, `cx(r) = r.left + r.width / 2`, `cy(r) = r.top + r.height / 2`.
- **Sovrapposizione verticale**: `vOverlap(a, b) = min(bottom(a), bottom(b)) − max(top(a), top(b))`. Due rettangoli **stanno sulla stessa riga** se `vOverlap(a, b) > 0` (strettamente: rettangoli che si toccano soltanto sul bordo non sono sulla stessa riga). Nessuna tolleranza in pixel: la regola resta valida con la scala del palco (`stageScale`), che moltiplica tutti i rettangoli per lo stesso fattore.

**Sinistra / destra**

1. Candidati validi: quelli sulla stessa riga dell'elemento corrente (`vOverlap(current, c) > 0`) **e** con il centro dalla parte della direzione (`cx(c) < cx(current)` per sinistra, `>` per destra).
2. Nessun candidato valido → `null`: il focus resta dov'è (nessun salto ad altre righe, nessun giro dal bordo opposto).
3. Scelta: minima distanza orizzontale tra i centri `|cx(c) − cx(current)|`; a parità, minima distanza verticale tra i centri `|cy(c) − cy(current)|`; a parità, il primo nell'elenco (ordine di registrazione, come nel 059).

**Su / giù**

1. Candidati nella direzione: quelli che **non** stanno sulla stessa riga dell'elemento corrente (`vOverlap(current, c) <= 0`) **e** con il centro dalla parte della direzione (`cy(c) > cy(current)` per giù, `<` per su).
2. Nessun candidato → `null`.
3. **Riga più vicina**: si prende il candidato `N` con il bordo più vicino all'elemento corrente: per giù il minimo `top(c)`, per su il massimo `bottom(c)`; a parità il primo nell'elenco. La riga di arrivo è l'insieme dei candidati nella direzione che stanno sulla stessa riga di `N` (`vOverlap(N, c) > 0`, `N` compreso).
4. **Colonna più vicina** dentro quella riga: minima distanza orizzontale tra i centri `|cx(c) − cx(current)|`; a parità il primo nell'elenco (il caso di parità del 059, `a` a sinistra e `b` a destra alla stessa distanza, dà ancora `a`).

`findNext` resta pura e senza stato. La memoria del movimento inverso (Q110 = B) sta in `navigationController.ts`, vedi §10.

Commento di testa e JSDoc aggiornati con la regola e i riferimenti `piano 059, par. 5.4; piano 068`; `// Req: FE-05, FE-12`.

### 5.3 Cosa non cambia

- `navigationController.ts`: continua a passare a `findNext` i soli elementi dell'ambito in cima alla pila, con `getBoundingClientRect()` (rettangoli già trasformati: per questo il criterio 4). Nessuna modifica prevista; se l'implementatore ritiene di doverlo toccare, si ferma e lo segnala.
- Ambiti modali, LB/RB (ordine di registrazione, ultimo elemento a fuoco della sezione, nessun giro), riparazione del focus, suoni (nessun suono se il focus non si sposta), pausa: invariati.
- Nessun componente, CSS o testo della Home cambia.

### 5.4 Test – file

- `web/client-ui/src/navigation/findNext.test.ts`: i 5 test esistenti restano **invariati** (danno lo stesso risultato con la nuova regola: verificato a mano, vedi par. 7) e si aggiungono i casi del par. 7, con la geometria del par. 5.1 in una funzione `homeLayout(games: number, apps: number)` locale al test.
- Nuovo `web/client-ui/src/screens/home/HomeNavigation.test.tsx`: Home reale montata con `mountStation` (`test/stationHarness.tsx`), 6 giochi e 5 app; `getBoundingClientRect` simulato (`vi.spyOn(HTMLElement.prototype, …)`) che calcola il rettangolo di ogni `button` dalla sua posizione nel DOM: indice tra i `button` di `.home__grid` → rettangolo della card (ingrandito come in 5.1 se il pulsante ha `data-focused="true"`), indice tra i `button` di `.home__tiles` → rettangolo del riquadro; ogni altro elemento → rettangolo vuoto fuori dalla griglia. Navigazione con `fireEvent.keyDown(window, { key: 'Arrow…' })`.
- I test esistenti di `NavigationProvider.test.tsx`, `ConfirmDialog.test.tsx`, `HomeScreen.test.tsx`, `LockScreen.test.tsx` restano invariati e verdi.

### 5.5 Guida del pilota (Q96)

In `docs/guides/pilot-m5-client-ui.md` la riga che oggi chiede di annotare gli spostamenti "strani" (sezione del 062, "casi noti della navigazione spaziale, da decidere") si sostituisce con una sezione "Piano 068" con i passi del par. 7, ultima tabella.

## 6. Criteri di accettazione

1. Sinistra e destra scelgono solo tra gli elementi che si sovrappongono in verticale all'elemento corrente; se non ce ne sono il focus non si muove e non suona. [FE-05]
2. Su e giù vanno alla riga più vicina nella direzione (definita dal bordo più vicino e dalla sovrapposizione verticale con quell'elemento) e, dentro quella riga, all'elemento con il centro orizzontale più vicino; a parità vince l'ordine di registrazione. [FE-05]
3. Sulla Home con 6 giochi e 5 app: "sinistra" da 01 e da 05 non si muove; "destra" da 04, da 06 e dall'app 5 non si muove; "giù" da 03 e da 04 va a 06; "su" dalle app 4 e 5 va a 06; da 05 "giù" va all'app 1, da 06 all'app 3; dalle app "su" torna alla riga 2. [FE-05]
4. L'ingrandimento della card a fuoco (FE-12) non cambia la riga a cui appartiene: dalla card a fuoco ingrandita i risultati sono gli stessi del criterio 3. [FE-12, FE-05]
5. Righe di riquadri che vanno a capo (più di 6 app) si comportano come righe: su/giù tra le due righe di riquadri, nessun salto in diagonale. [FE-05]
6. Ambiti modali, LB/RB e riparazione del focus del 059 non cambiano: i test esistenti di navigazione, finestre di conferma, menu sessione e Home passano senza modifiche. [FE-05]
7. `findNext` resta una funzione pura senza costanti in pixel e senza stato; nessun testo visibile nuovo; lint e build puliti. [FE-05, NF-10]

## 7. Casi di test (scritti prima del codice)

Ordine di lavoro: si scrivono prima i test nuovi di `findNext.test.ts` e `HomeNavigation.test.tsx`, si verifica che quelli marcati "rosso oggi" falliscano con la regola attuale, poi si cambia `findNext.ts`.

### 7.1 `findNext.test.ts` – geometria della Home (par. 5.1), `describe('FE-05 righe e colonne sulla Home (piano 068)')`

| # | Crit. | Da | Dir. | Atteso | Oggi |
| --- | --- | --- | --- | --- | --- |
| H1 | 1, 3 | 01 | sinistra | `null` | app 1 (rosso oggi) |
| H2 | 1, 3 | 05 | sinistra | `null` | app 1 (rosso oggi) |
| H3 | 1, 3 | 06 | destra | `null` | app 3 (rosso oggi) |
| H4 | 1, 3 | app 5 | destra | `null` | 04 (rosso oggi) |
| H5 | 2, 3 | 03 | giù | 06 | app 4 (rosso oggi) |
| H6 | 2, 3 | 04 | giù | 06 | app 5 (rosso oggi) |
| H7 | 2, 3 | app 4 | su | 06 | 03 (rosso oggi) |
| H8 | 2, 3 | app 5 | su | 06 | 03 (rosso oggi) |
| H9 | 3 | 04 | destra | `null` | `null` |
| H10 | 3 | 01 | destra / giù / su | 02 / 05 / `null` | — |
| H11 | 3 | 02 | sinistra / giù | 01 / 06 | — |
| H12 | 3 | 05 | su / giù | 01 / app 1 (centri 226 contro 510) | — |
| H13 | 3 | 06 | su / giù | 02 / app 3 (794 è il più vicino a 740) | — |
| H14 | 3 | app 1 | su / destra / sinistra / giù | 05 / app 2 / `null` / `null` | — |
| H15 | 3 | app 2 | su | 05 (distanza 210 contro 230) | — |
| H16 | 3 | app 3 | su | 06 | — |

### 7.2 `findNext.test.ts` – card a fuoco ingrandita (FE-12), `describe('FE-12 card a fuoco ingrandita (piano 068)')`

| # | Crit. | Input | Atteso |
| --- | --- | --- | --- |
| F1 | 4 | corrente = 03 ingrandita (967,84; 239,2; 424,32 × 457,6) | giù → 06; destra → 04; sinistra → 02 |
| F2 | 4 | corrente = 06 ingrandita (527,84; 711,2; 424,32 × 457,6): il bordo alto 711,2 resta sotto il fondo della riga 1 (700) | destra → `null`; su → 02; giù → app 3 |
| F3 | 4 | corrente = 05 ingrandita | sinistra → `null` |

### 7.3 `findNext.test.ts` – regola generale, `describe('FE-05 regola a righe e colonne (piano 068)')`

| # | Crit. | Input | Atteso |
| --- | --- | --- | --- |
| G1 | 1 | corrente (0, 0, 100, 300); a destra A (200, 250, 100, 100) si sovrappone di 50 px, B (200, 310, 100, 100) no ma è più vicino al centro | destra → A |
| G2 | 1 | corrente (0, 0, 100, 100); a destra C (200, 100, 100, 100): bordi che si toccano | destra → `null` |
| G3 | 1 | corrente (0, 100, 100, 200); a destra alla stessa distanza orizzontale D (200, 0, 100, 150) e E (200, 220, 100, 100) | destra → E (centro verticale più vicino: 270 contro 75, corrente 200) |
| G4 | 2 | giù da (0, 0, 100, 100); riga con P (0, 400, 100, 100) e Q (300, 420, 100, 50) che si sovrappongono; R (0, 600, 100, 100) | giù → P; da (300, 0, 100, 100) giù → Q (stessa riga di P, colonna più vicina), non R |
| G5 | 2 | prima la riga, poi la colonna: corrente (300, 500, 100, 100); S (300, 0, 100, 250) nella stessa colonna ma due righe sopra; T (0, 300, 100, 100) spostata a sinistra ma nella riga più vicina (bordo inferiore 400 contro 250; S e T non si sovrappongono) | su → T |
| G6 | 2 | giù: due candidati nella riga di arrivo alla stessa distanza orizzontale | vince il primo registrato (in entrambi gli ordini, come il test di parità del 059) |
| G7 | 5 | Home con 8 app (riga di riquadri 1: app 1…6, centri 226…1646; riga 2: app 7, 8 a top 1416, centri 226 e 510) | app 8 su → app 2; app 6 giù → app 8; app 4 giù → app 8; app 8 destra → `null`; app 7 su → app 1 |
| G8 | 6 | i 5 test esistenti del 059 | invariati e verdi (verificato a mano: g12 → g13/g11/g22/`null`; g23 giù → n4; g14/g24 destra e g11 su → `null`; n1 su → g21; parità → `a`/`b`) |

### 7.4 `HomeNavigation.test.tsx` – Home reale montata, `describe('FE-05 / FE-12 navigazione sulla Home montata (piano 068)')`

Snapshot con 6 voci `games` e 5 voci `apps` (riusare i dati di `test/sampleSnapshot.ts` se bastano, altrimenti un'estensione locale al test); rettangoli dal par. 5.1, card a fuoco ingrandita.

| # | Crit. | Sequenza di tasti (dal focus iniziale su 01) | Atteso |
| --- | --- | --- | --- |
| M1 | 1, 3 | `ArrowLeft` | focus ancora su 01; nessun suono `focus` aggiunto (spia dei suoni se il harness la espone, altrimenti solo il focus) |
| M2 | 2, 3 | `ArrowDown`, `ArrowDown` | 05, poi app 1; nella barra "LAUNCHER E APP" con `aria-current` |
| M3 | 1, 3 | `ArrowRight` × 5 | app 2, 3, 4, 5, poi resta su app 5 |
| M4 | 2, 3 | `ArrowUp`, `ArrowRight` | 06, poi resta su 06 |
| M5 | 2, 3 | `ArrowUp`, `ArrowRight`, `ArrowDown` | 02, 03, poi 06 |
| M6 | 3 | da 04 (`mouseEnter` su 04) `ArrowDown` | 06 |
| M7 | 6 | da capo: `ArrowDown`, `ArrowRight`, `ArrowDown`, `PageUp`, `PageDown` | 05, 06, app 3; poi 06 (ultimo a fuoco nella sezione GIOCHI, regola del 059); poi app 3 |
| M8 | 6 | `Escape` (apre il menu sessione), `ArrowDown`, `ArrowLeft` | il focus passa alla voce successiva del menu, poi non si muove; non esce mai verso le card (ambito modale) |

### 7.5 Collaudo sul PC pilota (con l'utente, guida `docs/guides/pilot-m5-client-ui.md`, sezione "Piano 068")

| # | Passi | Atteso |
| --- | --- | --- |
| P1 | Catalogo con 6 giochi e 5 app; croce e stick: "sinistra" da 01 e 05, "destra" da 04, 06 e ultima app | il focus non si muove |
| P2 | "giù" da 03 e 04; "su" dalle ultime app | 06 in entrambi i casi |
| P3 | Catalogo lungo (oltre 8 giochi, la griglia scorre) | su/giù passano riga per riga e la riga a fuoco resta visibile (`scrollIntoView`) |
| P4 | Ripetizione tenendo premuta la croce (ogni 120 ms, durante la transizione di 220 ms della card) | nessun salto di riga inatteso |

## 8. Vincoli e rischi

- **Anticheat (AG-11..13)**: nessun impatto; solo codice del browser della shell, nessuna API nuova.
- **Privilegi (SC-01), segreti, NF-09**: nessun impatto. Nessuna costante nuova in `config.ts`: la regola non ha soglie.
- **Rettangoli trasformati (FE-12)**: `getBoundingClientRect` include `translateY(-12px) scale(1.04)`; la card a fuoco cresce di 20,8 px verso l'alto e 8,16 px per lato, meno dello spazio di 32 px tra le righe e tra le colonne, quindi non entra nella riga sopra (test F1–F3). La card che ha appena perso il focus, ancora a metà transizione durante la ripetizione a 120 ms, resta anch'essa dentro i 32 px. **Rischio futuro**: se lo spazio tra le righe scende sotto ~21 px (o l'ingrandimento aumenta), la card a fuoco si sovrapporrebbe alla riga sopra e "sinistra/destra" potrebbero raggiungerla. Va annotato nel commento di `findNext.ts`.
- **Layout futuri con sezioni affiancate** (per esempio una colonna laterale accanto alla griglia): con la nuova regola "sinistra" dalla griglia raggiunge la colonna solo se i rettangoli si sovrappongono in verticale; una colonna alta quanto la griglia funziona, riquadri piccoli in un angolo no. Oggi nessuna schermata del 060–064 ha questo layout (Home in colonna, menu sessione in colonna, conferme con due pulsanti affiancati): da ricontrollare quando si disegneranno l'overlay e il Dettaglio (M8).
- **Elementi più alti della riga** (un elemento che si sovrappone a due righe): appartiene a entrambe per sinistra/destra; per su/giù conta il bordo più vicino. Nessun caso nella UI attuale; coperto dai test G1, G3, G5.
- **Scala del palco**: la regola usa solo confronti tra rettangoli, quindi non dipende dalla scala; i test usano coordinate del palco a 1920 × 1080.
- **Lavoro in parallelo**: `frontend-engineer` sta implementando il 067; questo piano parte dopo, per non sovrapporre le modifiche alla suite.

## 9. Fuori ambito

- Memoria della colonna (tornare alla card di partenza dopo un "giù" e un "su"): vedi Q110.
- Giro dal bordo opposto, LB/RB circolari, cambi agli ambiti modali.
- Modifiche al layout della Home o ai componenti del 062; overlay e Dettaglio (M8).
- Navigazione del pannello del tablet (touch, non usa `findNext`).

## 10. Stato

`testato` (2026-12-29, `qa-engineer`). Criteri 1–7 e Q110 verificati; M1 completato dal QA con la spia dei suoni (nessun suono con "sinistra" da 01). Collaudo: sezione 068 della guida.

`approvato` (2026-12-29). Risposte dell'utente: **Q110 = B**, cioè memoria del movimento inverso: se il movimento successivo è l'inverso del precedente, il focus torna all'elemento di partenza. Lo stato sta in `navigationController.ts`, `findNext` resta pura e la memoria si azzera a ogni altro movimento, cambio di sezione, ambito modale o riparazione del focus. Vanno aggiunti i casi di test, per esempio giù da 03 a 06, poi su di nuovo a 03; giù da 03 a 06, poi destra, poi su secondo la regola normale. **Q111 = A**: due elementi stanno sulla stessa riga se si sovrappongono in verticale per più di 0 px. (2026-12-29, `feature-planner`).

`implementato` (2026-12-29, `frontend-engineer`). Test scritti prima del codice e verificati rossi con la regola del 059 (H1–H8, F1–F3, G2, G5–G7, M1, M3–M7, Q110); poi verdi. In `web/`: `npm test` (client-ui 252, design-system 90, panel 245), `npm run build`, `npx eslint .`, `npx prettier --check .` puliti.

Note per criterio:

1. `web/client-ui/src/navigation/findNext.ts` (ramo sinistra/destra con `sameRow`); test H1–H4, H9, F3, G1–G3 in `findNext.test.ts`; M1, M3, M4 in `HomeNavigation.test.tsx`. Nessun suono senza spostamento: invariato nel controller (test esistente "nessun suono se lo spostamento non è possibile").
2. `findNext.ts` (ramo su/giù: bordo più vicino, riga per sovrapposizione con quell'elemento, colonna più vicina, parità per ordine); test H5–H8, H10–H16, G4–G6.
3. Test H1–H16 (geometria `homeLayout(6, 5)`) e M1–M7 sulla Home montata.
4. Test F1–F3 (rettangoli ingranditi) e Home montata con la card a fuoco ingrandita nel finto `getBoundingClientRect` (M5, M6).
5. Test G7 (`homeLayout(6, 8)`, due righe di riquadri).
6. Test esistenti di `NavigationProvider.test.tsx`, `ConfirmDialog.test.tsx`, `HomeScreen.test.tsx`, `LockScreen.test.tsx` e i 5 di `findNext.test.ts` non modificati e verdi; M7 (LB/RB) e M8 (menu sessione modale).
7. `findNext.ts` senza costanti in pixel né stato (tolto `ORTHOGONAL_WEIGHT`); esporta anche la funzione pura `sameRow` (Q111 = A, `> 0`), usata dal controller. Nessun testo visibile nuovo.

Q110 = B: in `web/client-ui/src/navigation/navigationController.ts`, stato `lastMove` (ultimo spostamento verticale riuscito: direzione, partenza, arrivo). Con il movimento verticale inverso, dall'elemento di arrivo, se la partenza è ancora navigabile nell'ambito attivo e sta nella riga che `findNext` sceglie (e non nella riga corrente), si torna alla partenza. La memoria si azzera a ogni altro movimento (anche se non riuscito), cambio di focus da LB/RB, mouse, Tab o riparazione (tutto passa da `applyFocus`), e a ogni apertura o chiusura di ambito. Test in `navigationController.test.ts` (9 casi) e due casi "Q110" in `HomeNavigation.test.tsx`.

Scostamenti: (a) il par. 5.3 diceva "nessuna modifica" a `navigationController.ts`, superato dalla decisione Q110 = B del par. 10; (b) nel finto `getBoundingClientRect` di `HomeNavigation.test.tsx` anche le voci del menu sessione hanno un rettangolo (in colonna), altrimenti con rettangoli vuoti M8 ("giù" alla voce successiva) non sarebbe verificabile; (c) M1 verifica solo il focus (il harness non espone la spia dei suoni), come previsto dal piano. Guida: `docs/guides/pilot-m5-client-ui.md`, sezione "Piano 068" (P1–P4 più il caso Q110), che sostituisce la riga dei casi noti del 062.

## 11. Domande decise

| # | Domanda | Proposta consigliata | Alternative |
| --- | --- | --- | --- |
| Q110 | **Memoria della colonna.** Con la regola decisa, "giù" da 03 va a 06 e poi "su" da 06 va a 02 (colonna più vicina a 06), non di nuovo a 03. Molte interfacce da console ricordano la colonna di partenza. | **(A) Nessuna memoria**: si applica la regola così com'è ("colonna più vicina"); `findNext` resta pura e senza stato, e il caso capita solo con righe incomplete. | **(B) Memoria dell'ultimo spostamento**: se il movimento successivo è l'inverso esatto del precedente (giù poi su, o viceversa) e l'elemento di partenza è ancora nella riga di arrivo, si torna a quello. Richiede uno stato in `navigationController.ts` (non in `findNext`), un criterio e due test in più. |
| Q111 | **Definizione di "riga".** Il piano usa la sovrapposizione verticale stretta (> 0 px), senza tolleranza in pixel. | **(A) Sovrapposizione stretta**, come nel par. 5.2: nessuna costante, indipendente dalla scala del palco; regge l'ingrandimento della card con lo spazio attuale di 32 px. | **(B) Sovrapposizione minima in proporzione** (per esempio almeno il 25% dell'altezza del più basso dei due): più robusta se un domani gli spazi tra le righe si riducono o l'ingrandimento cresce, ma aggiunge una soglia da tarare. |

**Stato finale: `chiuso` (2026-12-29).** M5 chiusa: QA "verificato" (anche sul rilavoro dopo la revisione), revisione di sicurezza approvata. Collaudo sul PC pilota: `docs/guides/pilot-m5-client-ui.md`.
