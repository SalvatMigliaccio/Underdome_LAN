# 024 – Scheda `POSTAZIONI` live: mappa postazioni, richieste con suono, comandi, avvisi e conto

## 1. Obiettivo

Implementare la scheda principale **`POSTAZIONI`** di `web/panel` fedele al mockup `docs/design/mockup/Gestore.dc.html`: mappa in tempo reale delle postazioni, banner in evidenza con anello pulsante e suono per le richieste di accesso, gestione avvisi aperti, comandi singoli e di gruppo (inclusa conferma D-20 "Termina sessione e spegni"), modale del conto/chiusura (D-19, rettifica `PN-09`, risoluzione buchi `TR-06`) e striscia dei 4 KPI giornalieri.

## 2. Requisiti

- Milestone: **M3 – Pannello MVP**, casella 2 ("Mappa postazioni in tempo reale (PN-01), richieste di accesso con suono (PN-02), comandi singoli e di gruppo (PN-03, PN-04)") e parte della casella 3 (`PN-06`, `PN-09`).
- **PN-01** (griglia postazioni con numero, stato a colori + testo, tempo, importo, gioco in corso), **PN-02** (notifica richiesta accesso in evidenza con suono, accetta/rifiuta con un tocco), **PN-03** (comandi per postazione), **PN-04** (comandi di gruppo: accendi tutte, spegni libere, manutenzione libere), **PN-05** (avvisi: ogni ora, chiamata staff, offline, pulizia fallita, WakeFailed, buchi, backup), **PN-06** (conto a fine sessione, segna pagato / da pagare dopo), **PN-09** (rettifica con motivo obbligatorio), **TR-05** (pausa/ripresa), **TR-06** (risoluzione buchi), **WL-02** / **WL-03** (WoL e stato `In accensione`), **D-19**, **D-20**, **D-22**, **D-28**, **PN-15**, **PN-16**, **NF-09** (numero postazioni dinamico dal server), **NF-10**.

## 3. Lato

**Server – frontend pannello** (`web/panel/src/features/stations/`).

## 4. Implementatore

**`frontend-engineer`**. Dipende da **017**, **018**, **022** e **023**. Non richiede revisione `security-reviewer` dedicata.

## 5. Progettazione

### 5.1 Struttura dei componenti (`web/panel/src/features/stations/`)

