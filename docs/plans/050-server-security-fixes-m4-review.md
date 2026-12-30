# 050 – Server: correzioni della revisione di sicurezza M4 (registro del 429, intervalli IPv6, riallineamento di "Riprova pulizia")

## 1. Obiettivo

Chiudere i tre rilievi lato server della revisione di sicurezza finale di M4: il rifiuto `rate-limited` (429) dell'importazione da indirizzo deve finire nel registro senza riempirlo; due intervalli IPv6 mancanti vanno vietati nell'elenco anti-SSRF; una postazione bloccata non deve più restare `Bloccata` sul server quando la risposta di "Riprova pulizia" si perde ma la pulizia è riuscita davvero.

## 2. Requisiti

- Milestone: **M4** (correzioni prima della chiusura; il piano 048 è un'estensione di M3, casella 4, corretta qui per scelta dell'utente).
- **Registro del 429** (piano 048, criterio 10; decisione dell'utente del 2026-12-18): **NF-06**, **PN-14**, **D-35**.
- **Intervalli IPv6** (piano 048 §5.3): **D-35**, **SC-13**, **SV-04**.
- **Riallineamento della pulizia** (piano 038, rischio residuo annotato): **SC-10**, **CV-01**, **CV-02**, **D-22**, **AG-03**, **TR-04** (stato ricavato da eventi salvati, mai da supposizioni), **NF-04**.

## 3. Lato

**Server**: `src/Underdome.Server`, `tests/Underdome.Server.Tests`. Nessuna modifica a `Underdome.Contracts`, `Underdome.Domain`, agente, shell o pannello.

## 4. Implementatore

**`server-engineer`**.

Ordine dei piani di questo giro: **050** (server) → **051** (agente e shell: ambiente) → **052** (agente: cartelle dati e "Riprova pulizia" da Pronta) → **053** (script d'installazione). 050 non dipende dagli altri e gli altri non dipendono da 050: il riallineamento della pulizia funziona già con il solo 050; il 052 aggiunge una difesa in più lato agente.

## 5. Progettazione

### 5.1 Registro del rifiuto `rate-limited` (piano 048, criterio 10)

Situazione attuale: il limitatore per operatore è nel middleware (`app.UseRateLimiter()` dopo `UseAuthentication`/`UseAuthorization`, in `Agents/AgentsServiceCollectionExtensions.cs`), e `limiter.OnRejected` scrive solo il corpo `{ error, code }` e `Retry-After`. Nessuna voce `MediaFetchFailed`.

Progettazione proposta (Q84, opzione A):

- **Nuovo** `Catalog/Remote/RemoteFetchRateLimitAudit.cs`: singleton `IRemoteFetchRateLimitAudit` con
  `bool TryReserve(Guid operatorId, DateTimeOffset now, TimeSpan window)`.
  - Restituisce `true` solo al **primo** rifiuto di quell'operatore in una finestra di soppressione lunga `window` (= `Catalog:RemoteFetch:RateLimit:WindowSeconds`), che parte dal rifiuto registrato; i rifiuti successivi nella stessa finestra restituiscono `false`.
  - Stato in un `ConcurrentDictionary<Guid, DateTimeOffset>` (operatore → fine finestra), con potatura delle voci scadute a ogni chiamata. Ora da `TimeProvider` (testabile con `FakeTimeProvider`). Nessuno stato `static` mutabile.
- **`OnRejected`** (solo per la policy `CatalogEndpoints.RemoteFetchRateLimitPolicy`), oltre a quanto fa già:
  1. ricava l'operatore con `PanelAuthentication.TryGetOperatorId(http.User, …)`; se manca (non dovrebbe accadere: l'autorizzazione `Admin` precede il limitatore) nessuna voce di registro, solo `Debug`;
  2. se `TryReserve` è vero, scrive con `IAuditWriter` (scoped, da `context.HttpContext.RequestServices`) l'azione **`MediaFetchFailed`**, `Actor.Operator(operatorId)`, `TargetType = "RemoteMedia"`, `TargetId = "(rate-limited)"`, dettagli `{ code: "rate-limited", permitLimit, windowSeconds, retryAfterSeconds }`. Il corpo della richiesta **non** si legge (nessun indirizzo, host o query nel registro);
  3. se `TryReserve` è falso: nessuna voce, log `Debug` `RemoteFetchRateLimitAuditSuppressed` (nuovo EventId di `CatalogLog`, primo libero dopo 1509);
  4. un errore di scrittura del registro non cambia la risposta (resta `429` con lo stesso corpo e `Retry-After`): log `Warning` `RemoteFetchRateLimitAuditFailed` (nuovo EventId, primo libero), senza dettagli della richiesta.
- Registrazione del singleton in `Catalog/CatalogServiceCollectionExtensions.cs`.
- Il criterio 10 del piano 048 diventa: "ogni fallimento dopo la validazione dell'autorizzazione scrive `MediaFetchFailed`; per `rate-limited` al massimo una voce per operatore per finestra del limitatore".

### 5.2 Intervalli IPv6 (`Catalog/Remote/EgressAddressPolicy.cs`)

Aggiungere a `BlockedIpv6`:
- `::/96` (indirizzi IPv4-compatibili, deprecati; comprende `::/128` e `::1/128`, che restano per leggibilità);
- `::ffff:0:0:0/96` (IPv4 tradotti, SIIT, RFC 2765).

Restano costanti di sicurezza non disattivabili (048 §5.3). Aggiornare la tabella IPv6 del piano 048 nella documentazione del server (`src/Underdome.Server/README.md`, sezione `Catalog:RemoteFetch`, se elenca gli intervalli).

### 5.3 Riallineamento di "Riprova pulizia" (`RetryCleanup`)

**Il problema.** Per `RetryCleanup` il server cambia stato (`Bloccata → Pulizia`) solo quando riceve `CommandResult(Succeeded)` (`CommandService.ApplySuccessEffectAsync`). Gli eventi della pulizia (`CleanupStarted`, poi `CleanupSucceeded`/`CleanupFailed`) viaggiano invece nella coda degli eventi (outbox). Se la risposta del comando si perde (postazione scollegata), succede uno di questi casi:
- (a) il comando scade sul server (`Expired`, 30 s) prima della riconnessione: alla riconnessione `CleanupSucceeded` arriva con il server in `Bloccata` ed è rifiutato (`TransitionNotAllowed`). Agente `Pronta`, server `Bloccata`; un nuovo "Riprova pulizia" viene rifiutato dall'agente con `not-allowed-in-state`;
- (b) il comando è ancora valido e viene riconsegnato al `Hello`, ma gli eventi arrivano **prima** dell'esito rimandato: `CleanupSucceeded` è rifiutato, poi l'esito `Succeeded` porta il server in `Pulizia`, dove resta: agente `Pronta`, server `Pulizia`, nessun comando del pannello ammesso.

**Scelta (Q85, opzione A): il server collega gli eventi della pulizia al comando `RetryCleanup` che li ha causati.** Alla ricezione di `CleanupStarted` con la postazione in `Bloccata`, il server cerca il `RetryCleanup` emesso dal gestore dopo l'ingresso in `Bloccata` e, se lo trova, applica lì la transizione `RetryCleanup` (attribuita al gestore che ha emesso il comando) e chiude il comando. Poi `CleanupSucceeded` porta a `Pronta` con la transizione normale `Pulizia → Pronta`.

Motivi:
- **Nessuno sblocco gratuito**: la postazione torna `Pronta` solo con un evento `CleanupSucceeded` dell'agente autenticato, preceduto da `CleanupStarted`, cioè da una pulizia eseguita davvero; senza comando del gestore non cambia nulla (resta `Bloccata`, D-22).
- **Macchina a stati invariata**: si usano le transizioni già ammesse in `Underdome.Domain` (`Bloccata --RetryCleanup (Operator)--> Pulizia`, `Pulizia --CleanupSucceeded (Agent)--> Pronta`); ogni passo produce uno `StationStateEvent` con autore e motivo (CV-01).
- **Ordine indifferente**: funziona sia se arriva prima l'esito del comando (il server è già in `Pulizia`, `CleanupStarted` resta solo registro come oggi) sia se arrivano prima gli eventi (il comando viene chiuso dagli eventi e l'esito rimandato trova `AlreadyFinal`). SignalR elabora le invocazioni di una connessione una alla volta, quindi esito ed eventi non si sovrappongono.
- Le due proposte del revisore sono scartate (dettagli in Q85): riallineare al `Hello` sull'ultimo `CleanupSucceeded` richiederebbe un campo nuovo nei contratti e la fiducia in una dichiarazione dell'agente, solo alla riconnessione; rispondere `Succeeded` da `Pronta` senza ripetere la pulizia porterebbe il server in `Pulizia` senza un `CleanupSucceeded` successivo (caso b) oppure richiederebbe uno sblocco senza evento.

