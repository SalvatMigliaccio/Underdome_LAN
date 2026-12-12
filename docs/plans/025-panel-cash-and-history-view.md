# 025 – Scheda `CASSA`: resoconto del giorno, conti da incassare, storico filtrabile ed export CSV

## 1. Obiettivo

Implementare la scheda **`CASSA`** di `web/panel`: resoconto giornaliero con selettore data (`Europe/Rome`), sezione dedicata alle sessioni chiuse non ancora pagate con azione rapida "Segna pagato", tabella ore/incassi per postazione, storico sessioni filtrabile per intervallo date/postazione/stato pagamento con dettaglio, rettifica manuale (`PN-09`), risoluzione buchi (`TR-06`) ed esportazione CSV (`PN-08`).

## 2. Requisiti

- Milestone: **M3 – Pannello MVP**, casella 3 ("Conto a fine sessione, segna come pagato, resoconto del giorno, storico ed export CSV (PN-06..09)").
- **PN-06** (conto della sessione, segna come pagato), **PN-07** (resoconto del giorno: sessioni, ore per postazione, incasso totale e sessioni non ancora pagate), **PN-08** (storico consultabile per data ed esportabile in CSV), **PN-09** (correzioni manuali con motivo obbligatorio), **TR-06** (risoluzione buchi), **D-19** (pagamento separato dalla chiusura della postazione), **PN-15** / **PN-16** / **NF-10**.

## 3. Lato

**Server – frontend pannello** (`web/panel/src/features/cash/`).

## 4. Implementatore

**`frontend-engineer`**. Dipende da **018**, **022**, **023** (riusa `BillModal` o condivide un componente di dettaglio/rettifica con **024**). Non richiede revisione `security-reviewer` dedicata.

## 5. Progettazione

### 5.1 Struttura dei componenti (`web/panel/src/features/cash/`)

```text
web/panel/src/features/cash/
├─ cashApi.ts                  # getDailyReport(date), querySessions(filters), getSessionDetail(id), markPaid(id), adjustSession(id, body), resolveGap(id, eventId, billable), buildExportCsvUrl(filters)
├─ CashPage.tsx                # vista principale divisa in 3 sezioni chiare: 1) Resoconto del giorno, 2) Conti da incassare (se > 0, in evidenza con bordo hazard), 3) Storico sessioni + Export CSV
├─ DailySummarySection.tsx     # selettore data (default oggi Europe/Rome + pulsanti "Ieri" / "Oggi"), 4 card KPI (Incasso pagato, Da incassare, Totale giorno, Sessioni chiuse / aperte) + tabella compatta ore e incassi per postazione (DataTable)
├─ UnpaidSessionsCard.tsx      # elenco in evidenza delle sessioni Closed + Unpaid (anche di giorni precedenti): postazione, data/ora chiusura, durata, importo in giallo, pulsanti "Segna pagato" (primary, 1 tocco) e "Dettagli"
├─ SessionHistorySection.tsx   # filtri touch-friendly: Da data, A data, Postazione (dinamica da GET /api/stations), Stato pagamento (Tutte / Pagate / Non pagate), pulsante "Esporta CSV" (download diretto GET /api/sessions/export.csv?...) + DataTable paginata (Postazione, Apertura, Chiusura, Durata, Importo, Stato pagamento, Rettificata, azioni Dettagli / Segna pagato)
├─ SessionDetailModal.tsx      # dettaglio completo da GET /api/sessions/{id}: riepilogo conto, stato pagamento + "Segna pagato", elenco buchi con risoluzione TR-06, storico rettifiche esistenti (operatore, ora, motivo), form "Aggiungi rettifica" con motivo obbligatorio (PN-09: nuovo inizio/fine o importo in euro convertito esattamente in centesimi interi via parser decimale senza float!)
└─ CashPage.css
```

### 5.2 Regole di precisione importi e date

- **Parsing euro → centesimi senza `float`**: per il campo opzionale "Importo rettificato (€)" nella modale di rettifica, scrivere una funzione pura `parseEuroToCents(input: string): number | null` basata su regex/interi (`"6,67"` o `"6.67"` → `6 * 100 + 67 = 667`), **mai** `Math.round(parseFloat(x) * 100)`.
- **Aggiornamento live**: iscriversi a `SessionClosed` su `RealtimeContext` per aggiornare automaticamente il resoconto del giorno e le non pagate se arriva una chiusura mentre l'operatore è sulla scheda `CASSA`.
- **Export CSV**: download tramite link `<a href="/api/sessions/export.csv?..." download>` (stesso host, cookie di sessione incluso automaticamente dal browser, compatibile con CSP).
- Zero colori letterali, zero emoji, zero `style={{...}}`, target touch ≥ 44 px, tutti i testi in `i18n/it.ts`.

## 6. Criteri di accettazione