```text
web/panel/src/features/stations/
├─ stationsApi.ts              # chiamate REST a /api/stations/*, /api/access-requests/*, /api/sessions/*, /api/alerts/*, /api/reports/daily
├─ useStationsLive.ts          # carica GET /api/stations + /api/alerts?open=true + /api/reports/daily; si iscrive a RealtimeContext (StationChanged, AccessRequestCreated/Resolved, SessionClosed, AlertRaised/Acknowledged, CommandStatusChanged); su AccessRequestCreated suona sound.playAccessRequest(); su StaffCall/CleanupFailed suona sound.playAlert(); su riconnessione Hub fa refetch completo
├─ liveEstimate.ts             # funzione pura di stima visiva del timer/importo tra un aggiornamento server e l'altro (aggiunge i secondi trascorsi se InGame e non in pausa; mai fonte di verità, solo visualizzazione fluida; arrotondamento coerente con TR-02)
├─ StationsPage.tsx            # layout pagina fedele a Gestore.dc.html
├─ AccessRequestBanner.tsx     # uno o più banner con bordo giallo + classe .ud-ring pulsante: "❯ POSTAZIONE 07 CHIEDE L'ACCESSO · da mm:ss" + pulsanti "Accetta" (primary) e "Rifiuta" (secondary)
├─ AlertsDrawer.tsx            # barra compatta / elenco espandibile avvisi aperti con icona SVG, testo localizzato (StaffCall, CleanupFailed, StationOffline, WakeFailed, SessionGap, SessionHourly, BackupFailed...), orario Europe/Rome e bottone "Segna visto" (e link diretto "Risolvi buco" per SessionGap)
├─ StationCard.tsx             # card fedele a Gestore.dc.html: barra superiore 5px colorata, numero grande mono ("01".."11"), StatusBadge testuale + badge secondari (Offline / In accensione / In pausa / Buco), dettaglio (gioco in corso, "In attesa del primo gioco", "Schermata di blocco", profilo), riga tempo + importo in giallo, bottone azione primaria + bottone "..." (IconMore)
├─ StationActionsModal.tsx     # menu azioni completo touch-friendly (al posto di un dropdown minuscolo difficile col dito): tutti i comandi ammessi nello stato corrente (Apri/Termina sessione, Pausa/Ripresa, Chiudi conto, Invia messaggio con input testo, Chiudi app, Blocca, Accendi WoL, Riavvia, Spegni / Termina e spegni D-20, Manutenzione / Esci manutenzione, Riprova pulizia D-22, Risolvi buchi, Dettagli postazione)
├─ BillModal.tsx               # modale conto (aperta automaticamente su SessionClosed o da card in Closing): postazione, inizio, fine, durata effettiva/fatturata, badge "Minimo applicato", pause, tariffa, buchi con toggle Fatturabile/Non fatturabile (TR-06), importo grande in giallo, bottone "Rettifica manuale" (form con motivo obbligatorio PN-09), pulsanti D-19 "Segna pagato e pulisci" (primary) e "Da pagare dopo e pulisci" (secondary)
├─ EndAndShutdownModal.tsx     # modale conferma esplicita D-20 quando si clicca "Spegni" su postazione con sessione aperta: scelta "Pagato" o "Da pagare dopo" + conferma "Termina sessione e spegni"
├─ GroupCommandBar.tsx         # "Accendi tutte", "Manutenzione libere", "Spegni libere" (con conferma modale per Spegni/Manutenzione e toast riepilogo quante postazioni raggiunte)
├─ DailyKpiStrip.tsx           # 4 card in fondo (come Gestore.dc.html, responsive 4 → 2 → 1 colonne): INCASSO OGGI, SESSIONI CHIUSE, DA INCASSARE (cliccabile → apre tab CASSA), AVVISI APERTI (Q41, cliccabile → apre AlertsDrawer)
└─ StationsPage.css
```

### 5.2 Mappatura stati → colore token, etichetta e azione primaria (da `design-system.md` e `Gestore.dc.html`)

| Stato (`StationState` / `Connectivity`) | Colore token | Etichetta | Azione primaria |
| --- | --- | --- | --- |
| `InGame` | `--ud-green-phosphor` | `IN GIOCO` (o `IN PAUSA` se paused) | `Termina` |
| `SessionOpen` | `--ud-text-muted` | `APERTA` | `Termina` |
| `AccessRequested` | `--ud-yellow` (+ bordo giallo) | `RICHIESTA` | `Accetta` |
| `Ready` (Online) | `--ud-green-accent` | `PRONTA` | `Apri sessione` |
| `Closing` | `--ud-yellow` | `CHIUSURA` | `Chiudi conto` |
| `Cleaning` | `--ud-text-muted` | `PULIZIA` | `Dettagli` |
| `Maintenance` | `--ud-hazard` | `MANUTENZIONE` | `Esci manutenzione` |
| `Blocked` | `--ud-hazard` | `BLOCCATA` | `Riprova pulizia` |
| `Booting` / `WakingUp` | `--ud-hazard` | `IN ACCENSIONE` / `AVVIO` | `Dettagli` |
| `Off` / `Offline` | `--ud-slate` | `SPENTA` / `OFFLINE` | `Accendi` |

- Se una postazione è `Offline` in uno stato diverso da `Off`, disattiva i comandi che richiedono l'agente (`Apri sessione`, `Invia messaggio`, `Blocca`, `Riavvia`) lasciando attivi solo `Accendi` (WoL), `Termina` (chiusura lato server, `04-progettazione-tecnica.md` §3) e `Chiudi conto`, con etichetta chiara `OFFLINE`.

