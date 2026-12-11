# 018 – API REST sessioni, rettifiche, risoluzione buchi, cassa, storico ed export CSV

## 1. Obiettivo

Completare la gestione server delle sessioni aggiungendo le rettifiche manuali con motivo obbligatorio (`PN-09`) e la risoluzione dei buchi di interruzione (`TR-06`), ed esporre le API REST del pannello per aprire/pausare/riprendere/chiudere/saldare/pagare sessioni, consultare il resoconto giornaliero (`PN-07`), navigare lo storico filtrabile ed esportarlo in CSV sicuro (`PN-08`).

## 2. Requisiti

- Milestone: **M3 – Pannello MVP**, casella 3 ("Conto a fine sessione, segna come pagato, resoconto del giorno, storico ed export CSV (PN-06..09)").
- **PN-06** (conto alla chiusura, segna come pagato), **PN-07** (resoconto del giorno: sessioni, ore per postazione, incasso totale, non pagate), **PN-08** (storico per data ed export CSV), **PN-09** (correzioni manuali di orario/importo con motivo obbligatorio, append-only nel registro), **TR-01..06** (regole di calcolo, pause, buchi), **D-19** (chiusura conto separata dal pagamento), **NF-06** (tracciabilità con operatore).

## 3. Lato

**Server** (`src/Underdome.Server/Sessions`, `src/Underdome.Server/Panel/Endpoints`, test in `tests/Underdome.Server.Tests`).

## 4. Implementatore

**`server-engineer`**. Dipende da **016** (auth + CSRF) e **017** (`IPanelNotifier`). Non richiede revisione `security-reviewer` dedicata (rientra nel contesto della revisione finale M3, Q37).

## 5. Progettazione

### 5.1 Estensione di `ISessionService` (rettifica `PN-09` e risoluzione buchi `TR-06`)

Aggiungere in `Sessions/SessionService.cs` (senza mai modificare o cancellare `SessionEvent` esistenti, `IAppendOnlyEntity`):

1. **`AdjustSessionAsync(Guid sessionId, SessionAdjustmentRequest request, Actor actor, CancellationToken)`** (`PN-09`):
   - `SessionAdjustmentRequest(string Reason, DateTimeOffset? NewStart, DateTimeOffset? NewEnd, long? AmountOverrideCents)`.
   - Validazioni:
     - `Reason` obbligatorio, non vuoto, 3–300 caratteri, nessun carattere di controllo.
     - Almeno uno tra `NewStart`, `NewEnd`, `AmountOverrideCents` deve essere valorizzato (oppure `ClearAmountOverride` esplicito se si vuole ricalcolare dopo un override precedente).
     - `AmountOverrideCents`, se presente, `>= 0` e `<= 100_000_000` (1 000 000 € limite sanity check).
     - Se entrambi `NewStart` e `NewEnd` sono valorizzati, `NewEnd >= NewStart`.
   - Aggiunge un nuovo `SessionEvent` di tipo `SessionEventType.Adjusted` con payload `AdjustedData(Reason, NewStart, NewEnd, AmountOverrideCents)`, `ActorId = actor.Id`, `Source = SessionEventSource.Server`.
   - Ricalcola subito il conto con `ISessionBilling`; se la sessione è `Closed`, aggiorna la cache `Session.AmountCents = result.AmountCents`.
   - Scrive `AuditEntry` `AuditActions.SessionAdjusted` con `reason`, valori vecchi/nuovi e `operatorId`.
   - Notifica `StationChanged` (se la sessione è attiva/in chiusura) e restituisce `BillView`.

2. **`ResolveGapAsync(Guid sessionId, Guid gapEventId, bool billable, Actor actor, CancellationToken)`** (`TR-06`):
   - Verifica che esista un `SessionEvent` con `Id == gapEventId`, `SessionId == sessionId` e `Type == SessionEventType.GapDetected`.
   - Aggiunge un nuovo `SessionEvent` `SessionEventType.GapResolved` con payload `GapResolvedData(gapEventId, billable)`, `ActorId = actor.Id`, `Source = SessionEventSource.Server`.
   - Ricalcola il conto con `ISessionBilling`; se `Closed`, aggiorna `Session.AmountCents`.
   - Se non restano buchi non risolti sulla sessione, chiude automaticamente (`AcknowledgedBy = actor.Id`) eventuali `Alert` aperti di tipo `SessionGap` collegati a `sessionId`.
   - Scrive `AuditEntry` `AuditActions.SessionGapResolved` e notifica il pannello (`StationChanged` + eventuale `AlertAcknowledged`).

- Aggiungere le costanti `SessionAdjusted` e `SessionGapResolved` in `Persistence/AuditActions.cs`.