Progettazione:

- **Nuovo** `Commands/RetryCleanupCorrelation.cs`, funzione pura (test scritti **prima** del codice):

  ```text
  static RetryCleanupCandidate? Select(
      IReadOnlyList<RetryCleanupCandidate> candidates,  // RetryCleanup della postazione
      DateTimeOffset blockedSince,                      // ultimo ingresso in Blocked
      DateTimeOffset eventOccurredAt,                   // OccurredAt di CleanupStarted
      TimeSpan skew)                                    // Agents:MaxClockSkewSeconds
  record RetryCleanupCandidate(Guid CommandId, DateTimeOffset IssuedAt, CommandStatus Status, Guid? IssuedBy)
  ```

  Regole: ammessi solo i candidati con `Status` in `Pending`, `Delivered` o `Expired` (Q86; mai `Succeeded`, `Failed`, `Rejected`), `IssuedBy` non nullo, `IssuedAt >= blockedSince` e `IssuedAt <= eventOccurredAt + skew`. Fra questi vince il più recente (`IssuedAt`, poi `CommandId`). Nessun candidato → `null`.

- **`AgentEventIngestionService.HandleCleanupStarted`** diventa asincrono e riceve la `Station`:
  1. scrive come oggi la voce di registro `CleanupStarted`;
  2. se `station.CurrentState != Blocked` → nessun altro effetto (comportamento attuale);
  3. se `Blocked`: legge `blockedSince` = `OccurredAt` dell'ultimo `StationStateEvent` della postazione con `ToState = Blocked`, carica i `RetryCleanup` della postazione con `IssuedAt >= blockedSince` (proiezione su `RetryCleanupCandidate`) e chiama `RetryCleanupCorrelation.Select`;
  4. nessun candidato → log `Warning` `CleanupStartedWhileBlocked` (nuovo EventId in `AgentsLog`, primo libero), nessuna transizione: il `CleanupSucceeded` successivo verrà rifiutato come oggi;
  5. candidato trovato → `_stateService.ApplyAsync(stationId, StationTrigger.RetryCleanup, Actor.Operator(issuedBy), "event:CleanupStarted:retry-correlated", …)`. Se la transizione riesce:
     - comando `Pending`/`Delivered` → stato `Succeeded`, `CompletedAt = now`, voce `CommandCompleted` con dettagli `{ stationId, type: "RetryCleanup", outcome: "Succeeded", via: "event:CleanupStarted", eventId, sequence }`; notifica `NotifyCommandStatusChangedAsync` al pannello dopo il salvataggio;
     - comando `Expired` → lo stato del comando **non** cambia (uno stato finale resta finale); voce di registro nuova **`RetryCleanupReconciled`** (`AuditActions`) con `{ stationId, commandId, commandStatus: "Expired", eventId, sequence }`;
     - in entrambi i casi `NotifyStationChanged` come per le altre transizioni;
  6. tutto nella stessa unità di lavoro dell'evento (come gli altri gestori che chiamano `_stateService.ApplyAsync`): il comando si aggiorna come entità tracciata, non con `ExecuteUpdate` separato, così evento, transizione, comando e registro si salvano insieme o per niente.