### 5.3 Reattività e responsività (`PN-15`, `NF-09`)

- Il numero di postazioni è sempre `stations.length` dal server (`❯ ❯ POSTAZIONI · X IN USO SU ${stations.length}`), mai `11` scritto nel codice.
- Griglia fluida `grid-template-columns: repeat(auto-fill, minmax(240px, 1fr))` su tablet/desktop, 1 colonna su telefono stretto (360 px); KPI strip `4 → 2 → 1` colonne.
- Tutti i pulsanti e controlli ≥ 44 px, zero colori letterali, zero emoji, zero `style={{...}}`.

## 6. Criteri di accettazione

1. La griglia mostra tutte le postazioni restituite da `GET /api/stations` con numero formattato a due cifre (`01`..`11`), barra colorata, etichetta testuale di stato, gioco in corso o stato descrittivo, tempo e importo in giallo; il conteggio intestazione riflette i dati reali dal server. [PN-01, PN-16, NF-09]
2. All'arrivo di `AccessRequestCreated` sull'hub compare subito `AccessRequestBanner` con timer live e suono Web Audio; un tocco su `Accetta` o `Rifiuta` invoca l'endpoint corretto e aggiorna la card. [PN-02]
3. Azione primaria e `StationActionsModal` permettono tutti i comandi per postazione (`Apri sessione`, `Termina`, `Pausa`/`Ripresa`, `Invia messaggio`, `Chiudi app`, `Blocca`, `Accendi`, `Spegni`, `Riavvia`, `Manutenzione`, `Riprova pulizia`), disabilitando quelli non ammessi dallo stato o con postazione offline. [PN-03, TR-05, D-22, D-28]
4. I comandi di gruppo (`Accendi tutte`, `Manutenzione libere`, `Spegni libere`) chiamano `POST /api/stations/commands` (con conferma per spegnimento/manutenzione) e mostrano il riepilogo. [PN-04, WL-02]
5. Cliccando `Spegni` su una postazione con sessione aperta si apre la conferma D-20 (`EndAndShutdownModal`) con scelta `Pagato` / `Da pagare dopo` che invoca `POST /api/stations/{id}/end-and-shutdown`. [D-20, D-19]
6. Alla chiusura di una sessione (`SessionClosed` o click `Chiudi conto`) `BillModal` mostra dettaglio conto, permette risoluzione buchi (`TR-06`), rettifica con motivo obbligatorio (`PN-09`), e chiusura come `Segna pagato e pulisci` o `Da pagare dopo e pulisci` (`D-19`). [PN-06, PN-09, TR-06, D-19]
7. Gli avvisi aperti (`StaffCall`, `CleanupFailed`, `StationOffline`, `WakeFailed`, `SessionGap`, `SessionHourly`, `BackupFailed`) compaiono in `AlertsDrawer` (con contatore nel 4° KPI) e si marcano come visti con `POST /api/alerts/{id}/ack`. [PN-05]
8. Layout responsive tablet/telefono (≥ 44 px), zero colori letterali, zero emoji, zero `style={{...}}`, tutti i testi in `i18n/it.ts`. [PN-15, PN-16, NF-10]

## 7. Casi di test