### 5.2 Query cassa, resoconto giornaliero, storico ed export CSV

File `Sessions/SessionReportsService.cs` (`ISessionReportsService`):

- **Dettaglio sessione (`GetSessionDetailAsync(Guid sessionId)`)**:
  - Restituisce `SessionDetailView`: `BillView`, `StationDisplayName`, `Status`, `OpenedVia`, `OpenedByName?`, `PaidAt?`, `PaidByName?`, lista `Gaps` (`GapEventId`, `From`, `To`, `Resolved`, `Billable`), lista `Adjustments` (`EventId`, `OccurredAt`, `ActorName`, `Reason`, `NewStart`, `NewEnd`, `AmountOverrideCents`), e cronologia compatta degli `Events`.
- **Resoconto giornaliero (`GetDailyReportAsync(DateOnly localDate)`)** (`PN-07`):
  - Converte il giorno locale `localDate` nel fuso della sala (`ServerTimeZone`, `Europe/Rome`) in intervallo UTC `[startUtc, endUtc)` gestendo correttamente i giorni da 23 h / 25 h del cambio ora legale!
  - Include le sessioni chiuse con `ClosedAt` nell'intervallo `[startUtc, endUtc)` (più il conteggio delle sessioni attualmente `Open`).
  - Calcola (tutto in `long` centesimi / secondi interi, **mai `double`**):
    - `TotalClosedSessions`, `PaidSessionsCount`, `UnpaidSessionsCount`, `OpenSessionsCount`
    - `PaidTotalCents`, `UnpaidTotalCents`, `GrandTotalCents` (incasso del giorno)
    - `ByStation`: elenco ordinato per numero postazione con `StationId`, `StationNumber`, `DisplayName`, `SessionsCount`, `EffectiveSeconds`, `BilledSeconds`, `TotalCents`
    - `UnpaidSessions`: tutte le sessioni `Closed` con `PaymentStatus == Unpaid` (anche aperte/chiuse in giorni precedenti, così Max non dimentica conti insoluti!), con `BillView` completo.
- **Storico filtrabile (`QuerySessionsAsync(DateOnly? from, DateOnly? to, Guid? stationId, PaymentStatus? paymentStatus, int page, int pageSize)`)** (`PN-08`):
  - Converte `from`/`to` (date locali `Europe/Rome`, inclusive) in UTC.
  - Paginazione (`pageSize` default 50, max 200), ordinato per `OpenedAt DESC`.
  - Restituisce `{ items: SessionSummaryView[], totalCount, page, pageSize }`.
- **Export CSV (`Sessions/SessionCsvExporter.cs`)** (`PN-08`, Q48):
  - Intervallo obbligatorio o default ultimi 30 giorni (massimo 366 giorni per singola esportazione per evitare overload di memoria).
  - Codifica **UTF-8 con BOM**, separatore `;` (standard Excel italiano), fine riga `\r\n`, date/orari in `Europe/Rome` (`yyyy-MM-dd HH:mm:ss`), importi in euro formattati con virgola (`3,60`) + colonna `ImportoCentesimi` intera per verifiche esatte.
  - Colonne: `SessioneId;Postazione;NomePostazione;ApertaIl;InizioTempo;ChiusaIl;DurataEffettivaMin;DurataFatturataMin;MinimoApplicato;PauseMin;TariffaEuroOra;ImportoEuro;ImportoCentesimi;StatoPagamento;PagataIl;Rettificata;NoteRettifica`.
  - **Protezione CSV injection (formula injection)**: ogni campo testuale che inizia con `=`, `+`, `-`, `@`, `\t` o `\r` (anche dopo spazi iniziali) viene prefissato con `'`; ogni campo con `;`, `"` o newline viene racchiuso tra doppi apici con raddoppio di `"`.

### 5.3 Endpoint REST

Tutti sotto `PanelOperatorPolicy` (+ CSRF sulle mutazioni):