- **`CommandService.CompleteAsync`**: nessuna modifica; un esito rimandato per un comando già chiuso dagli eventi restituisce `AlreadyFinal` senza seconda transizione (verificato dai test).
- `CleanupFailed` dopo la correlazione: `Pulizia → Bloccata` con avviso, come oggi.

### 5.4 File da creare e modificare

- **Creare**: `src/Underdome.Server/Catalog/Remote/RemoteFetchRateLimitAudit.cs`, `src/Underdome.Server/Commands/RetryCleanupCorrelation.cs`.
- **Modificare**: `Agents/AgentsServiceCollectionExtensions.cs` (`OnRejected`), `Catalog/CatalogServiceCollectionExtensions.cs`, `Catalog/CatalogLog.cs`, `Catalog/Remote/EgressAddressPolicy.cs`, `Agents/Ingestion/AgentEventIngestionService.cs`, `Agents/AgentsLog.cs`, `Persistence/AuditActions.cs` (`RetryCleanupReconciled`), `src/Underdome.Server/README.md`.
- **Nessuna migrazione** EF Core.
- Dopo la chiusura la sessione principale aggiorna `docs/04-progettazione-tecnica.md` §3 (riga `Bloccata`: "anche all'arrivo di `CleanupStarted` collegato a un `RetryCleanup` del gestore, se l'esito del comando si è perso") e il piano 048 (nota sul criterio 10).

