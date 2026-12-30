# 067 – `client-ui`: "Collegamento in corso" sull'avviso della shell e fotografia al ricollegamento

## 1. Obiettivo

Quando la shell manda `agentLinkChanged { connected: false }` (piano 066), il frontend mostra subito "Collegamento in corso", senza aspettare una richiesta fallita. Quando arriva `connected: true` chiede una nuova fotografia e torna alla schermata dello stato solo dopo averla ricevuta.

## 2. Requisiti

- Milestone: **M5**, casella 1 (schermate scelte dallo stato; correzione del 060, §10 "Agente fermato a shell aperta").
- **NF-04**: dopo un arresto o un crash dell'agente la postazione mostra lo stato giusto e si riallinea da sola.
- **FE-02** e **CV-03**: la schermata viene scelta dallo stato e non mostra uno stato vecchio.
- **AG-07**: elenco chiuso dei messaggi accettati, con validatore e fixture d'oro.
- **FE-04**: niente lavoro in pausa. I nuovi tentativi della fotografia restano fermi in pausa, come oggi.
- **NF-10**: nessun testo nuovo, si riusano quelli del 060.

## 3. Lato

**Postazione** (frontend): `web/client-ui/src/bridge/protocol.ts`, `bridge/validators.ts`, `bridge/shellBridge.ts`, `bridge/useShellState.ts`, `bridge/mockShellBridge.ts`, `app/screenFor.ts`, `app/StationApp.tsx` e i test vicini; `docs/guides/pilot-m5-client-ui.md`.

## 4. Implementatore

**`frontend-engineer`**. Dipendenze:
- dopo il **066**, che porta il contratto `AgentLinkChanged`, la fixture `tests/fixtures/shell-protocol/agentLinkChanged.json` e il comportamento della shell;
- dopo la chiusura dell'implementazione del **062**, in corso negli stessi file (`StationApp.tsx`, forse `screenFor.ts`). Si consiglia di farlo prima del 063 e del 064, così le loro schermate si appoggiano già sulla nuova regola.

## 5. Progettazione

### 5.1 Protocollo (`bridge/protocol.ts`)

```text
/** Stato della pipe shell↔agente, generato dalla shell (piano 066). */
export interface AgentLinkChangedMessage {
  type: 'agentLinkChanged';
  connected: boolean;
}

export type IncomingMessage = AgentToFrontendMessage | ShellInfoMessage | AgentLinkChangedMessage;
```

`AGENT_TO_FRONTEND_TYPES` resta invariato: il messaggio è "shell → frontend", come `shellInfo`.

### 5.2 Validatore (`bridge/validators.ts`)

- `isAgentLinkChangedMessage(x)`: oggetto con `type === 'agentLinkChanged'` e `connected` booleano. Se `connected` manca, è `null` o non è booleano, il messaggio si scarta (nessuna normalizzazione: senza il valore non si sa che cosa mostrare).
- `parseIncomingMessage` lo accetta e restituisce `{ type: 'agentLinkChanged', connected }` senza campi in più.

### 5.3 Ponte (`bridge/shellBridge.ts`)

- Come per `shellInfo`, il ponte tiene l'ultimo `agentLinkChanged` ricevuto e lo ripropone subito a chi si iscrive dopo, subito dopo l'eventuale `shellInfo`. La shell lo manda appena la pagina è caricata (066, `OnPageReady`), anche prima che React si iscriva (`main.tsx` crea il ponte prima del rendering).
- `createUnavailableBridge` resta invariato: nessun avviso, e il comportamento è quello di oggi (fotografia che fallisce con `agent-unavailable` e nuovo tentativo ogni 3 s).
- Ponte finto di sviluppo (`mockShellBridge.ts`): in `addEventListener`, dopo `shellInfo`, manda `{ type: 'agentLinkChanged', connected: true }`, come la shell vera con la pipe su. Nessun comando per simulare la caduta (fuori ambito).

### 5.4 Stato (`bridge/useShellState.ts`)

Nuovi campi di `ShellState`:

```text
/** Pipe shell↔agente secondo la shell: 'unknown' finché non arriva un avviso (shell vecchia o pagina appena aperta). */
agentLink: 'unknown' | 'up' | 'down';
/** Vero dalla caduta della pipe fino alla prima fotografia ricevuta dopo: lo stato in memoria potrebbe essere vecchio. */
resyncPending: boolean;
```

