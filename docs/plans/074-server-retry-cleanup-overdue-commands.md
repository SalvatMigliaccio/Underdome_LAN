# 074 – Server: "Riprova pulizia" Pending o Delivered oltre la scadenza trattati come scaduti (N-8)

## 1. Obiettivo

Chiudere il rilievo N-8: nel collegamento di un `CleanupStarted` in `Bloccata` a un "Riprova pulizia" (piani 050 e 056), un comando ancora `Pending` o `Delivered` ma già oltre `ExpiresAt` (perché `ExpireDueAsync` non è ancora passato) si valuta con le regole dei comandi `Expired` del 056, non come comando valido.

## 2. Requisiti

- Milestone **M6**, casella "Rilievi di sicurezza rimandati da M4" (N-8).
- **SC-10**, **D-22**, **CV-01**, **CV-02**, **AG-03**, **TR-04**, **NF-06**, **NF-09**, **Q86**, **Q95**.

## 3. Lato

**Server**: `src/Underdome.Server`, `tests/Underdome.Server.Tests`. Nessuna modifica a contratti, dominio, agente o pannello.

## 4. Implementatore

**`server-engineer`**. Indipendente dagli altri piani di M6.

## 5. Progettazione

### 5.1 Regola pura (`Commands/RetryCleanupCorrelation.cs`; test **prima** del codice)