## 6. Criteri di accettazione

1. Il primo `429 rate-limited` di un operatore scrive una voce `MediaFetchFailed` con l'operatore e `code = "rate-limited"`; i successivi dello stesso operatore entro `WindowSeconds` non scrivono voci; dopo la finestra il primo rifiuto scrive di nuovo. Un operatore diverso ha la sua finestra. [NF-06, PN-14]
2. La voce del 429 non contiene indirizzo, host, percorso, query né corpo della richiesta; la risposta resta `429` con `{ error, code }` e `Retry-After`, anche se la scrittura del registro fallisce. [NF-06, D-35]
3. `::/96` e `::ffff:0:0:0/96` sono vietati con `AllowIpv6 = true`; gli IPv4 mappati (`::ffff:a.b.c.d`) continuano a essere convertiti e controllati come IPv4 (un IPv4 pubblico mappato resta ammesso). [D-35, SC-13, SV-04]
4. Postazione `Bloccata` sul server, `RetryCleanup` emesso dal gestore e ancora `Pending`/`Delivered`, eventi `CleanupStarted` + `CleanupSucceeded` arrivati **prima** dell'esito: il server passa `Bloccata → Pulizia → Pronta`, il comando è `Succeeded`, l'esito rimandato dopo è `AlreadyFinal` e non produce transizioni. [SC-10, CV-01, D-22]
5. Stesso caso con il comando già `Expired`: il server passa `Bloccata → Pulizia → Pronta`, il comando resta `Expired`, c'è la voce `RetryCleanupReconciled`. [CV-02, SC-10] (vale solo se Q86 = A)
6. Ordine normale (esito prima degli eventi): comportamento invariato, un solo passaggio `Bloccata → Pulizia`, nessuna voce `RetryCleanupReconciled`. [AG-03, CV-01]
7. Nessuno sblocco gratuito: `CleanupStarted` + `CleanupSucceeded` con postazione `Bloccata` **senza** un `RetryCleanup` emesso dopo l'ingresso in `Bloccata` (nessun comando, comando più vecchio del blocco, comando `Rejected`/`Failed`, comando senza `IssuedBy`) → nessuna transizione, `CleanupSucceeded` rifiutato con `TransitionNotAllowed`, avviso nel log. Con `CleanupFailed` al posto di `CleanupSucceeded` dopo la correlazione → `Bloccata` con avviso. [SC-10, D-22]
8. Ogni transizione dovuta alla correlazione produce uno `StationStateEvent` con autore il gestore che ha emesso il comando e motivo `event:CleanupStarted:retry-correlated`. [CV-01, NF-06]
9. Nessuna regressione: test esistenti di ingestione, comandi, catalogo remoto verdi; build senza warning. [NF-04]

## 7. Casi di test

Tutti xUnit in `tests/Underdome.Server.Tests`, `[Trait("Req", …)]`. Per la logica di correlazione (5.3) i test di `RetryCleanupCorrelationTests` si scrivono **prima** del codice.