| Criterio | Tipo | Input | Atteso |
| --- | --- | --- | --- |
| 1 | Vitest `StationsPage.test.tsx` | Mock 11 postazioni in stati diversi (`InGame`, `SessionOpen`, `Ready`, `AccessRequested`, `Off`, `Blocked`) | 11 card renderizzate con colori/etichette/dettagli/importi attesi; conteggio `X IN USO SU 11`. |
| 2 | Vitest `AccessRequestBanner.test.tsx` | Evento hub `AccessRequestCreated` → click `Accetta` e caso `Rifiuta` | `playAccessRequest` chiamato; `POST /api/access-requests/{id}/accept` invocato; banner rimosso su `AccessRequestResolved`. |
| 3 | Vitest `StationActionsModal.test.tsx` | Apertura menu su postazione `InGame` (online), `Blocked` (online), `Ready` (offline) | Comandi coerenti con stato e connettività; `ShowMessage` invia `{ type: 'ShowMessage', payload: { kind: 'showMessage', text } }`. |
| 4 | Vitest `GroupCommandBar.test.tsx` | Click `Accendi tutte` e `Spegni libere` (con conferma) | `POST /api/stations/commands` con `WakeAll` / `ShutdownIdle` e feedback utente. |
| 5 | Vitest `EndAndShutdownModal.test.tsx` | Click `Spegni` su postazione `InGame` → scelta `Da pagare dopo` → conferma | `POST /api/stations/{id}/end-and-shutdown` con `{ paid: false }`. |
| 6 | Vitest `BillModal.test.tsx` | Conto con 1 buco + tentativo rettifica senza motivo + rettifica con motivo + `Da pagare dopo e pulisci` | Validazione motivo obbligatorio; chiamata `/gaps/{eventId}/resolve`, `/adjust`, `/settle { paid: false }`. |
| 7 | Vitest `AlertsDrawer.test.tsx` | Lista con `StaffCall` e `SessionHourly` → click `Segna visto` | `POST /api/alerts/{id}/ack` chiamato e avviso rimosso su `AlertAcknowledged`. |
| 8 | Vitest `liveEstimate.test.ts` + `no-literal-colors.test.ts` | Sessione aperta in attesa vs in gioco vs in pausa; scansione CSS/TSX | Stima ferma se attesa/pausa, cresce in gioco col minimo 30 min; 0 colori letterali, 0 `style={`. |

Casi obbligatori di `billing-rules`: `liveEstimate.ts` verificato su sessione sotto minimo (20 min → 1,50 €/2,00 €), 1h 40m (5,00 €/6,67 €), attesa pre-gioco (minimo), pausa (tempo fermo).

## 8. Vincoli e rischi

- **Sola stima visiva**: `liveEstimate.ts` serve unicamente a far scorrere i secondi sulla card tra due eventi del server; il conto definitivo è sempre e solo quello restituito da `GET /api/sessions/{id}` / `SessionClosed` (regola 4 `CLAUDE.md`).
- **Tocco accidentale**: le azioni distruttive (`Termina sessione`, `Spegni`, `Spegni libere`, `Manutenzione libere`) devono chiedere conferma prima di partire.

## 9. Fuori ambito

- Scheda `CASSA` (`025`), `CATALOGO` (`026`), `IMPOSTAZIONI` (`027`).
- Scheda `AGGIORNAMENTI` (Fase 2 / M8, Q41).

## 10. Stato

`implementato, in attesa di qa-engineer` (2026-12-11). Implementata la scheda `POSTAZIONI` live in `web/panel/src/features/stations/` e collegata a `App.tsx` e `PanelShell.tsx` con suite Vitest completa (§7).

**Verifica `qa-engineer` (2026-12-11): esito verificato** dopo le 3 correzioni (`canLock`, `canRestart`/`canShutdownIdle` allineati a `CommandService.cs` e `it.stations.loadError` in `i18n/it.ts`). Tutti i criteri 1–8 passati, 1:1 DTO allineati, 19 casi QA indipendenti aggiunti (`qa-live-estimate-and-rules.test.ts`, `qa-stations-behavior.test.tsx`); suite `web/` verde (**183/183** test Vitest).

**Stato finale: `chiuso` (2026-12-11).** Verificato da `qa-engineer`; non richiede `security-reviewer` dedicato (Q37). Collaudo visivo/audio touch sul tablet Surface Pro 5 da eseguire con l'utente.

## Domande decise

Nessuna domanda nuova (tutte coperte da `Q36`–`Q42`, `Q46`, `Q47`).