| Metodo e rotta | Comportamento | Requisiti |
| --- | --- | --- |
| `POST /api/stations/{id}/sessions` | Apre sessione direttamente dal pannello (`OpenSessionAsync`). `201 Created` con `{ sessionId, commandId }` o `404`/`409`. | D-08, PN-03 |
| `GET /api/sessions/{id}` | Dettaglio completo (`SessionDetailView`) con conto, eventi, buchi, rettifiche. | PN-06, PN-09, TR-06 |
| `POST /api/sessions/{id}/end` | Chiude la sessione (`EndSessionAsync`) e restituisce `BillView`. | PN-06, TR-02 |
| `POST /api/sessions/{id}/settle` | Body `{ paid: bool }`. Chiude il conto (`SettleBillAsync`, avvia pulizia `BeginCleanup`, D-19) e restituisce `BillView`. | PN-06, D-19 |
| `POST /api/sessions/{id}/pay` | Segna pagata una sessione già chiusa e non pagata (`MarkPaidAsync`). Restituisce `BillView`. | PN-06, PN-07 |
| `POST /api/sessions/{id}/pause` | Mette in pausa la sessione (`PauseAsync`). | TR-05 |
| `POST /api/sessions/{id}/resume` | Riprende la sessione (`ResumeAsync`). | TR-05 |
| `POST /api/sessions/{id}/adjust` | Body `{ reason, newStart?, newEnd?, amountOverrideCents? }`. Rettifica manuale (`AdjustSessionAsync`). `200` con `BillView` o `400`/`404`. | PN-09 |
| `POST /api/sessions/{id}/gaps/{eventId}/resolve` | Body `{ billable: bool }`. Risolve buco (`ResolveGapAsync`). `200` con `BillView` o `404`. | TR-06 |
| `GET /api/reports/daily` | Query `?date=YYYY-MM-DD` (default oggi `Europe/Rome`). Restituisce `DailyReportView`. | PN-07 |
| `GET /api/sessions` | Query `?from=YYYY-MM-DD&to=YYYY-MM-DD&stationId=&paymentStatus=&page=&pageSize=`. | PN-08 |
| `GET /api/sessions/export.csv` | Query `?from=YYYY-MM-DD&to=YYYY-MM-DD&stationId=&paymentStatus=`. `Content-Type: text/csv; charset=utf-8`, `Content-Disposition: attachment; filename="underdome-sessioni-<from>-<to>.csv"`. | PN-08 |

### 5.4 File da creare / modificare

- Creare: `Sessions/SessionReportsService.cs`, `Sessions/SessionCsvExporter.cs`, `Panel/Endpoints/SessionEndpoints.cs`, `Panel/Endpoints/ReportEndpoints.cs`.
- Modificare: `Sessions/SessionService.cs` (aggiungere `AdjustSessionAsync` e `ResolveGapAsync`), `Persistence/AuditActions.cs`, `Panel/Endpoints/PanelApiServiceCollectionExtensions.cs`.

## 6. Criteri di accettazione

1. Ciclo completo sessione via REST: apertura da pannello, pausa/ripresa, chiusura (`BillView` calcolato con `BillingCalculator`), `settle` (`paid=false` → pulizia avviata + resta `Unpaid`), `pay` successivo → `Paid`. [PN-06, TR-02, TR-05, D-19]
2. `POST /api/sessions/{id}/adjust` rifiuta richieste senza `reason` (`400`); con `reason` valido crea un evento append-only `Adjusted` (nessuna riga esistente modificata), aggiorna l'importo del conto e scrive `AuditEntry` con l'operatore. [PN-09, NF-06]
3. `POST /api/sessions/{id}/gaps/{eventId}/resolve` con `billable=false` esclude il buco dal conteggio e riduce `UnresolvedGaps` a 0; con `billable=true` lo mantiene fatturato e azzera `UnresolvedGaps`; chiude l'avviso `SessionGap` collegato. [TR-06, PN-05]
4. `GET /api/reports/daily?date=...` rispetta i confini del giorno nel fuso `Europe/Rome` (anche nei giorni di cambio ora legale), somma ore per postazione e incassi in interi `long` e include tutte le sessioni `Unpaid`. [PN-07, TR-02]
5. `GET /api/sessions` filtra correttamente per intervallo date locale, postazione e stato pagamento con paginazione. [PN-08]
6. `GET /api/sessions/export.csv` produce CSV UTF-8 con BOM, orari in `Europe/Rome`, importi esatti e neutralizza tentativi di CSV formula injection (`=`, `+`, `-`, `@`). [PN-08]
7. Nessun `double`/`float` usato nel calcolo di importi o resoconti. [TR-02, regola 4 CLAUDE.md]

## 7. Casi di test