Valori iniziali: `agentLink: 'unknown'`, `resyncPending: false`.

Riduttore (`applyMessage`, `case 'agentLinkChanged'`):
- `connected: false` → `agentLink: 'down'`, `resyncPending: true`, `foreground: null`, `launch: null`. `snapshot` e `tick` restano.
  - `foreground: null` toglie la pausa: con l'agente giù non arriva nessun `foregroundChanged`, e la pagina riceve l'avviso solo quando la shell è visibile, perché la coda del 066 consegna alla ripresa. Altrimenti "Collegamento in corso" resterebbe senza animazione.
  - `launch: null` evita che, dopo la riconnessione, resti aperta la schermata Avvio di un avvio che l'agente ha perso. Il gioco eventualmente partito continua e l'agente lo riporta con il primo piano.
- `connected: true` → `agentLink: 'up'`; `resyncPending` invariato.

Azione `snapshot` (fotografia riuscita): in più `resyncPending: false`.

Effetti nel gestore di `bridge.subscribe` di `useShellState`:
- `connected: false` → `snapshotSeq.current += 1`, così una fotografia chiesta prima della caduta, se arrivasse, non verrebbe applicata.
- `connected: true` con `agentLink` precedente diverso da `'up'` (cioè `'down'` o `'unknown'`) → `void refresh()`, anche se c'è una richiesta in volo (che `snapshotSeq` rende vecchia). Il valore precedente si legge da un `useRef` aggiornato insieme allo stato, perché dentro il gestore di `subscribe` lo stato di React non è aggiornato. Un `connected: true` ripetuto con `agentLink` già `'up'` non fa nulla, così i doppioni del 066 sono innocui.
- Restano com'erano: fotografia al montaggio, nuova fotografia su `connectivityChanged` e `catalogChanged`, nuovo tentativo ogni `SNAPSHOT_RETRY_MS` dopo un errore (fermo in pausa). Alla riconnessione possono quindi partire due fotografie, una per `agentLinkChanged` e una per il `connectivityChanged` che l'agente manda dopo la stretta di mano; si applica solo l'ultima (`snapshotSeq`). Va bene così: il limite dell'agente è di 20 richieste al secondo.

### 5.5 Scelta della schermata (`app/screenFor.ts`, `app/StationApp.tsx`)

