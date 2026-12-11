# 012 – Sessioni, richieste di accesso e conto sul server

## 1. Obiettivo

Implementare sul server il ciclo di vita della sessione: richiesta di accesso con scadenza, accettazione/rifiuto, apertura dal gestore con snapshot di tariffa e minimo, primo gioco, pause, chiusura con calcolo dell'importo (`BillingCalculator` del piano 005), chiusura del conto "pagato" o "da pagare dopo" che avvia la pulizia, e pagamento successivo. Tutto come servizi applicativi, senza REST (Q21).

## 2. Requisiti

- Milestone: **M2**, casella "Sessioni a eventi e calcolo importo (TR-01..05) con test" (parte server).
- **TR-01** (tariffa salvata all'apertura), **TR-02** (importo calcolato dal server, minimo anche senza giochi), **TR-03** (tempo dal primo gioco), **TR-04** (tempo dagli eventi salvati, mai da un contatore), **TR-05** (pausa del gestore non pagata), **CV-03** (richieste scadute dopo 5 minuti), **CV-01**, **D-08**, **D-19**, **D-23**, **PN-06** e **PN-07** (dati del conto e sessioni non pagate, lato servizio), **NF-06**.

## 3. Lato

**Server** (`src/Underdome.Server/Sessions`, test in `tests/Underdome.Server.Tests`).

## 4. Implementatore

**`server-engineer`**. Dipende da **005** e **011**.

## 5. Progettazione

### 5.1 Servizio delle sessioni

`Sessions/SessionService.cs` (`ISessionService`, scoped). Ogni metodo apre **una** transazione che comprende stato della postazione (`IStationStateService`, piano 011), sessione, eventi, comando e registro; i comandi vengono inviati dopo il commit. Risultati tipizzati (`SessionOperationResult` con `Ok`, `NotFound`, `InvalidState`, `StationOffline`, `AlreadyPaused`, `NotPaused`, `NoRateConfigured`, `Expired`), niente eccezioni per i casi previsti.

| Metodo | Precondizioni | Effetti |
| --- | --- | --- |
| `CreateAccessRequestAsync(stationId, DateTimeOffset occurredAt)` (chiamato dagli eventi dell'agente, piano 013) | stato `Ready`; nessuna richiesta `Pending` | trigger `AccessRequested` (Client); `AccessRequest` `Pending`, `RequestedAt` = `occurredAt`, `ExpiresAt` = **ora del server** + `AccessRequest.TimeoutSeconds` (dalle impostazioni) |
| `CancelAccessRequestAsync(stationId, occurredAt)` (dall'agente) | richiesta `Pending` | `Cancelled`; trigger `AccessCancelled` (Client) |
| `AcceptAccessRequestAsync(requestId, Actor operatore)` | `Pending`, non scaduta, postazione `Online` (Q27) | trigger `AccessAccepted`; sessione (5.2) con `OpenedVia = AccessRequest`; richiesta `Accepted`, `HandledBy/At`, `SessionId`; comando `GrantAccess` |
| `RejectAccessRequestAsync(requestId, Actor operatore)` | `Pending` | `Rejected`; trigger `AccessRejected`; comando `DenyAccess(Rejected)` |
| `ExpireAccessRequestsAsync()` (servizio in background, ogni `AccessRequests:SweepIntervalSeconds` = 5) | `Pending` con `ExpiresAt ≤ ora` | `Expired`; trigger `AccessExpired` (System); comando `DenyAccess(Expired)` (la postazione mostra l'esito, CV-03) |
| `OpenSessionAsync(stationId, Actor operatore)` | stato `Ready`, postazione `Online` (Q27) | trigger `SessionOpened`; sessione con `OpenedVia = Panel`; comando `OpenSession` |
| `RecordGameStartedAsync(sessionId, Guid eventId, DateTimeOffset occurredAt, long? sequence, GamePayload payload)` (dall'agente) | sessione `Open` | se la sessione non ha ancora `FirstGameStarted`: evento `FirstGameStarted` + trigger `FirstGameStarted` (Agent); altrimenti evento `GameStarted` (solo statistiche) |
| `RecordGameStoppedAsync(...)` | sessione `Open` | evento `GameStopped` |
| `PauseAsync(sessionId, Actor operatore)` | `Open`, non in pausa | evento `Paused`; comando `PauseSession` |
| `ResumeAsync(sessionId, Actor operatore)` | `Open`, in pausa | evento `Resumed`; comando `ResumeSession` |
| `EndSessionAsync(sessionId, Actor actor, DateTimeOffset? occurredAt)` | `Open`; stato `SessionOpen` o `InGame` | se `actor` è il cliente (dall'agente): evento `CloseRequested` a `occurredAt`; poi evento `Closed` a `occurredAt ?? ora`; trigger `SessionEnded`; `Status = Closed`, `ClosedAt`; `AmountCents` = calcolo (5.3); comando `EndSession`. Ammessa anche con postazione offline (§3) |
| `SettleBillAsync(sessionId, bool paid, Actor operatore)` (D-19) | `Closed`, stato della postazione `Closing` | `PaymentStatus = Paid` (con `PaidAt/By`) oppure resta `Unpaid`; trigger `BillSettled`; comando **`BeginCleanup`** (Q28) |
| `MarkPaidAsync(sessionId, Actor operatore)` (PN-07) | `Closed`, `Unpaid` | `Paid`, `PaidAt/By` (nessun cambio di stato della postazione) |
| `GetBillAsync(sessionId) → BillView` | — | 5.4 |
| `GetOpenSessionAsync(stationId) → SessionView?` | — | per `Hello` e test |

Ogni metodo che modifica scrive un `AuditEntry` (`AccessRequestCreated`, `AccessRequestAccepted`, `SessionOpened`, `SessionPaused`, `SessionResumed`, `SessionEnded`, `BillSettled`, `SessionMarkedPaid`, …) con l'autore (NF-06, PN-14 in M3).

Dopo ogni modifica della sessione: `SessionUpdated(SessionView)` alla postazione (`IAgentClient`, piano 010), se `Online`.

### 5.2 Apertura e snapshot (TR-01, D-23)

`RateCentsPerHourSnapshot` = `StationRates` della postazione con `EffectiveFrom ≤ ora`, la più recente; se non esiste → `NoRateConfigured`, nessuna sessione. `MinimumMinutesSnapshot` = `Settings["Billing.MinimumMinutes"]`. `OpenedAt` = ora; evento `Opened` (`Source = Server`, `ActorId` = operatore). Il vincolo unico del piano 009 impedisce due sessioni aperte sulla stessa postazione anche in caso di concorrenza.

### 5.3 Calcolo

`Sessions/SessionBilling.cs`: carica gli eventi della sessione, li converte in `Domain.SessionEvent` (con i `SessionEventData` dai `PayloadJson`), costruisce `BillingPolicy(RateCentsPerHourSnapshot, MinimumMinutesSnapshot)` e chiama `BillingCalculator.Calculate(events, policy, timeProvider.GetUtcNow())`. Il valore di `AmountCents` salvato alla chiusura è una **cache**: ogni lettura del conto ricalcola dagli eventi (TR-04); se differisce dalla cache, `Warning` e `AuditEntry` `BillRecalculated` (succede solo con eventi tardivi, piano 013).

### 5.4 Viste

`Sessions/BillView.cs` (server, per M3 e i test): `SessionId`, `StationNumber`, `OpenedAt`, `TimeStartedAt`, `ClosedAt`, `EffectiveSeconds`, `BilledSeconds`, `MinimumApplied`, `PausedSeconds`, `RateCentsPerHour`, `MinimumMinutes`, `AmountCents`, `PaymentStatus`, `UnresolvedGaps`, `IsOverridden` (PN-06). `SessionView` (contratto del piano 010) per l'agente.

## 6. Criteri di accettazione

1. La sessione salva tariffa e minimo in vigore all'apertura; una nuova tariffa o un nuovo minimo inseriti durante la sessione non cambiano il conto. [TR-01, D-23]
2. Una sessione chiusa senza giochi costa esattamente il minimo (150 c a 3,00 €/h). [TR-02]
3. Il tempo parte dal primo gioco; un secondo avvio di gioco non lo sposta. [TR-03]
4. Il conto si ricalcola dagli eventi salvati: dopo un riavvio del server (nuova fabbrica sullo stesso database) l'importo di una sessione aperta è lo stesso, calcolato a `now`. [TR-04, NF-04]
5. Pausa e ripresa del gestore escludono l'intervallo; doppia pausa e ripresa senza pausa sono rifiutate. [TR-05]
6. Una richiesta di accesso non gestita scade dopo `AccessRequest.TimeoutSeconds`: `Expired`, postazione `Ready`, comando `DenyAccess(Expired)`. Una richiesta scaduta non si può accettare. [CV-03]
7. Accettazione → sessione aperta, `GrantAccess` all'agente; rifiuto → `Ready`, `DenyAccess(Rejected)`. [D-08, PN-02]
8. Apertura dal gestore e accettazione richiedono la postazione `Online` (Q27); la chiusura no. [D-08]
9. Chiusura del conto "pagato" o "da pagare dopo" → postazione in `Cleaning` e comando `BeginCleanup`; `MarkPaidAsync` più tardi segna il pagamento senza toccare lo stato. [D-19, PN-07]
10. Ogni operazione è nel registro con autore e scrive lo `StationStateEvent` corrispondente. [CV-01, NF-06]
11. Gli importi sono `long` in centesimi in tutto il percorso; nessun `double`/`float` in `Sessions/`. [TR-02]

## 7. Casi di test

Test d'integrazione con `TestDatabase` o `UnderdomeServerFactory` + `FakeAgent` + `FakeTimeProvider`. `T0` = 2026-12-12T15:00:00Z.

| Criterio | Tipo | Input | Atteso |
| --- | --- | --- | --- |
| 1 | xUnit `SessionSnapshotTests` | postazione 1 a 300; apertura a T0; nuova `StationRate` 500 a T0+10m; `Billing.MinimumMinutes` → 60 a T0+10m; primo gioco T0; chiusura T0+60m | `AmountCents` 300; `RateCentsPerHourSnapshot` 300, `MinimumMinutesSnapshot` 30. Trait `TR-01`, `D-23` |
| 2 | xUnit | apertura T0, chiusura T0+45m senza giochi | 150, `MinimumApplied` true. Trait `TR-02` |
| 2 bis | xUnit | postazione 11 (400): primo gioco T0, chiusura T0+20m | 200. Trait `TR-02` |
| 3 | xUnit | apertura T0, primo gioco T0+10m, secondo `RecordGameStartedAsync` T0+20m, chiusura T0+50m | 200; eventi `FirstGameStarted` ×1 e `GameStarted` ×1; stato passato a `InGame` una volta sola. Trait `TR-03` |
| 4 | xUnit | sessione aperta con primo gioco a T0; fabbrica distrutta e ricreata sulla stessa cartella; `now` = T0+45m | `GetBillAsync` → 225. Trait `TR-04`, `NF-04` |
| 5 | xUnit | pausa T0+20m, ripresa T0+35m, chiusura T0+60m; poi `PauseAsync` ×2 e `ResumeAsync` senza pausa | 225; `AlreadyPaused`, `NotPaused`. Trait `TR-05` |
| 6 | xUnit `AccessRequestTests` | richiesta a T0, `FakeTimeProvider` + 301 s, `ExpireAccessRequestsAsync`; poi `AcceptAccessRequestAsync` | `Expired`, `Ready`, `DenyAccess(Expired)` ricevuto da `FakeAgent`; accettazione → `Expired`. Trait `CV-03` |
| 7 | xUnit | richiesta → accettazione; nuova richiesta → rifiuto | `SessionOpen` + `GrantAccess` con `SessionId`; `Ready` + `DenyAccess(Rejected)`. Trait `D-08` |
| 8 | xUnit | postazione `Offline`: `OpenSessionAsync`, `AcceptAccessRequestAsync`; sessione aperta poi agente scollegato → `EndSessionAsync` | `StationOffline` ×2; chiusura riuscita, `EndSession` `Pending`. Trait `D-08` |
| 9 | xUnit | `SettleBillAsync(paid: false)` → `MarkPaidAsync`; altra sessione `SettleBillAsync(paid: true)` | `Cleaning` + `BeginCleanup`; `Unpaid` → `Paid` senza nuovi `StationStateEvent`. Trait `D-19`, `PN-07` |
| 10 | xUnit | dopo i test 6–9 | `AuditEntries` e `StationStateEvents` con autore per ogni operazione. Trait `CV-01`, `NF-06` |
| 11 | Ispezione (qa) | `Grep "double|float"` in `src/Underdome.Server/Sessions` | nessuna occorrenza |

**Casi obbligatori di `billing-rules`** a livello server (oltre ai 19 di dominio del piano 005), in `SessionBillingCasesTests` con `[Theory]` che passa dal servizio completo (apertura, eventi, chiusura, `GetBillAsync`): sotto il minimo 300/400 (20 min → 150/200), esattamente il minimo (150), 1 h 40 min 300/400 (500/667), 50 min a 400 (333), 1 h 12 min (360), 2 h 05 min (625), nessun gioco (150), pausa 15 su 60 (225), tariffa cambiata durante la sessione (300, test 1), eventi duplicati dopo riconnessione (300, nel piano 013 con eventi veri dell'agente), tempo prima del primo gioco 10 + 40 (200).

## 8. Vincoli e rischi

- **Regola 4 di `CLAUDE.md`**: il conto si ricava sempre dagli eventi; nessun contatore in memoria, nessun valore dell'agente usato per il conto.
- **Orologio**: `ExpiresAt` della richiesta usa l'ora del server (l'agente potrebbe avere un orologio sbagliato); l'`OccurredAt` degli eventi dell'agente è corretto dall'agente con lo scarto del `Hello` e controllato nel piano 013.
- **Transazioni**: un solo `SaveChanges` per operazione; i comandi partono dopo il commit (se il commit fallisce non parte nulla).
- **Pausa con postazione offline**: ammessa (è una decisione del gestore); il comando resta in attesa fino alla scadenza.
- Nessun impatto su anticheat.

## 9. Fuori ambito

- REST `/api/stations/{id}/sessions`, `/api/sessions/*`, `/api/access-requests/*` e notifiche `/hubs/panel` (M3).
- Correzioni manuali (`Adjusted`, PN-09) e risoluzione dei buchi (`GapResolved`, TR-06) dal pannello (M3; il calcolo li gestisce già, piano 005).
- Avviso orario di sessione (`Alerts.SessionHourly`, PN-05): M3, con il pannello.
- Resoconto del giorno, storico, CSV (PN-07, PN-08: M3).
- Ricezione degli eventi dall'hub (piano 013).

## 10. Stato

`implementato, in attesa di qa-engineer` (2026-12-11).

Note di implementazione (`server-engineer`):
- Implementati i servizi in `src/Underdome.Server/Sessions/`: `SessionOptions` + `SessionOptionsValidator` (`AccessRequests:SweepIntervalSeconds = 5` in `appsettings.json`, `ValidateOnStart()` dentro `HostRunner` con EventId `1002`), `BillView`, `SessionBilling` (`ISessionBilling`, solo `long`/`decimal`, delega a `BillingCalculator`, riallineamento cache `AmountCents` con `Warning` EventId `1263` e `AuditEntry` `BillRecalculated`), `SessionService` (`ISessionService` con risultati tipizzati `SessionOperationResult`/`SessionOperationStatus`, una sola transazione o partecipazione a transazione esterna, invio comandi e `SessionUpdated` solo dopo il commit, nessun accesso diretto a `station.CurrentState`), `AccessRequestExpiryService` (`BackgroundService` con attesa di `ApplicationStarted` e `TimeProvider`), `SessionsLog` (EventId `1250–1265`), `SessionsServiceCollectionExtensions` (`AddUnderdomeSessions` registrato in `Program.cs`).
- Estesi `AuditActions.cs` con le azioni di richieste di accesso, sessioni e conto e `docs/guides/server-install.md` con `AccessRequests:SweepIntervalSeconds`.
- Test di integrazione aggiunti in `tests/Underdome.Server.Tests/Sessions/` (`SessionSnapshotTests`, `AccessRequestTests`, `SessionLifecycleTests`, `SessionBillingCasesTests`): coperti criteri 1–11 e tutti i casi obbligatori di `billing-rules` attraverso il servizio completo.

**Verifica `qa-engineer` (2026-12-11): esito verificato.** Tutti i criteri 1–11 e i 13 casi obbligatori di `billing-rules` passati end-to-end; 0 occorrenze di `double`/`float`/`TotalSeconds`/`CurrentState =` in `src/Underdome.Server/Sessions/`; aggiunti 8 casi indipendenti in `tests/Underdome.Server.Tests/Sessions/QaSessionsTests.cs` (43/43 test `Sessions` verdi); prova eseguibile Release su `AccessRequests:SweepIntervalSeconds` invalido → `EventId 1002`, `EXIT_CODE=3`. Nessun difetto riscontrato.

**Stato finale: `chiuso` (2026-12-11).** Verificato da `qa-engineer`; non richiede `security-reviewer` dedicato (Q02, incluso come contesto nella revisione finale M2).

## Domande decise

| # | Domanda | Decisione (proposta approvata) |
| --- | --- | --- |
| Q27 | **Aprire una sessione su una postazione offline.** Se il gestore apre una sessione (o accetta una richiesta) mentre l'agente non è collegato, il server segnerebbe "sessione aperta" ma il cliente resterebbe davanti alla schermata di blocco. | Apertura e accettazione **richiedono la postazione `Online`**; pausa, ripresa e chiusura sono ammesse anche offline (la chiusura offline è già prevista in §3). |
| Q28 | **Come sa l'agente che il conto è chiuso e deve iniziare la pulizia (D-19).** L'elenco dei comandi di §4 non ha un comando per questo, e `SessionUpdated` è una notifica senza esito né riconsegna. | Aggiungere il comando **`BeginCleanup`** (con `SessionPayload`, scadenza 10 minuti), consegnato e confermato come gli altri: se l'agente è offline lo riceve al `Hello`. Aggiornare l'elenco chiuso di §4. Alternativa: l'agente avvia la pulizia quando riceve `SessionUpdated` con stato "conto chiuso" (meno affidabile). |