- `Select` ed `Explain` ricevono un parametro in più `DateTimeOffset now` (ora del server all'ingestione, da `TimeProvider`).
- **Stato effettivo** di un candidato: `Pending` o `Delivered` con `now > ExpiresAt` → si tratta come `Expired`; altrimenti lo stato salvato. La scadenza è una nozione del server, quindi si confronta con l'ora del server, come fa `ExpireDueAsync`.
- Sullo stato effettivo si applicano le regole del 056 senza cambiamenti: `Expired` ammesso solo se `DeliveredAt` non nullo, `DeliveredAt <= ExpiresAt` e `eventOccurredAt <= ExpiresAt + skew + expiredGrace`; motivi `expired-not-delivered`, `expired-too-late`.
- Regole comuni invariate (`IssuedBy`, `IssuedAt >= blockedSince`, `IssuedAt <= eventOccurredAt + skew`, vince il più recente).

### 5.2 Ingestione

`AgentEventIngestionService.CorrelateRetryCleanupAsync` passa `now` (già disponibile). La voce `RetryCleanupReconciled` si scrive anche quando il candidato collegato era `Pending`/`Delivered` scaduto; lo stato salvato del comando non cambia qui (lo porterà a `Expired` `ExpireDueAsync`).

### 5.3 File

`Commands/RetryCleanupCorrelation.cs`, `Agents/Ingestion/AgentEventIngestionService.cs`; test `RetryCleanupCorrelationTests`, `RetryCleanupReconciliationTests`. Guida `docs/guides/pilot-m6-lockdown.md` §8 (breve: nessun passo manuale nuovo, rimando ai casi automatici e alla sezione "Riprova pulizia" della guida M4).

## 6. Criteri di accettazione

1. Un `RetryCleanup` `Pending` con `now > ExpiresAt` non viene mai collegato (`expired-not-delivered`). [SC-10, D-22]
2. Un `RetryCleanup` `Delivered` con `now > ExpiresAt` si collega solo se consegnato prima della scadenza e se l'evento è entro `ExpiresAt + skew + grace`; altrimenti `expired-too-late` o `expired-not-delivered`. [CV-02, Q86, Q95]
3. `Pending` e `Delivered` non ancora scaduti: comportamento del 056 invariato; tutti i test del 050 e del 056 verdi. [AG-03]
4. Suite verde, build senza warning. [NF-04]

## 7. Casi di test

Tutti xUnit, `[Trait("Req", …)]`. `skew` 120 s, `grace` 60 s, `ExpiresAt` = `IssuedAt` + 30 s.

| Criterio | Classe | Input | Atteso |
| --- | --- | --- | --- |
| 1 | `RetryCleanupCorrelationTests` | `Pending`, `DeliveredAt` nullo, `now` = `ExpiresAt` + 1 s, evento a `ExpiresAt` − 5 s | `null`, `expired-not-delivered`. Trait `D-22` |
| 2 | stessa | `Delivered`, `DeliveredAt` = `IssuedAt` + 1 s, `now` = `ExpiresAt` + 10 s, evento a `ExpiresAt` + 5 s; stesso con evento a `ExpiresAt` + 181 s; `Delivered` con `DeliveredAt` nullo (riga anteriore al 056) e `now` oltre la scadenza | selezionato; `expired-too-late`; `expired-not-delivered`. Trait `CV-02` |
| 3 | stessa | `Pending` e `Delivered` con `now` = `ExpiresAt` − 1 s; casi a–h del 056 con `now` prima della scadenza | come nel 056. Trait `AG-03` |
| 1, 2 | `RetryCleanupReconciliationTests` (DB in memoria, `ManualTimeProvider`, senza chiamare `ExpireDueAsync`) | `Bloccata`; `RetryCleanup` emesso con postazione non in linea (resta `Pending`); orologio a +31 s; `CleanupStarted` + `CleanupSucceeded` | stato `Blocked`, `CleanupSucceeded` rifiutato, motivo `expired-not-delivered`. Trait `D-22` |
| 2 | stessa | consegnato, orologio a +40 s senza `ExpireDueAsync`, eventi a `ExpiresAt` + 10 s | `Ready`, `RetryCleanupReconciled`. Trait `CV-02` |
| 4 | Suite | `./scripts/test.ps1` | verde |

Casi `billing-rules`: non applicabili.

**Collaudo sul PC pilota**: nessuno nuovo (il caso non si riproduce a mano in modo affidabile, come nel 056).

## 8. Vincoli e rischi

- Nessun dato nuovo né migrazione; nessuna opzione nuova (NF-09 invariato).
- Anticheat, privilegi, segreti: nessun impatto.
- Revisione **`security-reviewer`**: sì (stati della postazione e comandi verso l'agente).

## 9. Fuori ambito

- Aggiornamento dello stato salvato dei comandi (resta a `ExpireDueAsync`); modifiche al pannello (075).

## 10. Domande aperte

Nessuna.

## 11. Stato

`testato` (2026-12-30, `qa-engineer`). Verifica qa: criteri 1–4 coperti da test verdi; confine `ExpiresAt <= now` coerente con `ExpireDueAsync` e con l'invio dei comandi (`CommandService`).

Prima: `implementato` (2026-12-30, `server-engineer`). Prima: `approvato` (2026-12-30, utente). Risposte nella sezione "Decisioni dell'utente" qui sotto.

### Note di implementazione

| Criterio | Dove |
| --- | --- |
| 1, 2 | `Commands/RetryCleanupCorrelation.cs`: nuovo `EffectiveStatus(status, expiresAt, now)` (`Pending`/`Delivered` con `ExpiresAt <= now` → `Expired`); `Select` ed `Explain` con il parametro `DateTimeOffset now` dopo `eventOccurredAt`; `ClassifyStatus` e il filtro di `Explain` lavorano sullo stato effettivo, regole del 056 invariate |
| 1, 2 | `Agents/Ingestion/AgentEventIngestionService.CorrelateRetryCleanupAsync`: passa `now`; il comando collegato si chiude `Succeeded` solo se il suo stato effettivo è ancora `Pending`/`Delivered`; se è scaduto di fatto lo stato salvato non cambia e si scrive `RetryCleanupReconciled` (con `commandStatus` = stato salvato, es. `Delivered`) |
| 3 | Test del 050 e del 056 adattati con `now` prima della scadenza (`Now050`, `Now056`), tutti verdi; casi `Select074_NotYetOverdue_*` |
| 4 | Suite di `tests/Underdome.Server.Tests` verde (1350), build senza warning |

Test (scritti prima del codice, visti fallire in compilazione): `RetryCleanupCorrelationTests` `Select074_*` (Pending scaduto → `expired-not-delivered`; Delivered scaduto consegnato → selezionato, a `ExpiresAt` + 181 s → `expired-too-late`, senza `DeliveredAt` → `expired-not-delivered`; a `ExpiresAt` − 1 s come nel 056, a `ExpiresAt` esatto scaduto; Pending scaduto più recente e Delivered valido più vecchio → il Delivered) ed `EffectiveStatus074_*`; `RetryCleanupReconciliationTests` `OverduePendingNeverDelivered_*` e `OverdueDelivered_*` (servizio di scadenza fermo con `Commands:SweepIntervalSeconds = 3600`, senza `ExpireDueAsync`). Guida: `docs/guides/pilot-m6-lockdown.md` creata con lo scheletro del 069 §5.6 e la sola §8.

Scostamenti:
- Confine: 5.1 scriveva `now > ExpiresAt`, mentre `ExpireDueAsync` e l'invio dei comandi considerano scaduto già `ExpiresAt <= now`. **Decisione della sessione principale (2026-12-30):** allineato a `ExpiresAt <= now`, coerente con "come fa `ExpireDueAsync`" di 5.1. `EffectiveStatus` usa `now >= expiresAt`; test `Select074_ExactlyAtExpiry_IsOverdue` (a `now == ExpiresAt` un `Pending` è scaduto, `expired-not-delivered`) e righe a 0 s di `EffectiveStatus074_*`.
- Oltre a 5.1 serviva una modifica in ingestione non scritta esplicitamente: senza, un `Delivered` scaduto collegato sarebbe stato chiuso `Succeeded` invece di lasciare lo stato salvato e scrivere `RetryCleanupReconciled` come richiede 5.2.
- Nei test di integrazione il servizio periodico `CommandExpiryService` usa l'orologio finto: per "senza `ExpireDueAsync`" l'intervallo è portato a 3600 s solo in quei test.

## Decisioni dell'utente (2026-12-30)

Nessuna domanda aperta; approvato con il resto di M6.

**Stato finale: `chiuso` (2026-12-30).** M6 chiusa nello sviluppo: QA "verificato", revisione di sicurezza approvata (con riserve annotate). Collaudo sul PC pilota: `docs/guides/pilot-m6-lockdown.md`.
