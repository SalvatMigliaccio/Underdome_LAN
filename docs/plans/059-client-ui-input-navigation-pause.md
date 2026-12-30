# 059 – `client-ui`: controller, tastiera e mouse, navigazione spaziale unica, suoni e pausa con il gioco in primo piano

## 1. Obiettivo

Costruire la base di input del frontend della postazione, senza ancora le schermate: un unico hook che legge il controller (Gamepad API), la tastiera e il mouse, li traduce in azioni logiche e muove il focus con una navigazione spaziale centralizzata; suoni brevi di selezione; sospensione di input e animazioni quando un gioco è in primo piano.

## 2. Requisiti

- Milestone: **M5**, casella 2.
- **FE-05** (croce/stick, A, B, LB/RB, focus sempre visibile con suono), **FE-06** (mouse e tastiera in parallelo), **FE-07** (XInput e DualSense/DualShock; volante escluso), **FE-04** (in pausa con un gioco in corso), **NF-03** (nessun consumo con gioco in primo piano), **AG-11** (solo Gamepad API del browser, niente hook), **NF-10** (nessun testo nuovo fuori da `i18n`).

## 3. Lato

**Postazione** (frontend): `web/client-ui/src/input/`, `web/client-ui/src/navigation/`, `web/client-ui/src/audio/`, `web/client-ui/src/config.ts`.

## 4. Implementatore

