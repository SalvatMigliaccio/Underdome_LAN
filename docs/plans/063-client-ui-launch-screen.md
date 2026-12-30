# 063 – `client-ui`: schermata di avvio del gioco

## 1. Obiettivo

Realizzare la schermata Avvio del mockup `docs/design/mockup/Avvio.dc.html`: nome del gioco, barra di caricamento animata, tre passaggi guidati da `launchProgress` (apertura del launcher, controllo aggiornamenti, avvio del gioco), "Il tempo non è ancora partito" e gestione di tempo scaduto ed errori.

## 2. Requisiti

- Milestone: **M5**, caselle 1 e 4.
- Tabella delle schermate (Avvio), **TR-03** (il tempo parte quando il gioco si apre, non prima), **TR-07** (il cliente vede che il tempo non è partito), **D-07**, **AG-07**, **FE-04** (pausa quando il gioco va in primo piano), **FE-05**, **NF-10**.

## 3. Lato

**Postazione** (frontend): `web/client-ui/src/screens/launch/` (`LaunchScreen.tsx`, `launchSteps.ts`, CSS e test), `src/app/launchState.ts` (dal 062), `i18n/it.ts`.

## 4. Implementatore

**`frontend-engineer`**. Dopo **062**.

## 5. Progettazione

### 5.1 Stato dell'avvio (`launchState`)

- Aperto dal 062 con la voce (`Game`) dopo `launchItem` accettato: `{ item, startedAt, lastStep: 'Requested', errorCode: null }`.
- Aggiornato solo dai `launchProgress` con lo stesso `catalogItemId`; gli altri si ignorano.
- Chiuso quando: il cliente sceglie "Torna alla home" (Q101); dopo `GameDetected` la shell perde il primo piano e poi lo riprende (il cliente torna dal gioco → Home); lo stato della postazione esce da `SessionOpen`/`InGame`; un nuovo avvio lo sostituisce. Un riavvio della shell lo perde (si torna alla Home): accettato.

### 5.2 Passaggi – `launchSteps.ts` (funzione pura)

`stepsFor(launcher, lastStep, seen: Set<LaunchStep>)` → elenco di passaggi con stato `done | active | waiting`:

| Passaggio | `waiting` | `active` | `done` |
| --- | --- | --- | --- |
| 1 · "Apertura di {launcher}" ("Apertura del gioco" con launcher `None`) | — | `Requested`, `ProcessStarted` | `LauncherDetected` o `GameDetected` (con `None`: `ProcessStarted`) |
| 2 · "Controllo aggiornamenti del launcher" (assente con `None`) | prima di `LauncherDetected` | dopo `LauncherDetected` | `GameDetected` |
| 3 · "Avvio del gioco" | prima del 2 completato | — (resta `waiting` finché il gioco non compare) | `GameDetected` |

Etichette di stato: "FATTO" (fosforo), "IN CORSO" (giallo), "IN ATTESA" (muted). Il passaggio 2 è un'indicazione: l'agente non sa se il launcher sta aggiornando, sa solo che il launcher è aperto e il gioco non ancora.

### 5.3 Layout (dal mockup)

- Striscia di pericolo 16 px; in alto "NN · {LAUNCHER}" (26 px muted) e nome del gioco (120 px fosforo con bagliore; oltre 16 caratteri 80 px, al massimo 2 righe) con ingresso `rise` (opacità + `translateY`, 500 ms una volta).
- Barra 900 px: "❯ AVVIO IN CORSO_" (cursore lampeggiante) e "può richiedere fino a un minuto"; barra indeterminata con runner (`translateX`, 1,4 s, `--ud-glow-runner`).
- Riquadro nero con i passaggi (26 px mono).
- Testi sotto (22 px muted): "**Il tempo non è ancora partito:** parte quando il gioco si apre." (prima parte in giallo); "Se il launcher chiede di accedere, usa il tuo account: a fine sessione viene scollegato e cancellato dalla postazione."
- Legenda in basso: "B Torna alla home" (Q101) a sinistra, "POSTAZIONE NN" a destra.

### 5.4 Esiti

- `GameDetected` o `tick.timeStarted` che diventa vero: tutti i passaggi "FATTO", titolo della barra "❯ GIOCO AVVIATO", testo "Il tempo è partito." (giallo), runner fermo. Poco dopo il gioco va in primo piano e la shell si sospende (FE-04).
- `TimedOut`: runner fermo, riquadro hazard "Il gioco non si è ancora aperto." + "Se il launcher chiede di accedere o di aggiornare, completa l'operazione: il tempo parte solo quando il gioco si apre." La schermata resta: l'agente continua a riconoscere il gioco (piano 044) e un `GameDetected` successivo vale ancora.
- `Failed`: titolo "AVVIO NON RIUSCITO", `errorText(errorCode)`; pulsanti "Riprova" (A → nuovo `launchItem` della stessa voce) e "Torna alla home" (B).
- B in qualunque momento → chiude lo stato dell'avvio e torna alla Home, senza chiudere il launcher né il gioco (Q101 = A).

