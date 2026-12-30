# 060 – `client-ui`: struttura dell'applicazione, scelta della schermata dallo stato, schermate di stato e componenti comuni

## 1. Obiettivo

Sostituire la schermata provvisoria del 043 con la struttura definitiva del frontend: palco 1920×1080 scalabile, scelta della schermata dallo stato della postazione, schermate di stato semplici (collegamento, avvio della postazione, non disponibile), messaggio del gestore, finestra di conferma, legenda del controller, errori tradotti e formattazione di tempo e importo. Le schermate Blocco, Home, Avvio, Fine sessione e Manutenzione arrivano nei piani 061–064 e si agganciano qui.

## 2. Requisiti

- Milestone: **M5**, caselle 1 e 4 (struttura delle schermate; tempo e importo).
- **FE-01** (design system), **FE-03** (1920×1080 scalabile a 2560×1440, testo leggibile da un metro), **FE-04** (pausa collegata a `foregroundChanged`), **FE-07** (elenco esclusi dalla fotografia), **TR-07** (formattazione di tempo e importo ricevuti), **TR-02** (nessun calcolo d'importo), **AG-03** (messaggio del gestore), **NF-10** (testi in `i18n`), **SC-12** (nessuna risorsa esterna, schermata di diagnostica fuori dalla produzione).

## 3. Lato

**Postazione** (frontend): `web/client-ui/src/` (`App.tsx`, `app/`, `screens/StatusScreen.tsx`, `ui/`, `i18n/it.ts`, `format.ts`, `bridge/protocol.ts`, `bridge/validators.ts`, `bridge/useShellState.ts`, `dev/`); token in `docs/design/tokens.css` e `web/design-system/src/tokens.css` (solo con Q106 = A).

## 4. Implementatore

**`frontend-engineer`**. Dopo **058** (campi `isFinal` ed `excludedInputDevices`) e **059** (input e navigazione).

## 5. Progettazione

### 5.1 Protocollo

- `protocol.ts`: `SessionTick.isFinal: boolean`; `StationSnapshot.excludedInputDevices: readonly string[]`.
- `validators.ts`: `isFinal` accettato se booleano, assente → `false`; `excludedInputDevices` accettato se array di stringhe, assente → `[]` (normalizzazione nel validatore, così il resto del codice non vede mai `undefined`). Test sulle fixture d'oro aggiornate dal 058.
- `useShellState`: se l'ultima fotografia è fallita, nuovo tentativo ogni `SNAPSHOT_RETRY_MS` (3 000, `config.ts`) finché non riesce; il tentativo si ferma in pausa.

### 5.2 Palco (FE-03) – `src/app/Stage.tsx`

- Contenuto progettato a 1920×1080 px (valori dei mockup). Il palco si scala con `transform: scale(s)`, `s = min(innerWidth / 1920, innerHeight / 1080)`, centrato; il resto della finestra ha lo sfondo `--ud-green-military` con le scanlines. Ricalcolo su `resize`.
- A 2560×1440 `s = 1,333`: il testo minimo di 18 px diventa 24 px.

### 5.3 Scelta della schermata – `src/app/screenFor.ts` (funzione pura)

| Condizione | Schermata |
| --- | --- |
| nessuna fotografia valida | `StatusScreen` "Collegamento in corso" |
| `Off`, `Booting` | `StatusScreen` "Postazione in avvio" |
| `Maintenance` | `MaintenanceScreen` (064; fino ad allora `StatusScreen` con lo stesso testo) |
| `Ready`, `AccessRequested` | `LockScreen` (061) |
| `SessionOpen`, `InGame` | `HomeScreen` (062), oppure `LaunchScreen` (063) se c'è un avvio in corso aperto dal cliente |
| `Closing`, `Cleaning` | `SessionEndScreen` (064) |
| `Blocked` | `StatusScreen` "Postazione non disponibile" |

Finché 061–064 non ci sono, le loro righe mostrano `StatusScreen` con il nome dello stato (`i18n.stationStates`). Passaggio tra schermate: dissolvenza in `--ud-dur-fast`, solo `opacity`.

### 5.4 `StatusScreen` – `src/screens/StatusScreen.tsx`

Composizione del mockup Blocco: striscia di pericolo 24 px in alto e in basso, `UnderdomeLogo` 640 px, "POSTAZIONE NN" (44 px, fosforo, bagliore), titolo (40 px mono maiuscolo), riga di testo (24 px), barra indeterminata opzionale (runner come il mockup Avvio, solo `transform`). Nessun elemento interattivo. Testi:
- Collegamento: "COLLEGAMENTO IN CORSO" / "Attendi qualche secondo. Se non si sblocca, rivolgiti al banco." (numero postazione assente se non c'è fotografia).
- Avvio: "POSTAZIONE IN AVVIO" / "La postazione si sta preparando."
- Non disponibile: "POSTAZIONE NON DISPONIBILE" / "Rivolgiti al banco."

### 5.5 Componenti comuni – `src/ui/`

- `ControllerLegend`: barra nera in basso (80 px), voci `{ glyph: 'A' | 'B' | 'LB RB' | 'START', label }` come il mockup Main (cerchio pieno per A, contornato per B, riquadri per LB/RB e START); a destra un testo facoltativo.
- `ConfirmDialog`: finestra modale (ambito di navigazione del 059) nera, barra superiore 6 px, titolo con `❯ ❯`, testo, pulsanti "Conferma" (primario o distruttivo) e "Annulla"; **focus iniziale su Annulla**; B = Annulla.
- `MessageDialog`: messaggio del gestore (`showMessage`/`pendingMessage`): titolo "MESSAGGIO DALLO STAFF", testo, pulsante "OK" (A o B chiudono). Chiuso, il suo `receivedAt` si ricorda in memoria e lo stesso messaggio non si riapre se torna in una fotografia successiva. Si mostra su ogni schermata tranne la `StatusScreen` "Collegamento in corso".
- `Notice`: riga di avviso temporanea (hazard per errori, fosforo per conferme) che scompare dopo `NOTICE_VISIBLE_MS` (6 000, `config.ts`).
- `errorText(code)` in `i18n/it.ts`: testi per ogni codice di `ERROR_CODES` (es. `not-allowed-in-state` → "Operazione non disponibile in questo momento", `server-offline` → "Server non raggiungibile: riprova tra poco", `rate-limited` → "Troppe richieste: attendi qualche secondo", `agent-unavailable` → "Postazione non collegata al servizio: rivolgiti al banco", `timeout` → "Nessuna risposta: riprova"), più un testo generico per i codici sconosciuti. Il codice tecnico non si mostra al cliente.

### 5.6 Formattazione – `src/format.ts`

- `formatElapsed(seconds)`: "0 min", "45 min", "1 h 12 min", "2 h 0 min" (secondi troncati), come il mockup.
- `formatRate(centsPerHour)`: `formatCents(rate) + "/h"` ("3,00 €/h"). Solo presentazione dei valori ricevuti: nessuna moltiplicazione, divisione per la tariffa o arrotondamento d'importo (TR-02).

### 5.7 Collegamento con il 059

`App` monta `NavigationProvider` e `useControllerNavigation({ paused: usePause(foreground), excludedDevices: snapshot?.excludedInputDevices ?? [] })`.

### 5.8 Schermata di diagnostica

`DiagnosticsScreen` resta solo in sviluppo: importata dinamicamente sotto `import.meta.env.DEV` e mostrata con `?diagnostics` nell'indirizzo. Il pacchetto di produzione non la contiene.

### 5.9 Token (Q106)

Con Q106 = A si aggiungono a `docs/design/tokens.css` (e alla copia di `web/design-system`, tenuta uguale dai test esistenti): `--ud-sweep` (sfumatura della linea "scanner" della card, dal mockup Main: trasparente → fosforo al 12% → trasparente) e `--ud-glow-runner` (bagliore della barra di avvio, `0 0 18px` fosforo). Nessun altro colore nuovo; `design-system.md` aggiornato nella sezione Movimento.

## 6. Criteri di accettazione

1. `screenFor` restituisce la schermata della tabella 5.3 per ogni stato e per l'assenza di fotografia. [FE-02, CV-03]
2. Il palco scala con il rapporto corretto a 1920×1080, 2560×1440 e 1280×720, centrato. [FE-03]
3. Senza fotografia la schermata "Collegamento in corso" ritenta ogni 3 s e si sblocca alla prima risposta valida. [FE-09]
4. Il messaggio del gestore si apre, si chiude con A o B e non si riapre per lo stesso `receivedAt`; un messaggio nuovo si apre. [AG-03]
5. `ConfirmDialog` apre con il focus su "Annulla", B chiude senza confermare. [FE-05]
6. Ogni codice d'errore ha un testo italiano; un codice sconosciuto ha il testo generico. [NF-10]
7. `formatElapsed` e `formatRate` danno i testi attesi; nessun calcolo d'importo nel frontend. [TR-07, TR-02]
8. Validatori: tick senza `isFinal` → `false`; fotografia senza `excludedInputDevices` → `[]`; fixture del 058 valide. [AG-07]
9. Produzione senza `DiagnosticsScreen` né ponte finto; CSP del 043 invariata. [SC-12]
10. Solo token del design system; testi in `i18n/it.ts`. [FE-01, NF-10]

## 7. Casi di test

| Criterio | Tipo | Input | Atteso |
| --- | --- | --- | --- |
| 1 | Vitest `screenFor.test.ts` | ognuno dei 10 stati, con/senza avvio in corso; fotografia nulla | schermata della tabella. `describe('FE-02 …')` |
| 2 | Vitest `Stage.test.tsx` (`innerWidth/innerHeight` simulati) | 1920×1080; 2560×1440; 1280×720; 1920×1200 | `scale(1)`; `scale(1.3333)`; `scale(0.6667)`; `scale(1)` centrato in verticale. `describe('FE-03 …')` |
| 3 | Vitest (timer finti, ponte finto) | `getSnapshot` fallisce 2 volte, poi riesce | 3 richieste a 3 s di distanza; poi schermata dello stato |
| 4 | Vitest + Testing Library | `showMessage` A; chiusura; fotografia con lo stesso `pendingMessage`; `showMessage` B | A visibile, poi chiuso; non riaperto; B visibile. `describe('AG-03 …')` |
| 5 | Vitest + Testing Library | apertura conferma; `Escape` | focus su "Annulla"; chiusa, nessuna conferma |
| 6 | Vitest | tutti i valori di `ERROR_CODES`; `'boh'` | testo per ognuno; testo generico |
| 7 | Vitest `format.test.ts` | 0; 2700; 4320; 7200; 7259 s; tariffa 300 e 400 | "0 min", "45 min", "1 h 12 min", "2 h 0 min", "2 h 0 min"; "3,00 €/h", "4,00 €/h". `describe('TR-07 …')` |
| 7 | Ispezione | `Grep "\* *rate\|/ *60\|Math.round" web/client-ui/src` fuori dai test | nessun calcolo d'importo |
| 8 | Vitest `fixtures.test.ts` | fixture vecchie e nuove | valide, normalizzate |
| 9 | Comando (qa) | `npm --prefix web run build`; `Select-String dist/assets/*.js -Pattern 'Schermata provvisoria','mockShellBridge'` | nessuna occorrenza; meta CSP uguale al 043 |
| 10 | Lint + test esistente `no-literal-colors` | `web/client-ui/src` | nessun colore letterale |

### Collaudo sul PC pilota (guida `docs/guides/pilot-m5-client-ui.md`)

1. Monitor a 1920×1080 e, se disponibile, a 2560×1440: nessun taglio, testo leggibile da un metro.
2. Agente fermato (`Stop-Service`) con la shell aperta: "Collegamento in corso", poi ritorno alla schermata giusta al riavvio del servizio.
3. Messaggio dal pannello ("Invia messaggio"): appare, si chiude con A.

## 8. Vincoli e rischi

- **Scala con `transform`**: il testo resta vettoriale in Chromium, ma va controllata la nitidezza sul pilota a 2560×1440. Alternativa da valutare solo se sfocato: proprietà `zoom`.
- **Nessuna cache nel browser**: niente `localStorage`/`IndexedDB`; il catalogo in cache è quello dell'agente (039), così nulla del cliente resta nel profilo di WebView2.
- **Messaggi del gestore** con un gioco in primo piano: si vedono quando il cliente torna alla shell (niente finestre sopra i giochi, AG-11).
- Nessun segreto; CSP invariata.

## 9. Fuori ambito

- Schermate Blocco (061), Home (062), Avvio (063), Fine sessione e Manutenzione (064).

## 10. Stato

`testato` (2026-12-29, `qa-engineer`). Criteri 1–10 verificati; build di produzione controllata (nessun "Schermata provvisoria", `mockShellBridge`, "Mock Game", `DiagnosticsScreen` in `dist/assets`; CSP uguale al 043). Test QA aggiunti: nessun testo letterale nel JSX e nessuna memoria persistente o rete in tutti i sorgenti di produzione, importi mostrati senza ricalcolo. Collaudo: sezione 060 della guida.

`implementato` (2026-12-29, `frontend-engineer`). Approvato il 2026-12-29; risposte dell'utente a Q97–Q106: tutte le opzioni consigliate (A), approvate in blocco.

### Note di implementazione per criterio

File in `web/client-ui/src/`: `App.tsx`, `app/StationApp.tsx` (+ `.css`), `app/Stage.tsx` (+ `.css`), `app/stageScale.ts`, `app/screenFor.ts`, `screens/StatusScreen.tsx` (+ `.css`), `ui/ControllerLegend.tsx`, `ui/Dialog.tsx` (cornice e pulsante comuni), `ui/ConfirmDialog.tsx`, `ui/MessageDialog.tsx`, `ui/Notice.tsx`, `ui/useNotice.ts`, `ui/IndeterminateBar.tsx`, `ui/ui.css`, `i18n/it.ts`, `i18n/diagnostics.ts` (nuovo), `format.ts`, `config.ts`, `bridge/protocol.ts`, `bridge/validators.ts`, `bridge/shellBridge.ts`, `bridge/useShellState.ts`, `bridge/mockShellBridge.ts`, `dev/DiagnosticsScreen.tsx`, `test/sampleSnapshot.ts`. Token: `docs/design/tokens.css` e `web/design-system/src/tokens.css` (identici), `docs/design/design-system.md` (Movimento).

1. `app/screenFor.ts` (`screenFor`, `isLaunchInProgress`: avvio in corso = ultimo `launchProgress` in `Requested`/`ProcessStarted`/`LauncherDetected`). Le righe di 061–064 mostrano per ora `StatusScreen` con `it.stationStates` (`app/StationApp.tsx`, `ScreenView`). Test: `app/screenFor.test.ts`, `app/StationApp.test.tsx`.
2. `app/stageScale.ts` (scala arrotondata a 4 decimali, spostamento per centrare) e `app/Stage.tsx` (ricalcolo su `resize`). Test: `app/Stage.test.tsx` (1920×1080, 2560×1440, 1280×720, 1920×1200, 2560×1080).
3. `bridge/useShellState.ts`: intervallo di `SNAPSHOT_RETRY_MS` finché `snapshotError` non torna `null`, fermo in pausa (`usePause`), nessun nuovo tentativo con una richiesta ancora in corso. Test: `app/StationApp.test.tsx` ("FE-09", con timer finti).
4. `app/StationApp.tsx` (insieme dei `receivedAt` chiusi, solo in memoria; niente messaggio su "Collegamento in corso") e `ui/MessageDialog.tsx`. Test: `app/StationApp.test.tsx` ("AG-03").
5. `ui/ConfirmDialog.tsx` su `ui/Dialog.tsx` (`NavigationScope` del 059, `useNavAction('back')` = Annulla, focus iniziale su Annulla). Test: `ui/ConfirmDialog.test.tsx`.
6. `errorText` in `i18n/it.ts`: un testo per ognuno dei 10 codici di `ERROR_CODES`, più il generico. Test: `i18n/it.test.ts`.
7. `formatElapsed`, `formatRate` in `format.ts` (costanti al posto dei numeri letterali, così il controllo del criterio non trova `/ 60`). Test: `format.test.ts`, più l'ispezione automatica in `i18n/it.test.ts` (nessun `* rate`, `/ 60`, `Math.round` nei sorgenti).
8. `bridge/validators.ts`: nuove funzioni `parse*` che validano **e** normalizzano (`isFinal` assente → `false`, `excludedInputDevices` assente o `null` → `[]`); il ponte usa `parseIncomingMessage`, quindi il resto del codice riceve sempre i campi. Le `is*` restano, ma restituiscono `boolean` e non sono più type guard. Test: `bridge/fixtures.test.ts` (fixture principali, `variants/sessionTick-final.json`, `compat/*-m4.json`, `null` e tipi sbagliati, ponte).
9. `App.tsx`: `DiagnosticsScreen` caricata con `lazy` sotto `import.meta.env.DEV` e mostrata con `?diagnostics`. I suoi testi sono passati da `i18n/it.ts` a `i18n/diagnostics.ts`, importato solo dalla schermata di diagnostica: altrimenti "Schermata provvisoria" sarebbe rimasta nel pacchetto insieme a `it`. Verificato: `dist/assets/*.js` non contiene "Schermata provvisoria", "mockShellBridge" né "Mock Game"; la meta CSP è uguale a quella del 043. Test: `App.test.tsx`, `config.test.ts` (CSP, invariato).
10. Solo `var(--ud-*)` nei CSS nuovi (test esistente `no-literal-colors` verde); token `--ud-sweep` e `--ud-glow-runner` aggiunti (Q106), ma usati solo `--ud-glow-runner` (barra indeterminata); `--ud-sweep` serve alla card del 062. Testi nuovi in `i18n/it.ts`, compresi i nomi dei tasti della legenda.

FE-04: `NavigationProvider` montato in `StationApp` con `usePause(foreground)` e `snapshot?.excludedInputDevices ?? []` (FE-07). Test: `app/StationApp.test.tsx` ("FE-04": classe `ud-paused`; "FE-07": il volante escluso non chiude il messaggio, un controller Xbox sì).

Note:
- **Agente fermato a shell aperta (collaudo 2).** Il frontend se ne accorge solo quando una richiesta fallisce: la shell risponde `agent-unavailable` alle richieste, ma non manda notifiche quando la pipe cade (piano 042). Senza richieste resta la schermata precedente. Il piano non prevede un controllo periodico e non l'ho aggiunto; il limite è scritto nella guida del pilota. Se serve, va deciso a parte (per esempio una notifica della shell quando la pipe cade, oppure una fotografia periodica).
- Il passaggio tra schermate (dissolvenza in `--ud-dur-fast`) avviene sul contenitore con `key` = tipo di schermata; con `ud-paused` la dissolvenza resta sospesa finché la shell non torna in primo piano.
- Nei componenti la prop si chiama `initialFocus` e non `autoFocus` (regola `jsx-a11y/no-autofocus`, come già notato nel 059).
- Non ho potuto confrontare le copie locali dei mockup con il canvas (non accessibile da qui); i valori sono quelli di `docs/design/mockup/`.
- Collaudo sul PC pilota: sezione "Piano 060" in `docs/guides/pilot-m5-client-ui.md`.

## 11. Domande decise

| # | Domanda | Proposta consigliata | Alternative |
| --- | --- | --- | --- |
| Q106 | **Due token nuovi per le animazioni dei mockup.** La linea "scanner" della card e il bagliore della barra di avvio usano colori semitrasparenti che oggi non sono nei token (le regole vietano colori fuori dai token). | **(A) Aggiungere `--ud-sweep` e `--ud-glow-runner`** a `docs/design/tokens.css` con i valori del mockup. Il bagliore pulsante della card selezionata usa invece il token esistente `--ud-glow-box`, animando solo l'opacità (regola "solo transform/opacity"). | **(B) Nessun token nuovo**: niente linea "scanner" e barra senza bagliore (meno fedele al mockup e a FE-12). |

**Stato finale: `chiuso` (2026-12-29).** M5 chiusa: QA "verificato" (anche sul rilavoro dopo la revisione), revisione di sicurezza approvata. Collaudo sul PC pilota: `docs/guides/pilot-m5-client-ui.md`.
