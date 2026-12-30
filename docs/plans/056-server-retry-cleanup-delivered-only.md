# 056 – Server: il riallineamento di "Riprova pulizia" vale solo per comandi consegnati davvero

## 1. Obiettivo

Correggere la correzione minore 6 della seconda revisione di M4: `RetryCleanupCorrelation.Select` (piano 050) accetta un `RetryCleanup` in stato `Expired` anche se non è mai stato consegnato all'agente. Il collegamento a un comando scaduto deve valere solo se il comando era stato consegnato prima della scadenza e se `CleanupStarted` arriva entro un intervallo massimo dopo la scadenza. Q86 = A resta valida per i comandi consegnati e poi scaduti.

## 2. Requisiti

- Milestone: **M4**, correzioni della seconda revisione (estende il piano 050).
- **SC-10**, **D-22** (da Bloccata si esce solo con un comando del gestore e una pulizia vera), **CV-01**, **CV-02**, **AG-03**, **TR-04** (stato ricavato da dati salvati), **NF-06**, **NF-09**.

## 3. Lato

**Server**: `src/Underdome.Server`, `tests/Underdome.Server.Tests`. Nessuna modifica a `Underdome.Contracts`, `Underdome.Domain`, agente o pannello. Guida `docs/guides/pilot-m4-agent-shell.md` (collaudo di "Riprova pulizia", vedi 5.5).

## 4. Implementatore

**`server-engineer`**. Indipendente dai piani 054 e 055: si può fare in qualunque momento del giro.

## 5. Progettazione

### 5.1 Il problema

`CommandService.ExpireDueAsync` porta a `Expired` sia i comandi `Pending` sia quelli `Delivered`: una volta scaduto, il server non sa più se il comando era arrivato all'agente. L'agente non esegue comandi scaduti (`CommandProcessor`, controllo di `ExpiresAt`), quindi un `RetryCleanup` mai consegnato non può aver causato una pulizia. Oggi però verrebbe scelto come candidato per qualunque `CleanupStarted` successivo, senza limiti di tempo (fino a un nuovo ingresso in `Bloccata`).

### 5.2 Dato salvato: `Command.DeliveredAt` (secondo Q95, opzione A)

- `Persistence/Entities/Command.cs`: nuova proprietà `DateTimeOffset? DeliveredAt` (ora del server della **prima** consegna riuscita).
- Migrazione EF Core `AddCommandDeliveredAt`: colonna nullable, stesso tipo e conversione delle altre date di `Commands` (come `IssuedAt`/`ExpiresAt`); righe esistenti a `NULL` (i comandi vecchi scaduti non si collegano più: accettato).
- `CommandService.MarkDeliveredAsync`: un solo `ExecuteUpdateAsync` atomico su `commandIds.Contains(c.Id) && (c.Status == Pending || (c.Status == Delivered && c.DeliveredAt == null))`, che imposta `Status = Delivered` e `DeliveredAt = c.DeliveredAt ?? now` (ora da `TimeProvider`). Uno stato finale non si sovrascrive mai (come oggi). Copre tutti i percorsi di consegna: emissione con postazione in linea, `TryDispatchAsync`, riconsegna al `Hello` (`AgentHub`, riga 261).
- `ExpireDueAsync` non tocca `DeliveredAt`.

### 5.3 Regola pura (`Commands/RetryCleanupCorrelation.cs`; test **prima** del codice)

```text
record RetryCleanupCandidate(Guid CommandId, DateTimeOffset IssuedAt, DateTimeOffset ExpiresAt,
                             DateTimeOffset? DeliveredAt, CommandStatus Status, Guid? IssuedBy)
static RetryCleanupCandidate? Select(
    IReadOnlyList<RetryCleanupCandidate> candidates,
    DateTimeOffset blockedSince,
    DateTimeOffset eventOccurredAt,
    TimeSpan skew,                 // Agents:MaxClockSkewSeconds
    TimeSpan expiredGrace)         // Agents:RetryCleanupExpiredGraceSeconds
```

Regole comuni (invariate dal 050): `IssuedBy` non nullo, `IssuedAt >= blockedSince`, `IssuedAt <= eventOccurredAt + skew`; vince il più recente (`IssuedAt`, poi `CommandId`).