## 6. Criteri di accettazione

1. Dopo l'avvio di un gioco si vede la schermata con numero, launcher e nome; "Il tempo non è ancora partito" è visibile finché il tempo non parte. [TR-03, TR-07, D-07]
2. I passaggi seguono la tabella 5.2 per Steam/Epic/Riot/Battle.net e per launcher `None`. [TR-03]
3. `launchProgress` di altre voci non cambia la schermata. [AG-07]
4. `GameDetected` (o tick con tempo partito) mostra "Gioco avviato" e "Il tempo è partito"; quando la shell torna in primo piano si vede la Home. [TR-03, FE-04]
5. `TimedOut` mostra l'avviso e un `GameDetected` successivo completa i passaggi. [TR-03]
6. `Failed` mostra il testo tradotto; A riprova (nuovo `launchItem`), B torna alla Home. [NF-10, AG-07]
7. B torna alla Home senza inviare `closeItem`. [Q101]
8. Animazioni ferme in pausa e con movimento ridotto; solo token. [FE-04, FE-01]

## 7. Casi di test

| Criterio | Tipo | Input | Atteso |
| --- | --- | --- | --- |
| 1 | Vitest + Testing Library | avvio di "Fortnite" (Epic, numero 01) accettato | "01 · EPIC GAMES", "FORTNITE", "Il tempo non è ancora partito". `describe('TR-03 …')` |
| 2 | Vitest `launchSteps.test.ts` | Epic: `Requested`; `ProcessStarted`; `LauncherDetected`; `GameDetected` | (active, waiting, waiting); uguale; (done, active, waiting); (done, done, done) |
| 2 | Vitest | launcher `None`: `ProcessStarted`; `GameDetected` | 2 passaggi: (done, waiting); (done, done) |
| 3 | Vitest | `launchProgress` con un altro id | schermata invariata |
| 4 | Vitest | `GameDetected`; poi `foregroundChanged {shellInForeground:false, gameInForeground:true}`; poi `{shellInForeground:true}` | "GIOCO AVVIATO", "Il tempo è partito"; poi Home |
| 4 | Vitest | nessun `GameDetected` ma `sessionTick { timeStarted: true }` | "Il tempo è partito" |
| 5 | Vitest | `TimedOut`, poi `GameDetected` | avviso visibile; poi passaggi tutti fatti |
| 6 | Vitest (ponte finto) | `Failed / launch-failed`; A; B | "Avvio non riuscito"; secondo `launchItem` stesso id; Home |
| 7 | Vitest | `Escape` durante `LauncherDetected` | Home; nessun `closeItem` inviato. `describe('Q101 …')` |
| 8 | Vitest + lint | `ud-paused`; CSS | animazioni ferme; nessun colore letterale |

### Collaudo sul PC pilota (guida `docs/guides/pilot-m5-client-ui.md`)

1. Fortnite (Epic), League of Legends (Riot), Warzone (Battle.net), Rocket League: passaggi coerenti con quello che succede a schermo; tempo partito solo all'apertura del gioco (confronto col pannello).
2. Launcher che chiede l'accesso: "Il gioco non si è ancora aperto" dopo il tempo massimo, poi tempo partito all'apertura del gioco.
3. B durante l'avvio: Home; il launcher resta aperto; il tempo parte comunque se il gioco si apre.

## 8. Vincoli e rischi

- **TR-03**: il frontend non fa mai partire il tempo; mostra solo ciò che arriva dall'agente (`GameDetected`, `timeStarted`).
- Il passaggio "Controllo aggiornamenti" è un'indicazione, non una misura: il testo non promette percentuali.
- Con il gioco in primo piano la shell è sospesa (042): eventuali messaggi arrivano alla ripresa.

## 9. Fuori ambito

- Chiusura del gioco dall'interfaccia (M8, menu sopra il gioco). Percentuale di aggiornamento del launcher.

## 10. Stato

`testato` (2026-12-29, `qa-engineer`). Criteri 1–8 verificati con `LaunchScreen.test.tsx`, `launchSteps.test.ts`, `launchState.test.ts`. Resta da confermare con l'utente lo scostamento (b) (tempo già partito all'apertura dell'avvio): non è un difetto. Collaudo: sezione 063 della guida.

`approvato` (2026-12-29). Risposte dell'utente a Q97–Q106: tutte le opzioni consigliate (A), approvate in blocco.

`implementato` (2026-12-29, `frontend-engineer`). Test scritti prima del codice. In `web/`: `npm test` (client-ui 281, design-system 90, panel 245), `npm run build`, `npx eslint .`, `npx prettier --check .` puliti.