1. `CashPage` carica il resoconto del giorno corrente (`Europe/Rome`), mostra incasso pagato, da incassare, totale sessioni e tabella ore/incasso per postazione; cambiando data ricarica `GET /api/reports/daily?date=...`. [PN-07]
2. Tutte le sessioni `Unpaid` compaiono in evidenza con pulsante `Segna pagato` che chiama `POST /api/sessions/{id}/pay` e aggiorna immediatamente totali ed elenchi. [PN-06, PN-07, D-19]
3. Lo storico carica `GET /api/sessions` con filtri `from`, `to`, `stationId`, `paymentStatus` e paginazione; il pulsante `Esporta CSV` scarica `/api/sessions/export.csv` con gli stessi filtri attivi. [PN-08]
4. `SessionDetailModal` permette di aggiungere una rettifica solo se il motivo è compilato (≥ 3 caratteri) e invia importi in centesimi interi esatti (`parseEuroToCents`), aggiornando subito l'importo mostrato e l'elenco rettifiche. [PN-09, TR-02]
5. `SessionDetailModal` mostra eventuali buchi (`TR-06`) e consente di risolverli come fatturabili o esclusi. [TR-06]
6. Interfaccia usabile su tablet e telefono (tabelle scrollabili orizzontalmente, controlli ≥ 44 px), zero colori letterali, zero `style={{...}}`, testi in `i18n/it.ts`. [PN-15, PN-16, NF-10]

## 7. Casi di test

| Criterio | Tipo | Input | Atteso |
| --- | --- | --- | --- |
| 1 | Vitest `CashPage.test.tsx` | Mock `GET /api/reports/daily` con 3 postazioni e cambio data | KPI e tabella postazioni mostrano importi e ore attesi; cambio data invoca nuovo fetch con `date=`. |
| 2 | Vitest `UnpaidSessionsCard.test.tsx` | 2 sessioni non pagate → click `Segna pagato` sulla prima | `POST /api/sessions/{id}/pay` chiamato; lista e KPI ricaricati. |
| 3 | Vitest `SessionHistorySection.test.tsx` | Selezione filtro `from`, `to`, `paymentStatus=Unpaid`, paginazione, verifica href `Esporta CSV` | Query string di `/api/sessions` e `/api/sessions/export.csv` contiene esattamente i filtri scelti. |
| 4 | Vitest `SessionDetailModal.test.tsx` + `parseEuroToCents.test.ts` | Tentativo rettifica senza motivo; rettifica con `"6,67"` e motivo `"Sconto"`; edge case `"19,99"`, `"0,05"`, `"abc"` | Senza motivo bloccato client-side; `"6,67"` → `667`, `"19,99"` → `1999`, `"0,05"` → `5`, `"abc"` → `null`; `POST /adjust` inviato. |
| 5 | Vitest `SessionDetailModal.test.tsx` | Sessione con 1 buco non risolto → click `Escludi dal conto` | `POST /api/sessions/{id}/gaps/{eventId}/resolve` con `{ billable: false }`. |
| 6 | Vitest + `build.ps1` | Suite completa web | 0 colori letterali, 0 `style={`, 0 errori a11y/TS/ESLint. |

Casi obbligatori di `billing-rules`: `parseEuroToCents` e visualizzazione importi verificati su `1,50 €` (150), `2,00 €` (200), `5,00 €` (500), `6,67 €` (667), `3,33 €` (333), `3,60 €` (360), `6,25 €` (625).

## 8. Vincoli e rischi

- **Nessun calcolo con float**: mai moltiplicare un float per 100 in JavaScript (es. `19.99 * 100 === 1998.9999999999998`); `parseEuroToCents` opera solo su stringhe e interi.
- **Sessioni non pagate di giorni precedenti**: tenerle sempre visibili in `UnpaidSessionsCard` indipendentemente dalla data selezionata nel resoconto.

## 9. Fuori ambito

- Grafici/statistiche avanzate e fasce orarie (Fase 3 / D-18).
- Scontrini/fatture fiscali (fuori MVP).

## 10. Stato

`implementato, in attesa di qa-engineer` (2026-12-12). Scheda `CASSA` (`web/panel/src/features/cash/`) collegata in `App.tsx` con resoconto giornaliero, conti da incassare, storico filtrabile/paginato, export CSV, dettaglio/rettifiche/buchi e test Vitest.

**Verifica `qa-engineer` (2026-12-12): esito verificato.** Allineamento 1:1 con gli endpoint del piano 018, tutti i criteri 1–6 e i casi `billing-rules` su `parseEuroToCents` passati, zero colori letterali/inline styles/emoji/stringhe fuori da `i18n/it.ts`; aggiunti 7 test indipendenti in `web/panel/src/features/cash/qa-cash.test.tsx`; suite `web/` verde (**213/213** test Vitest, 0 errori).

**Stato finale: `chiuso` (2026-12-12).** Verificato da `qa-engineer`; non richiede `security-reviewer` dedicato (Q37). Collaudo visivo/touch sul tablet Surface Pro 5 da eseguire con l'utente.

## Domande decise

Nessuna domanda nuova (tutte coperte da `Q36`–`Q42`, `Q48`).