Per stato:
- `Pending`, `Delivered`: ammessi come oggi (comando ancora valido; `Pending` copre la breve corsa tra l'invio e `MarkDeliveredAsync`).
- `Expired`: ammesso **solo** se
  1. `DeliveredAt` non è nullo **e** `DeliveredAt <= ExpiresAt` (consegnato prima della scadenza);
  2. `eventOccurredAt <= ExpiresAt + skew + expiredGrace` (intervallo massimo dopo la scadenza: l'agente esegue il comando prima di `ExpiresAt` secondo il suo orologio, quindi entro `skew`, e avvia la pulizia dopo aver provato a inviare l'esito, il che su una connessione caduta può richiedere fino al timeout dell'invio, coperto da `expiredGrace`).
- Ogni altro stato: escluso (come oggi).

### 5.4 Ingestione (`Agents/Ingestion/AgentEventIngestionService.CorrelateRetryCleanupAsync`)

- La proiezione dei candidati (riga 913) aggiunge `ExpiresAt` e `DeliveredAt`; la chiamata passa `expiredGrace`.
- Nuova opzione `Agents:RetryCleanupExpiredGraceSeconds` in `AgentOptions` (server) e `appsettings.json`, predefinita **60**, validata tra 0 e 600 (validatore delle opzioni esistente, avvio con codice 3 come le altre opzioni non valide).
- Se il solo candidato scartato è un `Expired` mai consegnato o fuori intervallo, il comportamento è quello di "nessun candidato": log `CleanupStartedWhileBlocked` (1364) e nessuna transizione. Aggiungere al messaggio di log un campo `reason` (`no-candidate` | `expired-not-delivered` | `expired-too-late`) calcolato da una funzione pura accanto a `Select` (`Explain`, stessi input) per la diagnosi sul pilota, senza dati della richiesta.
- Nessun'altra modifica: la voce `RetryCleanupReconciled` resta per i comandi `Expired` collegati.

### 5.5 Guida del pilota (secondo Q96, opzione A)

Il collaudo del piano 050 ("scollegare il cavo, premere Riprova pulizia, ricollegare dopo più di 30 s: la postazione torna Pronta") **non è corretto**: con il cavo già staccato il comando non arriva all'agente (resta `Pending`, oppure risulta `Delivered` su una connessione morta finché il server non se ne accorge), l'agente non pulisce e dopo la scadenza la postazione deve restare `Bloccata` (D-22); con questo piano è proprio il caso che non si collega più. Il caso "esito perso dopo l'esecuzione" non si riproduce a mano in modo affidabile ed è coperto dai test automatici del 050 e di questo piano.

L'implementatore scrive in `docs/guides/pilot-m4-agent-shell.md` una sezione **"Riprova pulizia (piani 050, 052, 056)"** al posto del passo 6 del collaudo 052 e del collaudo del 050, con:
1. caso normale: postazione `Bloccata` (consenso alla pulizia parziale assente), consenso impostato, "Riprova pulizia" dal pannello → `Pulizia` → `Pronta`;
2. cavo staccato **prima** di premere: dopo più di 30 s il comando è `Scaduto` sul pannello; ricollegato il cavo, la postazione resta `Bloccata`; nel registro del server `CleanupStartedWhileBlocked` assente (nessuna pulizia) oppure, se presente, con `reason` diverso da un collegamento; un nuovo "Riprova pulizia" porta a `Pronta`;
3. senza consenso alla pulizia parziale: "Riprova pulizia" → `Pulizia` → `Bloccata` con avviso (SC-10).
Ogni passo con caselle, comandi ed esiti attesi; annotazione dei risultati in `docs/06-collaudo-pilota.md`.

### 5.6 File da creare e modificare

- **Creare**: migrazione `Persistence/Migrations/<timestamp>_AddCommandDeliveredAt.cs` (+ Designer, snapshot aggiornato).
- **Modificare**: `Persistence/Entities/Command.cs`, `Commands/{CommandService,RetryCleanupCorrelation}.cs`, `Agents/Ingestion/AgentEventIngestionService.cs`, `Agents/{AgentOptions,AgentsLog}.cs`, validatore delle opzioni degli agenti, `appsettings.json`, `src/Underdome.Server/README.md` (nuova opzione); test esistenti `RetryCleanupCorrelationTests`, `RetryCleanupReconciliationTests` adattati al nuovo record.
- Dopo la chiusura la sessione principale aggiorna il piano 050 (nota: "Q86 = A solo per comandi consegnati, piano 056") e `docs/04-progettazione-tecnica.md` §3 se descrive il riallineamento.

## 6. Criteri di accettazione

1. Un `RetryCleanup` `Expired` con `DeliveredAt` nullo non viene mai collegato a `CleanupStarted`: nessuna transizione, `CleanupSucceeded` successivo rifiutato con `TransitionNotAllowed`, log `CleanupStartedWhileBlocked` con `reason = expired-not-delivered`. [SC-10, D-22]
2. Un `RetryCleanup` `Expired` consegnato prima della scadenza viene collegato se `CleanupStarted.OccurredAt <= ExpiresAt + MaxClockSkewSeconds + RetryCleanupExpiredGraceSeconds` (`Bloccata → Pulizia → Pronta`, comando `Expired`, voce `RetryCleanupReconciled`, come il criterio 5 del 050); oltre quel limite non viene collegato (`reason = expired-too-late`). [CV-02, SC-10] (Q86 = A)
3. `Pending` e `Delivered` non scaduti: comportamento del 050 invariato (criteri 4, 6, 7, 8 del 050 ancora verdi). [AG-03, CV-01]
4. `DeliveredAt` si imposta alla prima consegna riuscita (emissione in linea, `TryDispatchAsync`, riconsegna al `Hello`), non cambia alle riconsegne successive, non si imposta su comandi in stato finale. [NF-06, TR-04]
5. `Agents:RetryCleanupExpiredGraceSeconds` fuori da 0..600 → avvio rifiutato come le altre opzioni non valide; predefinita 60. [NF-09]
6. La migrazione si applica a un database con comandi esistenti (colonna `NULL`) senza perdita di dati. [NF-04]
7. La guida contiene la sezione di 5.5, il collaudo errato del 050 non c'è più. [D-15]
8. Suite verde, build senza warning. [NF-04]

## 7. Casi di test

Tutti xUnit in `tests/Underdome.Server.Tests`, `[Trait("Req", …)]`. I casi di `RetryCleanupCorrelationTests` si scrivono **prima** del codice e si vedono fallire.

| Criterio | Classe | Input (`skew` 120 s, `grace` 60 s, `ExpiresAt` = `IssuedAt` + 30 s) | Atteso |
| --- | --- | --- | --- |
| 1 | `RetryCleanupCorrelationTests` (puro) | (a) `Expired`, `DeliveredAt` nullo, evento a `ExpiresAt` − 5 s | `null`; `Explain` = `expired-not-delivered`. Trait `D-22` |
| 2 | stessa | (b) `Expired`, `DeliveredAt` = `IssuedAt` + 1 s, evento a `ExpiresAt` + 179 s; (c) lo stesso a `ExpiresAt` + 181 s; (d) `DeliveredAt` > `ExpiresAt` (dato incoerente) | (b) selezionato; (c) `null`, `expired-too-late`; (d) `null`. Trait `CV-02`, `SC-10` |
| 3 | stessa | (e) `Delivered` e (f) `Pending` con `DeliveredAt` nullo, evento a `ExpiresAt` + 500 s ma `IssuedAt` nel limite; (g) i casi (c)–(g) del 050 | (e), (f) selezionati come oggi; casi del 050 invariati. Trait `AG-03` |
| 3 | stessa | (h) uno `Expired` mai consegnato più recente e uno `Delivered` più vecchio | il `Delivered`. Trait `SC-10` |
| 1, 2 | `RetryCleanupReconciliationTests` (DB in memoria, `ManualTimeProvider`) | `Bloccata`; `RetryCleanup` emesso con postazione **non** in linea (resta `Pending`), scaduto con `ExpireDueAsync` + 31 s; poi `CleanupStarted` + `CleanupSucceeded` | stato `Blocked`; `CleanupSucceeded` rifiutato; log con `expired-not-delivered`; nessuna `RetryCleanupReconciled`. Trait `D-22` |
| 2 | stessa | come il caso 5 del 050 (consegnato, poi scaduto, eventi a `ExpiresAt` + 10 s) e una variante con eventi a `ExpiresAt` + 200 s | primo: `Ready` + `RetryCleanupReconciled`; secondo: `Blocked`, `expired-too-late`. Trait `CV-02` |
| 4 | `CommandServiceTests` | emissione con postazione in linea; `TryDispatchAsync` di un `Pending`; `MarkDeliveredAsync` due volte a ore diverse; `MarkDeliveredAsync` su un comando `Succeeded` | `DeliveredAt` = ora della prima consegna; invariato alla seconda; nessun cambio sul `Succeeded`. Trait `NF-06` |
| 4 | `AgentHubTests` (o integrazione esistente del `Hello`) | comando `Pending` riconsegnato al `Hello` | `Delivered` con `DeliveredAt` valorizzato. Trait `AG-03` |
| 5 | test delle opzioni degli agenti | `RetryCleanupExpiredGraceSeconds` = −1, 601, 0, 600 | primi due rifiutati, altri validi. Trait `NF-09` |
| 6 | test delle migrazioni (come i precedenti) | database alla migrazione precedente con un comando, poi `Migrate` | colonna presente, `NULL`, comando intatto. Trait `NF-04` |
| 7 | Revisione (qa) | guida | sezione presente |
| 8 | Suite | `./scripts/test.ps1` | verde, 0 warning |

Casi obbligatori di `billing-rules`: non applicabili (nessun calcolo di tempo o importo).

**Collaudo sul PC pilota (con l'utente, dopo `security-reviewer`):** sezione di 5.5.

## 8. Vincoli e rischi

- **"Consegnato" non vuol dire "ricevuto"**: `DeliveredAt` indica un invio riuscito dal server; su una connessione già morta che il server non ha ancora rilevato l'invio può riuscire senza che l'agente riceva nulla. In quel caso l'agente non pulisce e nessun `CleanupStarted` arriva: il collegamento non avviene comunque. Il vincolo resta la pulizia vera dell'agente autenticato (SC-13, modello di fiducia invariato).
- **Intervallo massimo**: `expiredGrace` troppo corto farebbe restare `Bloccata` una postazione che ha pulito davvero (il gestore preme di nuovo "Riprova pulizia", e la pulizia si ripete, 052); troppo lungo allarga la finestra di collegamento. 60 s copre il timeout d'invio dell'esito dell'agente.
- **Comandi vecchi**: i `RetryCleanup` già scaduti prima della migrazione non si collegano più; impatto nullo (il pilota non è in produzione).
- **Configurazione (NF-09)**: un'opzione nuova; nessun valore nel codice.
- **Anticheat, privilegi (SC-01), segreti**: nessun impatto.
- Revisione **`security-reviewer`**: sì (stati della postazione, comandi verso l'agente).

## 9. Fuori ambito

- Consegna affidabile generale degli esiti dei comandi (già fuori ambito nel 050).
- Lato agente (piani 052 e 054).
- Modifiche al pannello (il pannello mostra già `Scaduto`).

## 10. Stato

`testato` (2026-12-29, `qa-engineer`: esito verificato; suite del server 1327 verdi, aggiunto `RetryCleanupCorrelationTests.Qa056_GraceZero_LimitIsExpiresAtPlusSkewOnly`). Prima: `implementato` (2026-12-18, `server-engineer`). Approvato il 2026-12-18. Risposte dell'utente: Q95 = A, Q96 = A (opzioni consigliate, approvate in blocco).

### Note di implementazione

| Criterio | Dove |
| --- | --- |
| 1, 2, 3 | `Commands/RetryCleanupCorrelation.cs`: record con `ExpiresAt`/`DeliveredAt`, `Select(..., skew, expiredGrace)`, `Explain` con le costanti `ReasonNoCandidate`, `ReasonExpiredNotDelivered`, `ReasonExpiredTooLate` (`null` se un candidato si collega); `Agents/Ingestion/AgentEventIngestionService.CorrelateRetryCleanupAsync` (proiezione e motivo); `Agents/AgentsLog.CleanupStartedWhileBlocked` (1364) con il campo `Reason` |
| 4 | `Persistence/Entities/Command.DeliveredAt`; `Commands/CommandService.MarkDeliveredAsync` (unico `ExecuteUpdateAsync`, `DeliveredAt = DeliveredAt ?? now`, anche per righe `Delivered` senza data); `ExpireDueAsync` invariato |
| 5 | `Agents/AgentOptions.RetryCleanupExpiredGraceSeconds` con `[Range(0, 600)]` (validazione esistente, errore 1002 / codice 3); `appsettings.json` = 60; `src/Underdome.Server/README.md` e tabella di `docs/guides/server-install.md` |
| 6 | Migrazione `Persistence/Migrations/20261218215035_AddCommandDeliveredAt` (+ Designer, snapshot): colonna `INTEGER NULL` |
| 7 | `docs/guides/pilot-m4-agent-shell.md`, sezione "Riprova pulizia (piani 050, 052, 056)"; voce 15 di `docs/06-collaudo-pilota.md` e passo 6 del collaudo del piano 052 riscritti |
| 8 | Suite del server verde, build senza warning (vedi rapporto) |

Test: `RetryCleanupCorrelationTests` (scritti prima del codice, visti fallire in compilazione; casi a–h e `Explain`), `RetryCleanupReconciliationTests` (mai consegnato → `expired-not-delivered`; consegnato e scaduto a +10 s → `Ready`, a +200 s → `expired-too-late`; motivo `no-candidate` nei casi del 050), `CommandDeliveredAtTests` (criteri 4, 5, 6). `OperatorPersistenceTests` e `PreMigrationBackupTests` contano ora 7 migrazioni. `tests/Underdome.Server.Tests`: 1325 test verdi, build senza warning (agente e shell non compilati né testati: piano 054 in corso).

Scostamenti:
- `Explain` restituisce `null` quando `Select` collega un candidato; se ci sono più `Expired` esclusi vale il motivo del più recente.
- `TryDispatchAsync` è interno: il caso del criterio 4 si verifica dall'apertura della sessione (comando emesso nella transazione e inviato dopo il commit).
- Nei test di integrazione con eventi oltre 30 s dopo l'emissione l'orologio avanza a passi di 10 s con heartbeat, altrimenti la connessione dell'agente cade.
- **Il pannello non mostra lo stato dei comandi** (`CommandStatusChanged` è sottoscritto ma non usato) né il registro di controllo: la premessa di par. 9 ("il pannello mostra già `Scaduto`") non è vera. La guida si basa sullo stato della postazione e sull'evento 1364 dell'Event Log. Inoltre "Riprova pulizia" è disattivato con la postazione `Offline`: nel caso 2 il pulsante si preme subito dopo aver staccato il cavo, prima che il server se ne accorga.
- Da fare dalla sessione principale (par. 5.6): nota nel piano 050 e, se serve, `docs/04-progettazione-tecnica.md` §3.

## 11. Domande decise

| # | Domanda | Proposta consigliata | Alternative |
| --- | --- | --- | --- |
| Q95 | **Come capisce il server che un comando scaduto era stato consegnato all'agente?** | **(A) Una colonna nuova `DeliveredAt`** (migrazione del database), scritta alla prima consegna; il comando scaduto si collega solo se era stato consegnato prima della scadenza e se la pulizia parte entro 60 s (configurabili) più la tolleranza dell'orologio dopo la scadenza. | **(B) Solo l'intervallo massimo**, senza migrazione: più semplice, ma un comando mai consegnato si potrebbe ancora collegare se una pulizia parte poco dopo la scadenza. **(C) Mai i comandi scaduti**: niente migrazione, ma annulla la scelta Q86 = A già presa (il caso del cavo staccato dopo l'esecuzione richiederebbe di premere di nuovo "Riprova pulizia"). |

**Stato finale: `chiuso` (2026-12-29).** M4 chiusa: QA verificato, revisione di sicurezza approvata con riserve (rilievi rimandati a M6 in `docs/02-piano-di-lavoro.md`), prova generale tablet + PC di Max riuscita (`docs/06-collaudo-pilota.md`).