**`frontend-engineer`**. Dopo 057 e 058 (o in parallelo: questo piano non legge campi nuovi, riceve l'elenco dei dispositivi esclusi come parametro). Lo usano 060–064.

## 5. Progettazione

### 5.1 Azioni logiche (`src/input/actions.ts`)

`type NavAction = 'up' | 'down' | 'left' | 'right' | 'confirm' | 'back' | 'prevSection' | 'nextSection' | 'menu'`.

### 5.2 Controller (`src/input/gamepad.ts`, funzioni pure)

- `selectGamepads(pads: readonly (Gamepad | null)[], excluded: readonly string[]): Gamepad[]`: tiene solo i controller `connected`, con `mapping === 'standard'` (XInput e DualSense/DualShock in Chromium) e il cui `id` **non contiene** (senza distinzione di maiuscole) nessuna voce di `excluded` (FE-07).
- Mappatura standard: A/Croce = 0 → `confirm`; B/Cerchio = 1 → `back`; LB = 4 → `prevSection`; RB = 5 → `nextSection`; croce 12–15 → `up/down/left/right`; stick sinistro assi 0/1 oltre `GAMEPAD_DEADZONE` → direzioni; Start = 9 → `menu` (usato da 062 secondo Q100; Select = 8 non usato in M5).
- `createGamepadReader()`: confronto con lo stato precedente, azione **solo sul fronte di pressione**; direzioni con ripetizione (`REPEAT_DELAY_MS`, poi ogni `REPEAT_INTERVAL_MS`); più controller sommati (qualunque controller può navigare).
- `reset()`: dopo una ripresa (5.6) i pulsanti già premuti valgono come "già visti" e non generano azioni finché non vengono rilasciati (un A premuto nel gioco non deve avviare nulla nella shell).

### 5.3 Tastiera e mouse (`src/input/keyboard.ts`)

- Frecce → direzioni; `Enter` e spazio → `confirm`; `Escape` → `back` (e `menu` se nessuna schermata gestisce `back`, vedi 062); `PageUp`/`PageDown` → `prevSection`/`nextSection`. `preventDefault` solo per questi tasti.
- Mouse: passare sopra un elemento navigabile gli dà il focus (come `onMouseEnter` del mockup Main); clic = `confirm` su quell'elemento (sono `button` veri). Nessuna tastiera a schermo (FE-06, D-09).

### 5.4 Navigazione spaziale (`src/navigation/`)

- `NavigationProvider` (contesto unico) e hook `useFocusable({ id, section, disabled?, onConfirm, autoFocus? })` → `{ ref, focused }`. Il focus è il **focus DOM vero** (`element.focus({ preventScroll: true })`, poi `scrollIntoView({ block: 'nearest' })`), con attributo `data-focused` per gli stili.
- `useNavigationScope(id)`: pila di ambiti; finestre modali (conferme, messaggi, menu) catturano la navigazione finché sono aperte e alla chiusura il focus torna all'elemento precedente.
- `findNext(current: Rect, candidates: Candidate[], dir)` **funzione pura**: candidati con il centro nel semipiano della direzione; punteggio = distanza sull'asse principale + 2 × scostamento sull'asse ortogonale; a parità vince l'ordine di registrazione. Nessun giro dal bordo opposto.
- `prevSection`/`nextSection`: ordine delle sezioni = ordine di registrazione; si va all'ultimo elemento a fuoco di quella sezione, altrimenti al primo.
- Se l'elemento a fuoco sparisce (catalogo cambiato), il focus va all'elemento con lo stesso `id` se esiste, altrimenti al primo della stessa sezione, altrimenti al primo in assoluto.
- `back` e `menu` non muovono il focus: vanno al gestore registrato dalla schermata o dall'ambito più in alto (`useNavAction('back', handler)`).

### 5.5 L'unico hook (`src/input/useControllerNavigation.ts`)

Installato una sola volta dentro `NavigationProvider` (CLAUDE.md: navigazione spaziale centralizzata in un unico hook del gamepad). Ciclo `requestAnimationFrame` che legge `navigator.getGamepads()`, più gli ascoltatori della tastiera; consegna le azioni al provider e i suoni (5.7). Parametri: `paused: boolean`, `excludedDevices: readonly string[]`.

### 5.6 Pausa (FE-04, NF-03)

- `usePause(foreground: ForegroundChangedMessage | null): boolean` (`src/input/usePause.ts`): in pausa se `foreground?.gameInForeground === true` oppure `foreground?.shellInForeground === false`, oppure `document.visibilityState === 'hidden'`. Senza `foreground` (all'avvio) non è in pausa.
- In pausa: il ciclo `requestAnimationFrame` si ferma (nessuna lettura del controller), gli ascoltatori della tastiera ignorano gli eventi, nessun suono; la radice del documento riceve la classe `ud-paused` che ferma tutte le animazioni CSS (`animation-play-state: paused` e `transition: none` su `.ud-paused *`). Alla ripresa: `reset()` del lettore (5.2), poi il ciclo riparte.
- La shell nasconde e sospende già WebView2 con il gioco in primo piano (piano 042, §5.6): questo è il secondo livello, per quando la sospensione non avviene.

### 5.7 Suoni (`src/audio/uiSounds.ts`, Q103)

- Suoni **sintetizzati** con Web Audio (`OscillatorNode` + `GainNode`, nessun file, nessuna rete): `focus` (breve, 40 ms), `confirm` (due toni), `back` (tono basso). Volume `UI_SOUND_GAIN` in `config.ts`.
- `AudioContext` creato al primo uso; se è `suspended` si prova `resume()` al primo `keydown`/`pointerdown`/azione del controller; se resta sospeso (politica di autoplay di WebView2) i suoni sono semplicemente muti, senza errori.
- Nessun suono in pausa.

### 5.8 Costanti tecniche (`src/config.ts`)

`GAMEPAD_DEADZONE = 0.5`, `REPEAT_DELAY_MS = 400`, `REPEAT_INTERVAL_MS = 120`, `UI_SOUND_GAIN = 0.06`. Sono parametri dell'interfaccia, non configurazione della sala (NF-09 riguarda server e agente; vedi commento già presente nel file).

### 5.9 Pagina di prova in sviluppo

Nessuna schermata nuova in produzione. In `vite dev` la schermata di diagnostica del 043 resta; per provare la navigazione si usa la griglia di prova dei test.

## 6. Criteri di accettazione

1. Con un controller standard, croce e stick muovono il focus, A conferma, B torna indietro, LB/RB cambiano sezione; un pulsante tenuto premuto genera una sola azione, le direzioni si ripetono dopo 400 ms ogni 120 ms. [FE-05, FE-07]
2. Controller con `mapping` diverso da `standard` o con `id` che contiene una voce esclusa non producono azioni. [FE-07]
3. Frecce, Invio, Esc, PagSu/PagGiù producono le stesse azioni; passare col mouse dà il focus, il clic conferma. [FE-06]
4. La navigazione sceglie il vicino atteso in una griglia 4×N e tra due righe di larghezze diverse; non esce da un ambito modale; il focus torna dove era alla chiusura del modale. [FE-05]
5. Un solo elemento ha il focus alla volta e porta `data-focused`; se sparisce, il focus va allo stesso `id` o al primo della sezione. [FE-05]
6. In pausa: nessuna lettura del controller (nessuna chiamata a `getGamepads`), nessun evento di tastiera gestito, classe `ud-paused` sulla radice; alla ripresa un pulsante tenuto premuto non genera azioni finché non viene rilasciato. [FE-04, NF-03]
7. Spostare il focus, confermare e tornare indietro chiamano il suono relativo; in pausa nessun suono; `AudioContext` sospeso non genera errori. [FE-05]
8. Nessun uso di API fuori dal browser; nessun testo visibile nuovo fuori da `i18n`. [AG-11, NF-10]

## 7. Casi di test

| Criterio | Tipo | Input | Atteso |
| --- | --- | --- | --- |
| 1 | Vitest `gamepad.test.ts` (oggetti `Gamepad` finti) | A premuto per 10 letture; croce giù tenuta 1 s con timer finti | 1 `confirm`; `down` a 0, 400, 520, 640… ms. `describe('FE-05 …')` |
| 1 | Vitest | DualSense con `mapping: 'standard'`, Croce=0, Cerchio=1 | `confirm`, `back`. `describe('FE-07 …')` |
| 1 | Vitest | stick asse 1 = 0,3 poi 0,8 | nessuna azione, poi `down` |
| 2 | Vitest | `id: 'Fanatec ClubSport (Vendor: 0eb7)'`, esclusi `['fanatec']`; un pad `mapping: ''` | nessuna azione da entrambi |
| 3 | Vitest + Testing Library | `keyDown` `ArrowRight`, `Enter`, `Escape`, `PageDown`; `mouseEnter` + `click` su un pulsante | azioni corrispondenti; focus e `onConfirm` sul pulsante |
| 4 | Vitest `findNext.test.ts` (funzione pura con rettangoli) | griglia 4×2 + riga di 5 riquadri più stretti sotto | da (riga 2, col 3) `down` → riquadro con centro più vicino; da col 4 `right` → nessuno |
| 4 | Vitest + Testing Library | ambito modale aperto sopra una griglia; chiusura | navigazione resta nel modale; focus torna all'elemento di prima |
| 5 | Vitest + Testing Library (`getBoundingClientRect` simulato) | elemento a fuoco rimosso; elemento con stesso `id` ricreato | focus sul nuovo con stesso `id`; senza, sul primo della sezione |
| 6 | Vitest (timer e `requestAnimationFrame` finti, `getGamepads` spia) | `foregroundChanged { gameInForeground: true }` per 1 s | 0 chiamate a `getGamepads`; `document.documentElement.classList` contiene `ud-paused`. `describe('FE-04 …')` |
| 6 | Vitest | ripresa con A già premuto, poi rilascio e nuova pressione | nessuna azione alla ripresa; 1 `confirm` dopo |
| 7 | Vitest (`AudioContext` finto) | `down`, `confirm`, `back`; poi in pausa; contesto `suspended` con `resume()` rifiutato | 3 suoni; nessuno in pausa; nessuna eccezione |
| 8 | Ispezione + lint | `Grep` di testi italiani letterali in `src/input`, `src/navigation`, `src/audio` | nessuno |

### Collaudo sul PC pilota (con l'utente, guida `docs/guides/pilot-m5-client-ui.md`, sezione scritta dall'implementatore secondo Q96)

1. Controller Xbox via USB e Bluetooth; DualSense e DualShock 4 via USB: navigazione, A, B, LB/RB.
2. Postazione 11 o PC con volante Fanatec collegato e profilo con la voce esclusa: il volante non muove il focus.
3. Con un gioco in primo piano premere A ripetutamente, poi tornare alla shell: nessuna azione involontaria.
4. Suoni udibili con il solo controller, senza mai toccare mouse o tastiera (verifica della politica di autoplay di WebView2; se muti, Q103 → piano 065).

## 8. Vincoli e rischi

- **Anticheat (AG-11..13)**: la Gamepad API è letta solo dal browser della shell mentre la shell ha il focus; Chromium non fornisce input ai siti in secondo piano. Niente XInput dall'agente in M5 (quello è l'overlay di M8).
- **Autoplay**: Chromium potrebbe non considerare il controller un "gesto dell'utente" e tenere l'audio sospeso fino a un clic o a un tasto. Da verificare sul pilota; rimedio nel piano 065.
- **Mappatura dei controller**: il riconoscimento di DualSense/DualShock come `standard` dipende da Chromium/WebView2 e dalla connessione (USB o Bluetooth). Da verificare sul pilota; se un controller non è `standard`, si discute un'eccezione (nuova domanda).
- **Prestazioni (FE-04)**: il ciclo `requestAnimationFrame` gira solo con la shell in primo piano.
- Nessun segreto, nessuna configurazione nel codice.

## 9. Fuori ambito

- Schermate (060–064). Overlay sopra il gioco e combinazione Select+Start configurata dal server (FE-08, M8). Vibrazione del controller.

## 10. Stato

`testato` (2026-12-29, `qa-engineer`). Criteri 1–8 verificati. Test aggiunti dal QA in `web/client-ui/src/qa/m5Verification.test.tsx`: spia su Web Audio con il `NavigationProvider` reale (controllo positivo: A sul Blocco suona "confirm"). Collaudo: sezione 059 della guida, "da collaudare".

`implementato` (2026-12-29, `frontend-engineer`). Approvato il 2026-12-29; risposte dell'utente a Q97–Q106: tutte le opzioni consigliate (A), approvate in blocco.

### Note di implementazione per criterio

File in `web/client-ui/src/`: `config.ts` (costanti di 5.8), `input/actions.ts`, `input/gamepad.ts`, `input/keyboard.ts`, `input/usePause.ts`, `input/pause.css`, `input/useControllerNavigation.ts` (l'unico hook), `navigation/findNext.ts`, `navigation/navigationController.ts` (stato della navigazione senza React), `navigation/context.ts`, `navigation/hooks.ts` (`useFocusable`, `useNavigationScope`, `useNavAction`), `navigation/NavigationProvider.tsx` (`NavigationProvider`, `NavigationScope`), `audio/uiSounds.ts`; supporto ai test `test/fakeGamepad.ts`. `App.tsx` non cambia: il provider lo monta il primo piano di schermate (060–062).

1. `gamepad.ts`: `activeInputs` (mappatura standard), `createGamepadReader` (fronte di pressione, ripetizione 400/120 ms solo per le direzioni, controller sommati). Test: `input/gamepad.test.ts`, `input/useControllerNavigation.test.tsx` (ciclo `requestAnimationFrame`).
2. `selectGamepads` in `gamepad.ts` (voci vuote dell'elenco ignorate, altrimenti escluderebbero tutto). Test: `input/gamepad.test.ts` (Fanatec + pad `mapping: ''`), `input/useControllerNavigation.test.tsx`.
3. `keyboard.ts` (`keyToAction`, `preventDefault` solo per i tasti della navigazione; con Alt/Ctrl/Win il tasto non è della navigazione; la ripetizione automatica vale solo per le frecce); mouse in `hooks.ts` (`mouseenter` → focus, `click` → conferma). Esc senza gestore di `back` → `menu` in `useControllerNavigation.ts`. Test: `input/keyboard.test.ts`, `navigation/NavigationProvider.test.tsx`.
4. `findNext.ts` (funzione pura) e ambiti in `navigationController.ts` (`pushScope`/`popScope` con ritorno del focus). Test: `navigation/findNext.test.ts`, `navigation/NavigationProvider.test.tsx` ("ambito modale").
5. `navigationController.ts`: `applyFocus` (focus DOM con `preventScroll`, `scrollIntoView({ block: 'nearest' })`, `data-focused` su un solo elemento), `ensureFocus` (stesso `id` → prima voce della stessa sezione → `autoFocus` → prima in assoluto). Test: `navigation/NavigationProvider.test.tsx` (anche con `StrictMode`).
6. `usePause.ts` (gioco in primo piano, shell non in primo piano, documento nascosto) e `useControllerNavigation.ts` (ciclo fermo, tastiera ignorata, classe `ud-paused`, `reset()` alla ripresa); regole CSS in `input/pause.css`. Anche mouse e suoni sono ignorati in pausa (`navigationController.setPaused`). Test: `input/useControllerNavigation.test.tsx`, `input/usePause.test.ts`, `navigation/NavigationProvider.test.tsx`.
7. `audio/uiSounds.ts` (oscillatori Web Audio, contesto creato al primo uso, `unlock()` a ogni tasto/puntatore/azione del controller, muto senza errori se sospeso o assente). Suoni chiamati da `navigationController.ts`: `focus` solo se il focus cambia davvero, `confirm` alla conferma (e per `menu`), `back` solo se un gestore lo gestisce. Test: `audio/uiSounds.test.ts`, `navigation/NavigationProvider.test.tsx`.
8. Nessuna API fuori dal browser, nessun testo visibile nuovo (nessuna voce aggiunta a `i18n/it.ts`, non servono). Test: `input/constraints.test.ts`; `npx eslint client-ui/src` pulito.

Note per chi usa il modulo (060–064):
- La regola di 5.4 (centro nel semipiano, punteggio con peso 2) ammette candidati in diagonale: per esempio dal primo riquadro di una riga, "sinistra" può andare a un riquadro della riga sotto il cui centro è appena più a sinistra. È il comportamento del piano; le schermate devono allineare le colonne o la QA ne terrà conto.
- LB/RB non fanno il giro dall'ultima alla prima sezione (stessa regola di "nessun giro" di 5.4).
- Nei componenti di prova la prop si chiama `initial` e non `autoFocus`, perché la regola `jsx-a11y/no-autofocus` segnala ogni prop JSX con quel nome; l'opzione di `useFocusable` resta `autoFocus` come nel piano.
- Collaudo sul PC pilota: sezione "Piano 059" in `docs/guides/pilot-m5-client-ui.md`.

## 11. Domande decise

| # | Domanda | Proposta consigliata | Alternative |
| --- | --- | --- | --- |
| Q102 | **Come si esclude il volante Fanatec dalla navigazione (FE-07)?** Il pannello ha già il campo "dispositivi esclusi" nel profilo, ma non arriva alla postazione. | **(A)** Il frontend usa solo controller con mappatura standard (Xbox, DualSense, DualShock) **e** ignora quelli il cui nome contiene una voce dell'elenco del profilo, che arriva fino alla postazione (piani 057 server e 058 agente). | **(B)** Solo la mappatura standard, senza l'elenco del profilo: niente modifiche a server e agente, ma se il volante si presenta come controller standard non c'è modo di escluderlo senza nuova versione. **(C)** Rimandare l'esclusione a M8 insieme all'overlay. |
| Q103 | **Suoni di navigazione (FE-05 cita "suono" tra i segni del focus).** | **(A) Suoni brevi sintetizzati** dal frontend (nessun file da procurare), volume basso fisso. Se sul pilota WebView2 li tiene muti finché non si usa mouse o tastiera, si applica il piano 065 (opzione fissa della shell che permette l'audio senza clic). | **(B) Nessun suono in M5**, se ne riparla in M8. **(C) File audio** forniti da Max (stile del sito): serve procurarli e verificarne la licenza. |

**Stato finale: `chiuso` (2026-12-29).** M5 chiusa: QA "verificato" (anche sul rilavoro dopo la revisione), revisione di sicurezza approvata. Collaudo sul PC pilota: `docs/guides/pilot-m5-client-ui.md`.
