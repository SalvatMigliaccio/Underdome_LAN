# 061 – `client-ui`: schermata di blocco con richiesta di accesso

## 1. Obiettivo

Realizzare la schermata Blocco del mockup `docs/design/mockup/Blocco.dc.html`: logo, numero della postazione, "Richiedi accesso" con il controller o col mouse, stato della richiesta (inviata, rifiutata, scaduta), tariffa, minimo e "Il tempo parte con il primo gioco".

## 2. Requisiti

- Milestone: **M5**, caselle 1 e 4.
- **CV-03** (la richiesta scade e la postazione lo mostra), **D-08** (la sessione la apre il cliente con la richiesta o il gestore), **TR-07** (prima del primo gioco "Il tempo parte con il primo gioco"), **TR-01**/**PN-12** (tariffa della postazione mostrata dal valore ricevuto), **FE-05**, **FE-06**, **FE-01**, **NF-10**.

## 3. Lato

**Postazione** (frontend): `web/client-ui/src/screens/LockScreen.tsx` (+ `.css`, `.test.tsx`), `i18n/it.ts`.

## 4. Implementatore

**`frontend-engineer`**. Dopo **060**.

## 5. Progettazione

### 5.1 Layout (dal mockup Blocco, 1920×1080)

Striscia di pericolo 24 px in alto e in basso; al centro, in colonna con spazio 40 px: `UnderdomeLogo` 640 px, "POSTAZIONE NN" (numero a due cifre, 44 px, fosforo con bagliore, spaziatura 6 px), riquadro d'azione (5.2), riga informativa (24 px mono, muted, separatori `|` in `--ud-green-dim` decorativi e `aria-hidden`); barra nera in basso 64 px con "Premi A sul controller oppure clicca per chiedere l'accesso".

Riga informativa: `formatRate(snapshot.rateCentsPerHour)` | "Minimo {snapshot.minimumMinutes} minuti" | "Il tempo parte con il primo gioco". Valori dalla fotografia, mai costanti (NF-09).

### 5.2 Stati del riquadro d'azione

Lo stato visibile si ricava da `snapshot.state`, `accessStatus` e da un esito locale:

| Condizione | Riquadro |
| --- | --- |
| `Ready`, `accessStatus` `None`/`Cancelled`/`Accepted` | Pulsante "❯ RICHIEDI ACCESSO ❮" (nero, bordo 3 px fosforo, `--ud-glow-box`, cerchio "A"), con il focus |
| `AccessRequested` o `accessStatus = Pending` | Riquadro bordo giallo: "RICHIESTA INVIATA", "Attendi: il gestore sta sbloccando la postazione", pulsante "(B) Annulla richiesta" (B o clic → `cancelAccessRequest`) |
| `accessStatus = Rejected` | Riquadro bordo hazard: "RICHIESTA RIFIUTATA", "Rivolgiti al banco"; pulsante "Richiedi di nuovo" con il focus. Torna allo stato iniziale dopo `ACCESS_OUTCOME_VISIBLE_MS` (10 000, `config.ts`) |
| `accessStatus = Expired` | Come sopra: "RICHIESTA SCADUTA", "Il gestore non ha risposto in tempo: riprova o rivolgiti al banco". Nessun numero di minuti nel testo (la durata è un'impostazione del server) |
| `snapshot.serverOnline = false` e nessuna richiesta in corso | Pulsante disattivato (`aria-disabled`, resta focalizzabile ma A non invia), riga hazard "Server non raggiungibile: attendi qualche secondo o rivolgiti al banco" |

- A sul pulsante → `requestAccess()`; durante l'attesa della risposta il pulsante è occupato (un solo invio). Esito `Rejected`/`Failed` → `Notice` con `errorText(code)`; esito `Accepted` → il riquadro passa a "Richiesta inviata" alla notifica `accessRequestChanged` (o subito, se la notifica è già arrivata).
- `accessStatus = Accepted`: lo stato passa a `SessionOpen` e il 060 mostra la Home; nessun riquadro dedicato.

### 5.3 Animazioni

- Pulsante a fuoco: bagliore pulsante 1,6 s animando l'opacità di uno pseudo-elemento con `--ud-glow-box`; riquadro "Richiesta inviata": puntini o cursore lampeggiante come il mockup Avvio (`opacity`). Fermi con `ud-paused` e con `prefers-reduced-motion`.

## 6. Criteri di accettazione

1. Con la postazione `Ready` la schermata mostra logo, "POSTAZIONE 04", "RICHIEDI ACCESSO" con il focus, tariffa e minimo dalla fotografia e "Il tempo parte con il primo gioco". [TR-07, TR-01, NF-09]
2. A (o clic, o Invio) invia una sola `requestAccess`, anche premendo più volte durante l'attesa. [D-08, FE-05, FE-06]
3. Con richiesta in corso si vede "RICHIESTA INVIATA"; B (o clic, o Esc) invia `cancelAccessRequest`. [CV-03]
4. `Rejected` ed `Expired` mostrano il proprio testo, poi tornano allo stato iniziale dopo 10 s, o subito con "Richiedi di nuovo". [CV-03]
5. Con il server non raggiungibile il pulsante non invia nulla e si vede l'avviso. [AG-02]
6. Un esito negativo dell'agente mostra il testo tradotto, mai il codice. [NF-10]
7. Il layout rispetta il mockup (misure 5.1) e usa solo token. [FE-01]

## 7. Casi di test

| Criterio | Tipo | Input | Atteso |
| --- | --- | --- | --- |
| 1 | Vitest + Testing Library | fotografia `Ready`, n. 4, tariffa 300, minimo 30 | testi "POSTAZIONE 04", "3,00 €/h", "Minimo 30 minuti", "Il tempo parte con il primo gioco"; pulsante con focus. `describe('TR-07 …')` |
| 1 | Vitest | tariffa 400, minimo 45 | "4,00 €/h", "Minimo 45 minuti" |
| 2 | Vitest (ponte finto con risposta ritardata) | 3 `confirm` di fila | 1 `requestAccess` inviato. `describe('CV-03 …')` |
| 3 | Vitest | `accessRequestChanged Pending`; `Escape` | "RICHIESTA INVIATA"; `cancelAccessRequest` inviato |
| 3 | Vitest | fotografia `AccessRequested` con `accessRequest: 'None'` | "RICHIESTA INVIATA" |
| 4 | Vitest (timer finti) | `accessRequestChanged Expired`; 10 s | "RICHIESTA SCADUTA"; poi "RICHIEDI ACCESSO" |
| 4 | Vitest | `Rejected`, poi A su "Richiedi di nuovo" | nuova `requestAccess` |
| 5 | Vitest | `connectivityChanged false`; `confirm` | avviso visibile, nessun messaggio inviato |
| 6 | Vitest | risposta `Rejected` / `rate-limited` | "Troppe richieste: attendi qualche secondo"; nessun "rate-limited" nel DOM |
| 7 | Lint + ispezione | CSS della schermata | solo `var(--ud-…)`; misure del mockup |

### Collaudo sul PC pilota (guida `docs/guides/pilot-m5-client-ui.md`)

1. Richiesta col controller: il tablet suona (PN-02); accettazione → Home entro 2 s (NF-02, misura indicativa).
2. Rifiuto dal pannello → "RICHIESTA RIFIUTATA"; nessuna risposta per il tempo di scadenza → "RICHIESTA SCADUTA" (CV-03).
3. Annullamento con B → il tablet toglie la richiesta.
4. Cavo di rete staccato → avviso "Server non raggiungibile".

## 8. Vincoli e rischi

- Il numero di minuti di scadenza non arriva alla postazione: il testo non lo cita (nessun valore nel codice, NF-09).
- Nessun dato del cliente sulla schermata; anticheat: nessun impatto.

## 9. Fuori ambito

- Accesso con PIN o tessera (fuori MVP). Tastiera a schermo (D-09).

## 10. Stato

`testato` (2026-12-29, `qa-engineer`). Criteri 1–7 verificati con `LockScreen.test.tsx`. Collaudo: sezione 061 della guida.

`implementato` (2026-12-29, `frontend-engineer`). Approvato il 2026-12-29; risposte dell'utente a Q97–Q106: tutte le opzioni consigliate (A), approvate in blocco.

### Note di implementazione per criterio

File: `web/client-ui/src/screens/LockScreen.tsx`, `LockScreen.css`, `LockScreen.test.tsx`; `i18n/it.ts` (sezione `lock`); `config.ts` (`ACCESS_OUTCOME_VISIBLE_MS = 10_000`, previsto dal par. 5.2); `app/StationApp.tsx` (riga `lock` di `ScreenView` → `LockScreen`, con `accessStatus` e `actions` di `useShellState`); `app/StationApp.test.tsx` (il test del segnaposto ora usa `Cleaning`, perché `Ready` mostra il Blocco). I file fuori dal par. 3 sono solo il collegamento con il 060 e la costante del par. 5.2.

1. `LockScreen.tsx`: logo, `it.stationLabel`, pulsante `lock-request` con `autoFocus`; riga informativa con `formatRate(rateCentsPerHour)` e `it.lock.minimum(minimumMinutes)` dalla fotografia. Test: "TR-07 / TR-01" (300/30 e 400/45, focus e `data-focused`).
2. Un solo invio: guardia con `useRef` (vale anche per più conferme nello stesso istante) più `aria-busy` finché la risposta non arriva. Test: "tre conferme di fila…", "anche il clic…".
3. Pannello `pending` quando `state = AccessRequested` oppure `accessStatus = Pending`; `PendingBox` registra `useNavAction('back')` = `cancelAccessRequest`, e il pulsante "(B) Annulla richiesta" prende il focus. Test: Esc, clic, fotografia `AccessRequested` con `None`.
4. Esito `Rejected`/`Expired` visibile finché non scade il timer (`ACCESS_OUTCOME_VISIBLE_MS`) o finché il cliente non preme "Richiedi di nuovo" (che invia subito una nuova `requestAccess`); un cambio di `accessStatus` fa ripartire la visibilità. Test: "Rifiutata…", "Scaduta…" (timer finti), "una seconda richiesta rifiutata…".
5. `serverOnline = false` senza richiesta in corso: pulsante con `aria-disabled` (resta focalizzabile), nessun invio da A, Invio o clic, riga `role="alert"`. Test: "AG-02".
6. Esiti `Rejected`/`Failed` di `requestAccess` e `cancelAccessRequest` → `Notice` con `errorText(code)`. Test: "NF-10" (`rate-limited`, nessun codice nel DOM).
7. `LockScreen.css`: misure del mockup Blocco (strisce 24 px, logo 640 px, 44 px con spaziatura 6 px, riquadro 28×64 px con bordo 3 px, riga 24 px mono con spazio 48 px, barra 64 px da 20 px), solo `var(--ud-*)` (test `no-literal-colors` verde). Bagliore pulsante: opacità di `::after` con `--ud-glow-box`, 1,6 s; cursore lampeggiante con `opacity`; entrambi fermi con `ud-paused` (regola del 059) e con `prefers-reduced-motion`.

Note:
- La barra in basso mostra sempre "Premi A sul controller oppure clicca per chiedere l'accesso", anche con una richiesta in corso: il piano prevede un solo testo.
- Con il server non raggiungibile anche "Richiedi di nuovo" non invia nulla.
- I simboli `❯ ❮` intorno a "RICHIEDI ACCESSO" sono aggiunti dal CSS (decorativi); il cerchio "A" è `aria-hidden`, quindi il nome accessibile del pulsante è "RICHIEDI ACCESSO".
- Collaudo sul PC pilota: sezione "Piano 061" in `docs/guides/pilot-m5-client-ui.md`.

**Stato finale: `chiuso` (2026-12-29).** M5 chiusa: QA "verificato" (anche sul rilavoro dopo la revisione), revisione di sicurezza approvata. Collaudo sul PC pilota: `docs/guides/pilot-m5-client-ui.md`.