- Nuova firma: `screenFor(snapshot: StationSnapshot | null, launchInProgress: boolean, agentReachable: boolean): ScreenKind`. Se `agentReachable` è falso → `'connecting'`, prima di ogni altra regola. Il resto della tabella del 060 §5.3 non cambia.
- In `StationApp`: `agentReachable = shell.agentLink !== 'down' && !shell.resyncPending`. Con `'unknown'` (shell vecchia, o pagina appena aperta prima dell'avviso) vale la regola di oggi, basata sulla sola fotografia.
- `ScreenView`, caso `'connecting'`: `stationNumber = snapshot?.stationNumber ?? null` (**Q108 = A**, da confermare). Con Q108 = B resta `null`, come oggi. Titolo e testo restano `it.status.connectingTitle` e `it.status.connectingText`, con la barra indeterminata.
- Il messaggio del gestore resta nascosto su `'connecting'` (060). Le finestre di conferma e le altre parti della schermata precedente si smontano con il cambio di schermata: nessuna azione del cliente resta a metà sullo schermo.

### 5.6 Guida del pilota

`docs/guides/pilot-m5-client-ui.md`, sezione "Piano 060", passo 2: si toglie la nota sul limite ("se ne accorge solo alla prima richiesta") e si rimanda alla sezione "Piano 066/067" scritta dal 066. Lì si aggiunge il passo 5 di §7 (numero della postazione visibile, se Q108 = A).

## 6. Criteri di accettazione

1. La fixture `agentLinkChanged` passa da `parseIncomingMessage` e da `isIncomingMessage`; un `agentLinkChanged` senza `connected`, con `connected: null` o con `connected: "false"` si scarta. Il test di copertura delle fixture comprende `agentLinkChanged`, insieme a `shellInfo`, fra i messaggi shell → frontend. [AG-07]
2. Il ponte ripropone l'ultimo `agentLinkChanged` a chi si iscrive dopo, dopo l'eventuale `shellInfo`. [NF-04]
3. Con una fotografia valida (per esempio `SessionOpen`), `agentLinkChanged false` porta subito a "Collegamento in corso", senza richieste del cliente e senza timer. [NF-04, FE-02]
4. `agentLinkChanged true` dopo `false` manda subito un `getSnapshot`. Finché la fotografia non arriva resta "Collegamento in corso"; quando arriva, la schermata è quella del nuovo stato, non di quello vecchio. [NF-04, CV-03]
5. Se la fotografia dopo la riconnessione fallisce, resta "Collegamento in corso" e il nuovo tentativo ogni `SNAPSHOT_RETRY_MS` funziona come nel 060; alla prima risposta valida la schermata si sblocca. [NF-04]
6. Un `agentLinkChanged true` ripetuto con il collegamento già su non manda nuove richieste. `true` come primo avviso (`'unknown'` → `'up'`) ne manda una. [NF-03]
7. `false` toglie la pausa (`foreground: null`) e l'avvio in corso (`launch: null`); una fotografia chiesta prima della caduta e arrivata dopo non si applica. [FE-04, NF-04]
8. Senza nessun `agentLinkChanged` (shell vecchia o ponte "non disponibile") il comportamento è uguale al 060. [NF-04]
9. (Q108 = A) Su "Collegamento in corso" dopo una caduta si vede "POSTAZIONE NN" dall'ultima fotografia; all'avvio, senza fotografia, il numero non c'è. [NF-04, FE-01]
10. Nessun testo nuovo fuori da `i18n/it.ts` (non ne servono); solo token del design system; lint, `tsc --noEmit` e Vitest verdi; build di produzione senza ponte finto. [NF-10, FE-01, SC-12]

## 7. Casi di test

| Criterio | Tipo | Input | Atteso |
| --- | --- | --- | --- |
| 1 | Vitest `bridge/fixtures.test.ts` | fixture `agentLinkChanged`; varianti senza `connected`, con `null`, con `"false"`; elenco `known` con `'agentLinkChanged'` | accettata e normalizzata a `{type, connected}`; varianti scartate; copertura delle fixture verde. `describe('AG-07 …')` |
| 2 | Vitest `bridge/shellBridge.test.ts` (`createFakeWebView`) | `receive(shellInfo)`, `receive(agentLinkChanged false)`, poi `subscribe` | l'ascoltatore riceve `shellInfo` e poi `agentLinkChanged false`. `describe('NF-04 …')` |
| 3 | Vitest + Testing Library `app/StationApp.test.tsx` (ponte su webview finto) | fotografia `SessionOpen`, poi `receive({type:'agentLinkChanged',connected:false})`, nessun timer avanzato | `data-screen="connecting"`; nessun `getSnapshot` inviato dopo l'avviso. `describe('NF-04 …')` |
| 4 | stessa classe | dopo il caso 3: `receive(connected:true)` | un `getSnapshot` inviato subito; schermo ancora `connecting`; risposta con fotografia `Ready` → `data-screen="lock"` (non `home`) |
| 5 | stessa classe (timer finti) | dopo `connected:true` la risposta è `result Failed agent-unavailable`; si avanza di `SNAPSHOT_RETRY_MS`; la seconda risposta è una fotografia valida | `connecting`, secondo `getSnapshot` dopo 3 s, poi la schermata dello stato |
| 6 | Vitest `bridge/useShellState.test.tsx` | `connected:true` (primo avviso), poi `connected:true` ancora | due `getSnapshot` in totale contando quello del montaggio, nessuno per il secondo `true`. `describe('NF-03 …')` |
| 7 | Vitest `useShellState.test.tsx` (riduttore e hook) | `foregroundChanged` con gioco davanti, `launchProgress Requested`, poi `connected:false` | `foreground === null`, `launch === null`, `resyncPending === true`. `describe('FE-04 …')` |
| 7 | stessa classe | `getSnapshot` inviato e senza risposta; `connected:false`; poi arriva la risposta a quel `requestId` | fotografia non applicata (`resyncPending` resta `true`) |
| 8 | Vitest (test esistenti del 060 e del 043) | nessun `agentLinkChanged` | invariati e verdi; `screenFor(null, false, true) === 'connecting'` |
| 8 | Vitest `app/screenFor.test.ts` | i 10 stati con `agentReachable = false`; gli stessi con `true` | sempre `'connecting'`; tabella del 060 |
| 9 | Vitest `StationApp.test.tsx` (Q108 = A) | fotografia con `stationNumber: 7`, poi `connected:false`; montaggio senza fotografia | testo "POSTAZIONE 07" (formato del 060) presente; assente |
| 10 | Comandi (qa) | `npm --prefix web run lint`, `npm --prefix web test`, `npm --prefix web run build`; `Select-String dist/assets/*.js -Pattern 'mockShellBridge'` | verdi; nessuna occorrenza |

### Collaudo sul PC pilota (con il 066, guida `docs/guides/pilot-m5-client-ui.md`)

1–4. Passi del 066, §7: caduta e ritorno con la shell ferma su Blocco o Home, con un gioco aperto e con la shell riavviata.
5. (Q108 = A) Durante "Collegamento in corso" dopo `Stop-Service` si legge il numero della postazione; dopo il riavvio della postazione, senza agente, il numero non c'è.

## 8. Vincoli e rischi

- **Anticheat e privilegi.** Solo codice web nel WebView2: nessuna API di sistema, nessun dato nuovo inviato all'agente.
- **Nessuna cache nel browser** (060 §8): lo stato del collegamento resta in memoria, niente `localStorage`.
- **Conflitti con il 062.** `StationApp.tsx` e i test vicini li sta modificando ora `frontend-engineer` per il 062. Questo piano parte solo a 062 implementato, e la firma nuova di `screenFor` va applicata anche ai suoi richiami eventualmente aggiunti dal 062.
- **Doppia fotografia alla riconnessione** (§5.4): accettata, perché `snapshotSeq` applica solo l'ultima.
- **Cadute brevi**: "Collegamento in corso" lampeggia per un istante (066 §8). Nessun ritardo: l'utente ha chiesto l'avviso immediato.
- **Pausa**: con la shell sospesa l'avviso arriva solo alla ripresa (coda del 066). Durante il gioco il frontend non fa nulla, come vuole FE-04.
- **Da verificare sul pilota**: §7.

## 9. Fuori ambito

- Comportamento della shell (piano 066).
- Annullare subito le richieste in volo alla caduta: scadono con `timeout` come oggi.
- Simulare la caduta della pipe con il ponte finto di sviluppo o con la schermata di diagnostica.
- Schermate Home, Avvio, Fine sessione e Manutenzione (062–064).

## 10. Stato

`testato` (2026-12-29, `qa-engineer`). Criteri 1–10 e decisione del ritardo verificati. Test QA: sequenza reale della shell all'avvio (`shellInfo` + `agentLinkChanged false` prima del rendering, poi `true` e fotografia) e finestra "Termina sessione" smontata alla caduta senza `endSession`. Collaudo: sezione 066 della guida, passo 6.

`implementato` (2026-12-29, `frontend-engineer`). Approvato il 2026-12-29. Risposte dell'utente: Q108 = A ("POSTAZIONE NN" dall'ultima fotografia, se c'è). Decisione aggiuntiva dell'utente: "Collegamento in corso" compare solo se la caduta dura più di circa 1 s; il ritardo sta in `config.ts` (per esempio `AGENT_LINK_DOWN_GRACE_MS = 1000`). Durante il ritardo le azioni del cliente restano bloccate, e il ricollegamento entro il ritardo non mostra nulla. Aggiungere i casi di test con timer finti.

### Note di implementazione per criterio

File in `web/client-ui/src/`: `bridge/protocol.ts` (`AgentLinkChangedMessage`), `bridge/validators.ts` (`isAgentLinkChangedMessage`, `parseIncomingMessage`), `bridge/shellBridge.ts` (riproposta dell'ultimo avviso), `bridge/mockShellBridge.ts` (`connected: true` dopo `shellInfo`), `bridge/useShellState.ts` (`agentLink`, `resyncPending`, effetti nel gestore), `app/screenFor.ts` (terzo parametro `agentReachable`), `app/StationApp.tsx`, `app/useGrace.ts` (nuovo), `app/launchState.ts` (vedi sotto), `config.ts` (`AGENT_LINK_DOWN_GRACE_MS = 1_000`); test `bridge/fixtures.test.ts`, `bridge/shellBridge.test.ts`, `bridge/useShellState.test.tsx`, `app/screenFor.test.ts`, `app/StationApp.test.tsx`, `screens/home/HomeScreen.test.tsx`. Guida: sezione 060 passo 2 (tolta la nota "Limite noto", rimando alla sezione 066) e passo 6 nella sezione 066.

1. Validatore senza normalizzazione di `connected`; `agentLinkChanged` aggiunto all'elenco `known` della copertura delle fixture. Test: `fixtures.test.ts` ("AG-07 agentLinkChanged…").
2. `shellBridge.ts`: ultimo `agentLinkChanged` riproposto dopo l'eventuale `shellInfo`. Test: `shellBridge.test.ts` ("NF-04…").
3. `false` → `agentLink: 'down'`, `resyncPending: true`; `StationApp`: `agentReachable = agentLink !== 'down' && !resyncPending` → "Collegamento in corso" (dopo il ritardo, punto 11). Nessuna richiesta inviata. Test: `StationApp.test.tsx` ("caduta…").
4. `true` con `agentLink` precedente diverso da `'up'` → `refresh()` subito; la schermata resta di collegamento fino alla fotografia (`resyncPending`). Test: "ritorno…" (fotografia `Ready` → `lock`).
5. Ritentativi del 060 invariati. Test: "fotografia dopo il ritorno fallita…".
6. `agentLinkRef` nel gestore: `true` ripetuto non chiede nulla; `'unknown'` → `'up'` chiede una fotografia. Test: `useShellState.test.tsx` ("true come primo avviso…").
7. `false` azzera `foreground` e `launch` e fa avanzare `snapshotSeq`. Test: `useShellState.test.tsx` (due casi).
8. Senza avvisi `agentLink` resta `'unknown'` e vale la regola del 060: test del 060 e del 043 invariati e verdi; `screenFor(null, false, true) === 'connecting'` (`screenFor.test.ts`).
9. Q108 = A: `stationNumber = snapshot?.stationNumber ?? null` nel caso `connecting`. Test: "POSTAZIONE 07" dopo la caduta; nessun numero all'avvio.
10. Nessun testo nuovo; lint, `tsc`, Vitest e build verdi; `dist/assets/*.js` senza `mockShellBridge`.
11. **Ritardo (decisione dell'utente).** `useGrace(!agentReachable, AGENT_LINK_DOWN_GRACE_MS)`: finché non scade, `screenFor` riceve `agentReachable = true` (resta la schermata di prima) e `NavigationProvider` riceve `paused = true`, quindi controller, tastiera, mouse e suoni non fanno nulla (blocco delle azioni); un ricollegamento con fotografia entro il ritardo non mostra nulla. Scaduto il ritardo compare "Collegamento in corso" e la pausa si toglie (la barra resta animata). Test con timer finti: "caduta…" (nessun cambio a 999 ms, cambio a 1000 ms, `ud-paused` durante il ritardo), "durante il ritardo le azioni…" (Invio non invia `requestAccess`), "ricollegamento entro il ritardo…".

Scostamenti e note:
- `app/launchState.ts` e `app/useGrace.ts` non sono nell'elenco del par. 3. Lo stato dell'avvio della schermata Avvio è quello del 062 (`useLaunchState`), non il `launch` di `useShellState`: per avere l'effetto del par. 5.4 ("niente schermata Avvio di un avvio perso") anche `useLaunchState` si chiude su `agentLinkChanged false`. Test: `HomeScreen.test.tsx` ("pipe verso l'agente caduta…").
- Il blocco delle azioni durante il ritardo usa la pausa del 059: per al massimo 1 s anche le animazioni CSS restano ferme (`ud-paused`) e alla ripresa un tasto del controller già premuto non conta finché non viene rilasciato.
- Se la schermata di prima era l'Avvio, con la caduta l'avvio si chiude subito, quindi durante il ritardo si vede la Home (bloccata) invece dell'Avvio.
- Il par. 8 ("Nessun ritardo") è superato dalla decisione dell'utente del par. 10.

## 11. Domande decise

| # | Domanda | Proposta consigliata | Alternative |
| --- | --- | --- | --- |
| Q108 | **Numero della postazione su "Collegamento in corso" dopo una caduta.** Il 060 non mostra il numero sulla schermata di collegamento, perché all'avvio non c'è ancora la fotografia. Dopo una caduta, invece, l'ultima fotografia c'è. | **(A) Mostrare "POSTAZIONE NN" dall'ultima fotografia**, se c'è; senza fotografia, come all'avvio, niente numero. Aiuta il banco a capire quale postazione ha il problema. | **(B) Mai il numero**, come oggi. |

**Stato finale: `chiuso` (2026-12-29).** M5 chiusa: QA "verificato" (anche sul rilavoro dopo la revisione), revisione di sicurezza approvata. Collaudo sul PC pilota: `docs/guides/pilot-m5-client-ui.md`.