| Criterio | Tipo | Input | Atteso |
| --- | --- | --- | --- |
| 1 | xUnit `SessionEndpointsTests` | Apri sessione PC 1 (3,00 €/h) → 1h 40m gioco (e caso PC 11 simulatore 4,00 €/h: 20m → 2,00 €, 1h 40m → 6,67 €; caso senza giochi → 1,50 €; pausa 15m su 60m → 2,25 €) → `end` → `settle(paid=false)` → `pay` | Importi esatti (`500`, `200`, `667`, `150`, `225` centesimi), `BeginCleanup` emesso, poi `PaymentStatus=Paid`. Trait `PN-06`, `TR-02`, `TR-05`, `D-19` |
| 2 | xUnit `SessionAdjustTests` | `adjust` con `reason=""`; `adjust` con `reason="Sconto guasto"` e `amountOverrideCents=200`; verifica DB | Primo `400`; secondo `200`, `AmountCents=200`, `IsOverridden=true`, eventi precedenti intatti, `AuditEntry` con operatore. Trait `PN-09`, `NF-06` |
| 3 | xUnit `SessionGapResolveTests` | Sessione 60 min con `GapDetected` di 20 min → `resolve(billable=false)` vs `resolve(billable=true)` | `200` centesimi vs `300` centesimi, `UnresolvedGaps=0`, alert `SessionGap` acknowledged. Trait `TR-06` |
| 4 | xUnit `DailyReportTests` | Sessioni a cavallo di mezzanotte UTC vs `Europe/Rome` e giorno cambio DST; 2 pagate + 1 non pagata di ieri | Ripartizione esatta per giorno locale, somme in `long` esatte, non pagata di ieri inclusa in `UnpaidSessions`. Trait `PN-07` |
| 5 | xUnit `SessionHistoryTests` | 60 sessioni su 3 postazioni e 5 giorni; filtri combinati + paginazione | Conteggio totale e pagina esatti. Trait `PN-08` |
| 6 | xUnit `SessionCsvExporterTests` | Sessione con motivo rettifica `=CMD|' /C calc'!A0` e `;virgoletta"test` | BOM UTF-8, formula prefissata con `'`, escaping RFC 4180 corretto, importo formattato `3,60` + `360`. Trait `PN-08` |
| 7 | xUnit (verifica statica/review + test) | Controllo tipi `DailyReportView` e `SessionReportsService` | Tutti gli importi `long`, nessuna aritmetica `double`/`float`. Trait `TR-02` |

Casi obbligatori di `billing-rules`: coperti in integrazione end-to-end nel test del criterio 1 (20 min normale 1,50 €, 20 min simulatore 2,00 €, 1h 40m normale 5,00 €, 1h 40m simulatore 6,67 €, nessun gioco 1,50 €, pausa 15m su 60m → 2,25 €, buco non fatturabile 20m su 60m → 2,00 €, rettifica importo manuale).

## 8. Vincoli e rischi

- **Fuso orario**: la giornata di cassa è sempre definita nel fuso della sala (`Server:TimeZone` = `Europe/Rome`), mai in UTC, altrimenti le sessioni tra le 00:00 e le 02:00 locali finirebbero nel giorno precedente.
- **Append-only**: `AppendOnlyInterceptor` (piano 009) impedisce di modificare `SessionEvents`; `AdjustSessionAsync` e `ResolveGapAsync` aggiungono sempre e solo nuove righe.
- **CSV injection**: Max apre il CSV in Excel sul tablet o PC; neutralizzare sempre le formule nei campi testuali.

## 9. Fuori ambito

- Statistiche avanzate / grafici / fasce orarie (Fase 3, D-18).
- Fatturazione elettronica / scontrino fiscale (fuori MVP).
- UI frontend della scheda `CASSA` (piano `025`).

## 10. Stato

`implementato`, in attesa di `qa-engineer` (2026-12-11).

**Verifica `qa-engineer` (2026-12-11): esito verificato.** Tutti i criteri 1–7 passati (inclusi tutti i casi `billing-rules` via REST, rettifiche append-only, risoluzione multi-buco, resoconto giornaliero con confini `Europe/Rome`/DST, paginazione storico, export CSV UTF-8 BOM + anti-formula-injection, auth `401` e CSRF `403` su tutte le rotte, 0 `double`/`float`); aggiunti 8 test indipendenti in `tests/Underdome.Server.Tests/Panel/QaPanelSessionsReportsTests.cs` (31/31 test piano 018 verdi, 0 difetti).

**Stato finale: `chiuso` (2026-12-11).** Verificato da `qa-engineer`; non richiede `security-reviewer` dedicato (Q37, contesto revisione finale M3).

## Domande decise

Domande trasversali (`Q36`–`Q42`) nel piano `016`. Specifica di questo piano:

| # | Domanda | Proposta consigliata |
| --- | --- | --- |
| Q48 | **Formato CSV di `GET /api/sessions/export.csv` (`PN-08`).** | UTF-8 con BOM, separatore `;` (compatibile Excel su Windows italiano), orari in `Europe/Rome`, importi in euro con virgola (`3,60`) più colonna `ImportoCentesimi`, e neutralizzazione di CSV formula injection (`=`, `+`, `-`, `@` prefissati con `'`). |