| Criterio | Classe | Input | Atteso |
| --- | --- | --- | --- |
| 1 | `RemoteFetchRateLimitAuditTests` (`FakeTimeProvider`) | `TryReserve(op1)` ×3 a t=0, 1, 59 s con finestra 60 s; poi t=61 s; `TryReserve(op2)` a t=1 s | `true`, `false`, `false`; `true` a 61 s; `true` per op2. Trait `NF-06` |
| 1 | `RemoteMediaRateLimitAuditEndToEndTests` (WebApplicationFactory, `PermitLimit = 2`) | 5 `POST /api/media/from-url` dello stesso `Admin` in pochi secondi (gestore HTTP finto per le prime 2) | 2 risposte normali, 3 `429`; **una** voce `MediaFetchFailed` con `code = rate-limited` e `ActorId` dell'operatore. Trait `NF-06`, `PN-14` |
| 2 | stessa classe | indirizzo con `?token=SEGRETO`; `IAuditWriter` finto che lancia | nessuna voce né log con `SEGRETO` o con l'host; con il writer che lancia la risposta è ancora `429` con corpo e `Retry-After`, log `RemoteFetchRateLimitAuditFailed`. Trait `NF-06` |
| 3 | `EgressAddressPolicyTests` (teoria, `AllowIpv6 = true`) | `::7f00:1`, `::a00:1`, `::808:808`, `::ffff:0:7f00:1`, `::ffff:0:808:808`; `::ffff:8.8.8.8`; `2606:4700::1` | i primi cinque vietati; `::ffff:8.8.8.8` ammesso (IPv4 pubblico); `2606:4700::1` ammesso. Trait `SC-13` |
| 4–7 | `RetryCleanupCorrelationTests` (puro, **prima del codice**) | candidati: (a) uno `Delivered` dopo il blocco; (b) uno `Expired`; (c) `Rejected`; (d) `IssuedAt` prima di `blockedSince`; (e) `IssuedAt` oltre `eventOccurredAt + skew`; (f) `IssuedBy` nullo; (g) due validi | (a) selezionato; (b) selezionato; (c)–(f) `null`; (g) il più recente. Trait `D-22`, `SC-10` |
| 4 | `RetryCleanupReconciliationTests` (ingestione con DB in memoria) | `Bloccata`; `RetryCleanup` emesso e consegnato; `ReportEvents(CleanupStarted, CleanupSucceeded)`; poi `CommandResult(Succeeded)` dello stesso comando | stati `Blocked → Cleaning → Ready`; comando `Succeeded`; `CompleteAsync` restituisce `AlreadyFinal`; nessuna terza transizione. Trait `SC-10`, `CV-01` |
| 5 | stessa classe | come sopra ma il comando è scaduto (`ExpireDueAsync` con `FakeTimeProvider` + 31 s) prima degli eventi | `Ready`; comando `Expired`; voce `RetryCleanupReconciled`. Trait `CV-02` |
| 6 | stessa classe | `CommandResult(Succeeded)` prima, poi gli eventi | una sola transizione `Blocked → Cleaning` (da `command:RetryCleanup`), poi `Ready`; nessuna `RetryCleanupReconciled`. Trait `AG-03` |
| 7 | stessa classe (teoria) | `Bloccata` senza comando; con comando più vecchio del blocco; con comando `Rejected`; poi `CleanupStarted` + `CleanupSucceeded` | stato `Blocked`; `CleanupSucceeded` in `Rejected` con `TransitionNotAllowed`; log `CleanupStartedWhileBlocked`. Trait `SC-10`, `D-22` |
| 7 | stessa classe | correlazione riuscita, poi `CleanupFailed("x-failed")` | `Blocked`, avviso `CleanupFailed`. Trait `SC-10` |
| 8 | stessa classe | caso 4 | `StationStateEvent` `Blocked → Cleaning` con `ActorType = Operator`, `ActorId` = `IssuedBy`, `Reason = event:CleanupStarted:retry-correlated`. Trait `CV-01` |
| 9 | Suite | `./scripts/test.ps1` | tutto verde, 0 warning |

Casi obbligatori di `billing-rules`: non applicabili (nessun calcolo di tempo o importo cambia).