Note per criterio:

1. `web/client-ui/src/screens/launch/LaunchScreen.tsx`, agganciata in `src/app/StationApp.tsx` per `kind === 'launch'`. Il numero è quello della card nella sezione GIOCHI (`catalogSections`/`cardNumber`), il nome è in maiuscolo, i testi stanno in `it.launch`. Test `describe('TR-03 schermata di avvio')` in `LaunchScreen.test.tsx`.
2. `src/screens/launch/launchSteps.ts` (`stepsFor`). Test in `launchSteps.test.ts` per Steam, Epic, Riot, BattleNet e `None`, più TimedOut e Failed. Test montati: "LauncherDetected" e "launcher None".
3. Il filtro per `catalogItemId` sta in `launchReducer` (062). Test `describe('AG-07 launchProgress di altre voci')`.
4. "Gioco avviato" con `GameDetected` o con `tick.timeStarted` che diventa vero. La chiusura al ritorno dal gioco sta in `src/app/launchState.ts`: nuova azione `foreground` e campi `shellAway`/`awayAfterGame`. Si chiude quando la shell riprende il primo piano dopo averlo perso con il gioco già riconosciuto, anche se `GameDetected` è arrivato con la shell già in secondo piano. Test in `launchState.test.ts` e `describe('TR-03 / FE-04 gioco avviato')`.
5. Riquadro "Il gioco non si è ancora aperto."; un `GameDetected` successivo completa i passaggi. Test `describe('TR-03 tempo massimo scaduto')`.
6. Con "AVVIO NON RIUSCITO" il testo viene da `errorText(errorCode)`. "Riprova" (A, a fuoco) manda un nuovo `launchItem` e, se accettato, riapre lo stato dell'avvio con `start`. Se è rifiutato compare un avviso tradotto e la schermata resta. "Torna alla home" (B) chiude. Test `describe('NF-10 / AG-07 avvio non riuscito')`.
7. `useNavAction('back', onClose)` e la voce cliccabile "B Torna alla home" della legenda: chiudono solo lo stato dell'avvio, nessun `closeItem`. Test `describe('Q101 …')`.
8. `LaunchScreen.css`: solo token. Il controllo `no-literal-colors` del design-system copre già client-ui. I keyframe usano solo `transform`/`opacity` e con `prefers-reduced-motion` l'ingresso e il cursore sono spenti, mentre il runner era già gestito in `ui.css`. La pausa usa la regola globale `ud-paused` del 059. Il runner è fermo con TimedOut/Failed e pieno con "Gioco avviato". Test `describe('FE-04 / FE-01 animazioni')` e `ud-paused` nel test di `GameDetected`.

Scostamenti:
- (a) `LaunchState` ha tre campi in più (`seen`, `shellAway`, `awayAfterGame`) e un'azione `foreground`. Per questo è cambiata l'aspettativa `toEqual` del test esistente di `launchState.test.ts` sullo stato iniziale.
- (b) Il piano non trattava il caso del tempo già partito all'apertura dell'avvio (secondo gioco della sessione). Lì "Il tempo non è ancora partito" sarebbe falso (TR-07). Il frontend ricorda `timeStarted` all'apertura della schermata: se era già vero non mostra la riga, e "Gioco avviato" arriva solo con `GameDetected`. Nessun testo nuovo. Da confermare con l'utente.
- (c) Nomi dei launcher con maiuscole e minuscole per il passaggio 1 ("Apertura di Epic Games"): nuovo `it.launcherNames`.
- (d) Nell'errore i pulsanti "Riprova"/"Torna alla home" usano lo stile `ud-dialog__button` già esistente e stanno nel riquadro hazard. Il titolo "AVVIO NON RIUSCITO" prende il posto di quello della barra.

Guida: `docs/guides/pilot-m5-client-ui.md`, sezione "Piano 063".

## 11. Domande decise

| # | Domanda | Proposta consigliata | Alternative |
| --- | --- | --- | --- |
| Q101 | **Cosa fa B nella schermata Avvio?** Il mockup dice "Annulla e torna alla home". | **(A) Torna alla home senza chiudere nulla**: il launcher resta aperto (chiuderlo durante un aggiornamento può rovinarlo), il tempo parte comunque se il gioco si apre; la scritta diventa "Torna alla home". | **(B) Annulla davvero**: chiude il gioco (`closeItem`) e torna alla home; il launcher, che non è la stessa voce, resta comunque aperto. **(C) Come il mockup**, "Annulla e torna alla home" con il comportamento di A (scritta fuorviante). |

**Stato finale: `chiuso` (2026-12-29).** M5 chiusa: QA "verificato" (anche sul rilavoro dopo la revisione), revisione di sicurezza approvata. Collaudo sul PC pilota: `docs/guides/pilot-m5-client-ui.md`.