**Collaudo sul PC pilota (con l'utente, dopo `security-reviewer`):** postazione in `Bloccata` (consenso alla pulizia parziale assente, piano 038), poi impostare il consenso, scollegare il cavo di rete, premere "Riprova pulizia" dal pannello, ricollegare dopo più di 30 s: la postazione deve tornare `Pronta` sul pannello senza altri comandi. Annotare l'esito in `docs/06-collaudo-pilota.md`.

## 8. Vincoli e rischi

- **Correlazione troppo larga**: il server accetta `CleanupStarted` da `Bloccata` solo con un comando del gestore emesso dopo l'ingresso in `Bloccata`. Un agente compromesso che manda eventi falsi potrebbe già oggi dichiarare `CleanupSucceeded` da `Pulizia`: il modello di fiducia verso l'agente autenticato non cambia (SC-13).
- **Comandi `Expired` (Q86)**: un `RetryCleanup` scaduto senza essere mai consegnato non viene eseguito dall'agente, quindi non produce `CleanupStarted`; dopo un riavvio dell'agente il server esce da `Bloccata` con `AgentRestarted` prima degli eventi di pulizia. Non c'è un percorso noto in cui un comando scaduto mai eseguito venga collegato per errore.
- **Registro del 429 prima del filtro CSRF**: il limitatore gira prima del filtro CSRF del gruppo `/api`, quindi una richiesta senza token CSRF può produrre la voce del 429. È limitata a una voce per operatore per finestra e richiede comunque una sessione `Admin` valida (il cookie del pannello è `SameSite`): accettabile.
- **Memoria del limitatore del registro**: una voce per operatore, potata a ogni chiamata; gli operatori sono pochi.
- **Segreti**: nessun indirizzo, token o corpo nelle voci nuove.
- **Anticheat, privilegi (SC-01)**: nessun impatto, codice solo sul server.
- **Configurazione (NF-09)**: la finestra di soppressione riusa `Catalog:RemoteFetch:RateLimit:WindowSeconds`; la tolleranza della correlazione riusa `Agents:MaxClockSkewSeconds`. Nessun valore nuovo nel codice.
- Revisione **`security-reviewer`**: sì (rete in uscita, registro, stati della postazione).

## 9. Fuori ambito

- Lato agente di "Riprova pulizia" da `Pronta` (piano 052).
- Consegna affidabile e generale degli esiti dei comandi della famiglia B (per esempio `EnterMaintenance` da `Bloccata` con esito perso): da valutare in un piano futuro se il collaudo lo mostra.
- Spostare il limitatore dentro l'endpoint (Q84, opzione C).
- Modifiche al pannello.

## 10. Domande decise

| # | Domanda | Proposta consigliata | Alternative |
| --- | --- | --- | --- |
| Q84 | **Come registrare il 429 senza riempire il registro?** | **(A)** Una sola voce `MediaFetchFailed` per operatore per finestra del limitatore (la prima), scritta dal gestore dei rifiuti del limitatore; gli altri 429 della stessa finestra solo nel log di debug. Nessun indirizzo nella voce (il corpo non si legge). | **(B)** Una voce per ogni 429: criterio 10 alla lettera, ma una pagina impazzita o uno script con la sessione di Max può scrivere migliaia di voci, conservate 12 mesi (NF-06). **(C)** Spostare il limitatore dentro l'endpoint, dopo il filtro CSRF, e registrare come gli altri errori (con la stessa soppressione di A): più ordinato, ma cambia la progettazione del 048 (oggi uguale a `enroll` e `login`) e richiede più test. |
| Q85 | **Come si riallinea la postazione rimasta `Bloccata` sul server dopo una pulizia riuscita** (risposta di "Riprova pulizia" persa)? | **(A)** Il server collega `CleanupStarted` al "Riprova pulizia" del gestore e applica lì la transizione; la postazione diventa `Pronta` solo con il `CleanupSucceeded` che segue. Copre anche il caso in cui il server resterebbe in `Pulizia`. In più, nel piano 052, l'agente accetta "Riprova pulizia" anche da `Pronta` e ripete davvero la pulizia. | **(B)** Proposta 1 del revisore: al `Hello` l'agente dichiara l'ultima pulizia riuscita e il server si riallinea. Serve un campo nuovo nei contratti, il server si fida di una dichiarazione senza evento e funziona solo alla riconnessione. **(C)** Proposta 2 del revisore: l'agente risponde `Succeeded` quando è già `Pronta`, senza ripetere la pulizia. Il server passerebbe a `Pulizia` e ci resterebbe (il `CleanupSucceeded` è già stato scartato), oppure servirebbe uno sblocco senza evento di pulizia. |
| Q86 | **Vale anche se il comando "Riprova pulizia" è già scaduto** sul server (postazione scollegata per più di 30 s)? | **(A) Sì**: il comando resta `Expired` nello storico, ma gli eventi di pulizia vengono collegati comunque, con una voce di registro dedicata (`RetryCleanupReconciled`). È il caso più frequente (cavo staccato, Wi-Fi). | **(B) No**: solo comandi non scaduti. Nel caso scaduto la postazione resta `Bloccata` finché il gestore non preme di nuovo "Riprova pulizia", e la pulizia si ripete (piano 052). |

## 11. Stato

`implementato` (2026-12-18, `server-engineer`). Approvato il 2026-12-18. Risposte dell'utente: Q84 = A, Q85 = A, Q86 = A (tutte le opzioni consigliate, approvate in blocco).

### Note di implementazione

- **5.1 (criteri 1–2)**: `Catalog/Remote/RemoteFetchRateLimitAudit.cs` (`IRemoteFetchRateLimitAudit`, singleton registrato in `CatalogServiceCollectionExtensions`); `OnRemoteFetchRejectedAsync` in `Agents/AgentsServiceCollectionExtensions.cs` scrive `MediaFetchFailed` (`TargetId = "(rate-limited)"`, dettagli `code`, `permitLimit`, `windowSeconds`, `retryAfterSeconds`) e poi il corpo `{ error, code }`; l'ora viene dal `TimeProvider` dell'host. Nuovi EventId in `CatalogLog`: 1510 `RemoteFetchRateLimitAuditSuppressed` (Debug), 1511 `RemoteFetchRateLimitAuditFailed` (Warning), 1512 `RemoteFetchRateLimitNoOperator` (Debug, caso "operatore assente" del punto 1).
- **5.2 (criterio 3)**: `::/96` e `::ffff:0:0:0/96` aggiunti a `BlockedIpv6` in `EgressAddressPolicy.cs`; `src/Underdome.Server/README.md` aggiornato (il README non elencava gli intervalli: aggiunta una frase).
- **5.3 (criteri 4–8)**: `Commands/RetryCleanupCorrelation.cs` (test scritti prima, visti fallire in compilazione); `AgentEventIngestionService.HandleCleanupStartedAsync` + `CorrelateRetryCleanupAsync`; nuovo `AgentsLog.CleanupStartedWhileBlocked` (EventId 1364); `AuditActions.RetryCleanupReconciled`. La notifica `CommandStatusChanged` al pannello parte dopo il commit dell'evento (nuovo campo `CommandStatusToNotify` negli esiti interni). Voci `CommandCompleted` e `RetryCleanupReconciled` con autore `Agent` (la postazione che ha mandato l'evento); `RetryCleanupReconciled` ha `TargetType = "Station"`. Se non esiste alcun `StationStateEvent` verso `Blocked` (stato impostato fuori dal servizio degli stati) non si collega nulla: avviso 1364.
- **Test**: `Commands/RetryCleanupCorrelationTests.cs`, `Commands/RetryCleanupReconciliationTests.cs`, `Catalog/Remote/RemoteFetchRateLimitAuditTests.cs`, `Catalog/Remote/RemoteMediaRateLimitAuditEndToEndTests.cs`, casi nuovi in `Catalog/Remote/EgressAddressPolicyTests.cs`. Il caso 1 del par. 7 usa `ManualTimeProvider` (il progetto non ha `FakeTimeProvider`).
- **Da fare in chiusura** (sessione principale, par. 5.4): `docs/04-progettazione-tecnica.md` §3 e nota sul criterio 10 del piano 048.

`testato` (2026-12-18, `qa-engineer`): tutti i criteri automatici verificati; Commands/RetryCleanup*, Catalog/Remote/* e il nuovo `Catalog/Remote/QaRemoteMediaRateLimitPerOperatorTests.cs` (due operatori, una voce `MediaFetchFailed` ciascuno). `ci.ps1` verde e 3 ripetizioni di `dotnet test -c Release` verdi. Criteri da collaudare sul PC pilota: voci 11–16 di `docs/06-collaudo-pilota.md`.

**Nota (2026-12-18, piano 056):** Q86 = A vale solo per i comandi `Expired` consegnati all'agente prima della scadenza (`Commands.DeliveredAt`) e solo se `CleanupStarted` arriva entro `ExpiresAt + MaxClockSkewSeconds + Agents:RetryCleanupExpiredGraceSeconds` (Q95 = A). Il collaudo "cavo staccato prima di Riprova pulizia" di questo piano era sbagliato: con il comando mai consegnato la postazione deve restare `Bloccata` (D-22). La procedura corretta è nella sezione "Riprova pulizia" di `docs/guides/pilot-m4-agent-shell.md`.

**Stato finale: `chiuso` (2026-12-29).** M4 chiusa: QA verificato, revisione di sicurezza approvata con riserve (rilievi rimandati a M6 in `docs/02-piano-di-lavoro.md`), prova generale tablet + PC di Max riuscita (`docs/06-collaudo-pilota.md`).
