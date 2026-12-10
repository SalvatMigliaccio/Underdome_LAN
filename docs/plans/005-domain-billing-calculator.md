# 005 – Dominio: eventi di sessione e calcolo dell'importo

## 1. Obiettivo

Implementare in `Underdome.Domain` i tipi degli eventi di sessione e `BillingCalculator`, la funzione pura che ricava tempo e importo dagli eventi salvati (§7 di `04-progettazione-tecnica.md`). I test si scrivono **prima** del codice, a partire dai casi fissati in questo piano.

## 2. Requisiti

- Milestone: **M2 – Server minimo**, casella "Sessioni a eventi e calcolo importo (TR-01..05) con test" (parte di dominio; la parte server è nel piano 012).
- Requisiti: **TR-02** (formula, minimo), **TR-03** (inizio al primo gioco), **TR-04** (tempo dagli eventi, duplicati), **TR-05** (pause), **TR-01** e **D-23** (tariffa e minimo dallo snapshot, qui come `BillingPolicy`), **TR-06** (buchi), **PN-09** (correzioni, solo nel calcolo). Decisione **D-06**.

## 3. Lato

**Condiviso** (`src/Underdome.Domain`, `tests/Underdome.Domain.Tests`). Codice puro, senza I/O né dipendenze da infrastruttura.

## 4. Implementatore

**`server-engineer`**.

### Piani della M2: ordine e dipendenze

| Ordine | Piano | Contenuto | Implementatore | Dipende da |
| --- | --- | --- | --- | --- |
| 1 | **005** (questo) | Eventi di sessione, `BillingCalculator` | `server-engineer` | — |
| 1 | 006 | Macchina a stati della postazione | `server-engineer` | — |
| 1 | 007 | Host: servizio di Windows, solo HTTPS, porta, cartelle, niente User Secrets | `server-engineer` | — |
| 2 | 008 | Certificato autogenerato, DPAPI | `server-engineer` | 007 |
| 2 | 009 | Persistenza EF Core + SQLite, migrazioni, seed | `server-engineer` | 005, 006, 007 |
| 3 | 010 | Registrazione agente, autenticazione, hub `/hubs/agent`, presenza, CLI di amministrazione | `server-engineer` | 008, 009 |
| 3 | 015 | Backup giornaliero | `server-engineer` | 009 |
| 4 | 011 | Stato delle postazioni e comandi | `server-engineer` | 006, 010 |
| 5 | 012 | Sessioni, richieste di accesso, conto | `server-engineer` | 005, 011 |
| 5 | 014 | Wake-on-LAN e sveglie programmate | `server-engineer` | 010, 011 |
| 6 | 013 | Ricezione eventi dell'agente e riconciliazione | `server-engineer` | 012 |

Parallelismi possibili: 005, 006 e 007 toccano file diversi (`Domain/Sessions`, `Domain/Billing` contro `Domain/Stations` e `Contracts/Stations`; 007 solo `Server`) e possono andare insieme. 015 può andare in parallelo con 010–014, e 014 con 012–013, a patto che le modifiche a `Program.cs` restino una riga per piano (ogni piano registra i propri servizi con un metodo di estensione `AddUnderdomeXxx()` / `MapUnderdomeXxx()` in un file suo). Se c'è un solo `server-engineer` alla volta, l'ordine consigliato è 005 → 006 → 007 → 008 → 009 → 010 → 011 → 012 → 013 → 014 → 015.

### Come si verifica la M2 senza pannello (M3) e senza agente (M4)

- Dominio (005, 006): solo xUnit.
- Server (007–015): xUnit con `WebApplicationFactory<Program>` e database SQLite su file temporaneo; l'agente è un **client SignalR finto** nei test (`Microsoft.AspNetCore.SignalR.Client` collegato al `TestServer`); il tempo con `FakeTimeProvider`; la rete del Wake-on-LAN con un mittente finto.
- **API del pannello rimandate a M3** (proposta di Q21): in M2 non c'è nessun endpoint REST che modifica dati, perché l'autenticazione dell'operatore con PIN (PN-14, SC-14) arriva in M3 e un endpoint di comando senza autenticazione permetterebbe a chiunque in LAN di sbloccare una postazione (proprio il rischio di SC-13). La logica sta in servizi applicativi (`ISessionService`, `ICommandService`, `IWakeService`) che M3 esporrà via REST; i test li chiamano direttamente. Le uniche operazioni amministrative necessarie prima di M3 (codice di registrazione, revoca del token, prova del Wake-on-LAN) passano da una riga di comando locale sul tablet, riservata agli amministratori di Windows (piani 010 e 014).
- Installazione reale sul tablet e prova del Wake-on-LAN: passi manuali con l'utente (piani 007, 008, 014, 015).

## 5. Progettazione

### 5.1 File

| File | Contenuto |
| --- | --- |
| `src/Underdome.Domain/Sessions/SessionEventType.cs` | `enum SessionEventType { Opened, FirstGameStarted, GameStarted, GameStopped, Paused, Resumed, GapDetected, GapResolved, Adjusted, CloseRequested, Closed }` (§2) |
| `src/Underdome.Domain/Sessions/SessionEvent.cs` | `public sealed record SessionEvent(Guid Id, SessionEventType Type, DateTimeOffset OccurredAt, long? Sequence = null, SessionEventData? Data = null);` |
| `src/Underdome.Domain/Sessions/SessionEventData.cs` | `public abstract record SessionEventData;` e i derivati `GameData(Guid? CatalogItemId, string? ProcessName)`, `GapDetectedData(DateTimeOffset From, DateTimeOffset To)`, `GapResolvedData(Guid GapEventId, bool Billable)`, `AdjustedData(string Reason, DateTimeOffset? NewStart, DateTimeOffset? NewEnd, long? AmountOverrideCents)` |
| `src/Underdome.Domain/Billing/BillingPolicy.cs` | `public sealed record BillingPolicy(long RateCentsPerHour, int MinimumMinutes)`; il costruttore lancia `ArgumentOutOfRangeException` se uno dei due è negativo |
| `src/Underdome.Domain/Billing/BillingResult.cs` | `public sealed record BillingResult(long EffectiveSeconds, long BilledSeconds, bool MinimumApplied, long AmountCents, long PausedSeconds, int UnresolvedGaps, bool IsOverridden, DateTimeOffset? TimeStartedAt, DateTimeOffset? EndedAt)`. `TimeStartedAt` ed `EndedAt` si aggiungono a §7: servono al conto (PN-06: inizio e fine) |
| `src/Underdome.Domain/Billing/BillingCalculator.cs` | `public static class BillingCalculator` con `public static BillingResult Calculate(IReadOnlyCollection<SessionEvent> events, BillingPolicy policy, DateTimeOffset now)`. Nessuno stato statico mutabile |
| `src/Underdome.Domain/Billing/TimeIntervals.cs` | `internal`: unione e intersezione di intervalli `[from, to)` su `DateTimeOffset` |

`SessionEventType` sta in `Domain` e non in `Contracts`: è il modello del conto, usato dal server e (in M4) dall'agente per la stima. I tipi di evento del protocollo agente↔server (`AgentEventType`) sono un'altra cosa e stanno in `Contracts` (piano 010).

### 5.2 Algoritmo (da §7, reso preciso)

1. **Duplicati**: si tiene un solo evento per `Id` (il primo incontrato). Ordine: `OccurredAt`, poi `Sequence` (gli eventi senza sequenza dopo quelli con sequenza), poi `Id`. Il risultato non dipende dall'ordine della collezione in ingresso.
2. **Coerenza dei dati**: un evento `GapDetected`, `GapResolved` o `Adjusted` senza il `Data` del tipo giusto fa lanciare `ArgumentException` con l'`Id` dell'evento nel messaggio. `GapDetectedData` con `To < From` idem.
3. **Inizio** `start`: `NewStart` dell'ultimo `Adjusted` che lo valorizza (Q05), altrimenti l'`OccurredAt` del primo `FirstGameStarted`. Senza entrambi: nessun tempo partito, `EffectiveSeconds = 0`, `TimeStartedAt = null`.
4. **Fine** `end`: `NewEnd` dell'ultimo `Adjusted` che lo valorizza (Q05), altrimenti l'`OccurredAt` di `Closed`, altrimenti `now`. Gli eventi successivi a `end` non incidono.
5. **Intervalli esclusi** = unione di:
   - pause: ogni `Paused` apre una pausa se non ce n'è già una aperta (un secondo `Paused` è ignorato); ogni `Resumed` chiude la pausa aperta (un `Resumed` senza pausa è ignorato); una pausa ancora aperta arriva fino a `end`;
   - buchi non fatturabili: `GapDetected` il cui ultimo `GapResolved` (per `GapEventId`) ha `Billable = false`.
6. `EffectiveSeconds` = secondi di `[start, end]` meno i secondi dell'unione degli esclusi intersecata con `[start, end]` (le sovrapposizioni tra pausa e buco non si sottraggono due volte); se `end ≤ start`, 0. Si lavora al secondo: `(long)Math.Floor((end - start).TotalSeconds)` è vietato perché usa `double`: si usano i `Ticks` divisi per `TimeSpan.TicksPerSecond` (divisione intera, gli eventi sono registrati al secondo).
7. `PausedSeconds` = secondi delle sole pause intersecate con `[start, end]`.
8. `UnresolvedGaps` = numero di `GapDetected` senza alcun `GapResolved`. I buchi non risolti si fatturano (regola 9 di `billing-rules`).
9. `BilledSeconds = max(EffectiveSeconds, MinimumMinutes × 60)`; `MinimumApplied = EffectiveSeconds < MinimumMinutes × 60`.
10. `AmountCents = (long)Math.Round(RateCentsPerHour × (decimal)BilledSeconds / 3600m, 0, MidpointRounding.AwayFromZero)`. Mai `double`.
11. **Correzione dell'importo**: se l'**ultimo** `Adjusted` (in ordine) ha `AmountOverrideCents`, quello è `AmountCents` e `IsOverridden = true`; tutti gli altri campi restano quelli calcolati (Q05).

### 5.3 Test (scritti prima del codice)

`tests/Underdome.Domain.Tests/Billing/BillingCalculatorTests.cs`, più un costruttore di eventi di supporto `tests/Underdome.Domain.Tests/Billing/SessionEventsBuilder.cs` (`Opened(at)`, `FirstGame(at)`, `Pause(at)`, `Resume(at)`, `Gap(from, to, out id)`, `ResolveGap(id, billable, at)`, `Adjust(...)`, `Closed(at)`, con `Id` = `Guid.CreateVersion7()` salvo dove il test lo fissa). Riferimento temporale `T0 = 2026-12-12T15:00:00Z`; salvo diverso, `Opened` e `FirstGameStarted` a `T0`, minimo 30.

## 6. Criteri di accettazione

1. I 19 casi di §7 passano con i valori attesi. [TR-02, TR-01, TR-03, TR-04, TR-05, TR-06, PN-09]
2. Il calcolo non usa mai `double` né `float`: nessuna occorrenza in `src/Underdome.Domain/Billing` e `src/Underdome.Domain/Sessions`. [TR-02]
3. Senza `FirstGameStarted` si fattura esattamente il minimo. [TR-02]
4. Il tempo tra `Opened` e `FirstGameStarted` non si paga; pause e buchi non fatturabili si sottraggono una sola volta anche se si sovrappongono. [TR-03, TR-05, TR-06]
5. Eventi duplicati (stesso `Id`) e ordine di ingresso diverso danno lo stesso risultato. [TR-04]
6. Le regole su correzioni multiple e pause incoerenti di 5.2 (punti 3, 4, 5, 11) sono coperte da test. [PN-09, TR-05]
7. La tariffa viene solo da `BillingPolicy`: nessun evento porta una tariffa. [TR-01, D-23]
8. Input non valido (politica negativa, dati di evento mancanti) lancia eccezioni tipizzate con un messaggio che cita l'evento. [TR-04]
9. `Underdome.Domain` continua a non referenziare infrastruttura (test di architettura esistenti verdi). [D-03]
10. Ogni test ha `[Trait("Req", …)]` con almeno un ID; build senza warning.

## 7. Casi di test

Tutti xUnit in `Underdome.Domain.Tests`, nome `Calculate_<Scenario>_<Atteso>`.

| # | Trait | Input (tariffa c/h; eventi) | Atteso |
| --- | --- | --- | --- |
| 1 | TR-02 | 300; `Closed` T0+20m | `AmountCents` 150, `EffectiveSeconds` 1200, `BilledSeconds` 1800, `MinimumApplied` true |
| 2 | TR-02 | 400; `Closed` T0+20m | 200 |
| 3 | TR-02 | 300; `Closed` T0+30m | 150, `MinimumApplied` false |
| 4 | TR-02 | 300; `Closed` T0+1h40m | 500 |
| 5 | TR-02 | 400; `Closed` T0+1h40m | 667 (666,67) |
| 6 | TR-02 | 400; `Closed` T0+50m | 333 (333,33) |
| 7 | TR-02 | 300; `Closed` T0+1h12m | 360 |
| 8 | TR-02 | 300; `Closed` T0+2h05m | 625 |
| 9 | TR-02 | 300; `Opened` T0, nessun gioco, `Closed` T0+45m | 150, `EffectiveSeconds` 0, `TimeStartedAt` null |
| 10 | TR-05 | 300; `Paused` T0+20m, `Resumed` T0+35m, `Closed` T0+60m | 225, `PausedSeconds` 900 |
| 11 | TR-01 | stessi eventi (`Closed` T0+60m) con politica 300 e poi 500 | 300 e 500: conta solo la politica (il cambio di tariffa reale si prova nel piano 012) |
| 12 | TR-04 | 300; `FirstGameStarted` ×3 stesso `Id`, `GameStarted`/`GameStopped` ripetuti, `Closed` T0+60m ×2 stesso `Id` | 300 |
| 13 | TR-03 | 300; `Opened` T0, `FirstGameStarted` T0+10m, `Closed` T0+50m | 200, `TimeStartedAt` T0+10m |
| 14 | TR-05 | 300; `Opened` T0, `Paused` T0+5m, `FirstGameStarted` T0+10m, `Resumed` T0+15m, `Closed` T0+70m | 55 min → 275, `PausedSeconds` 300 |
| 15 | TR-06 | 300; `Closed` T0+60m, `GapDetected` T0+20m→T0+40m, `GapResolved(Billable=false)` | 200, `UnresolvedGaps` 0 |
| 16 | TR-06 | come 15 senza `GapResolved` | 300, `UnresolvedGaps` 1 |
| 17 | PN-09 | 300; `Closed` T0+60m, `Adjusted(AmountOverrideCents=1000)` | 1000, `IsOverridden` true, `EffectiveSeconds` 3600 |
| 18 | TR-02 | 300; nessun `Closed`, `now` = T0+45m | 225, `EndedAt` = now |
| 19 | TR-02 | 300; `Closed` T0+40m30s | 203 (202,5 arrotondato a metà verso l'alto) |
| 20 | TR-06 | come 15 con `Billable = true` | 300, `UnresolvedGaps` 0 |
| 21 | TR-06 | `GapResolved` false e poi `GapResolved` true sullo stesso buco | 300 (vale l'ultimo) |
| 22 | TR-05 | 300; `Paused` T0+50m senza `Resumed`, `Closed` T0+60m | 250 |
| 23 | TR-05, TR-06 | 300; `Closed` T0+60m, pausa T0+10m→T0+20m, buco non fatturabile T0+15m→T0+25m | unione 15 min → 45 min → 225 |
| 24 | TR-05 | `Paused` due volte (T0+10m, T0+15m), un `Resumed` T0+20m, `Resumed` in più T0+30m; `Closed` T0+60m | pausa 10 min → 250 |
| 25 | PN-09 | `Closed` T0+90m, `Adjusted(NewEnd = T0+60m)` | 300, `EndedAt` T0+60m |
| 26 | PN-09 | `Adjusted(NewStart = T0+30m)` poi `Adjusted(NewEnd = T0+90m)`; `Closed` T0+120m | `start` T0+30m (per campo), `end` T0+90m → 300 |
| 27 | PN-09 | `Adjusted(AmountOverrideCents=1000)` poi `Adjusted(NewEnd=…)` senza importo | importo ricalcolato, `IsOverridden` false (Q05) |
| 28 | TR-02 | `BillingPolicy(-1, 30)` e `(300, -1)` | `ArgumentOutOfRangeException` |
| 29 | TR-04 | `GapDetected` senza `GapDetectedData` | `ArgumentException` con l'`Id` |
| 30 | TR-02 | sessione aperta, `now` prima di `FirstGameStarted` | `EffectiveSeconds` 0 → 150 |
| 31 | TR-02 | minimo 0, nessun gioco | 0 |
| 32 | TR-04 | eventi del caso 14 mescolati in 5 ordini diversi | risultato identico |
| 33 | TR-04 | due `FirstGameStarted` con `Id` diversi (T0+5m e T0+10m) | vale il primo (T0+5m) |

Casi obbligatori di `billing-rules`: sono i casi 1–13 (tutti presenti).

Criterio 2: ispezione (`Grep "double|float"` nelle cartelle indicate → nessuna occorrenza). Criterio 9: `ArchitectureTests` esistenti.

## 8. Vincoli e rischi

- **Soldi e tempo** (regola 4 di `CLAUDE.md`): solo `long` e `decimal`. `TimeSpan.TotalSeconds` è `double`: non usarlo.
- **Domain puro**: nessun `DateTime.Now`, nessun `TimeProvider` dentro `BillingCalculator` (riceve `now` da chi lo chiama, come in §7).
- **Precisione**: gli eventi arrivano al secondo; se arrivassero frazioni di secondo, la divisione intera dei tick tronca. È voluto (regola 7 di `billing-rules`: precisione al secondo).
- Nessun impatto su anticheat, privilegi, segreti.

## 9. Fuori ambito

- Persistenza degli eventi, snapshot di tariffa e minimo, servizi di sessione (piani 009, 012).
- Stima lato agente (M4) e visualizzazione (TR-07, M5).
- Validazione che `FirstGameStarted` riguardi una voce `Kind = Game` (serve il catalogo, M3; vedi Q29).

## 10. Stato

`implementato, in attesa di qa-engineer` (2026-12-10).

- Approvato il 2026-12-10. L'utente ha approvato in blocco tutte le proposte delle domande aperte (Q01–Q35), comprese le correzioni alla progettazione Q06 (`AgentRestarted`, D-26), Q28 (`BeginCleanup`, D-27) e Q26 (`Lock`, D-28).
- Implementato da `server-engineer` il 2026-12-10. I test sono stati scritti prima del codice (la build dei test falliva con 36 errori, cioè tipi mancanti), poi è venuta l'implementazione. `tests/Underdome.Domain.Tests/Billing`: 45 test, tutti verdi; `dotnet build Underdome.sln` con 0 avvisi; `./scripts/ci.ps1` verde.
- Precisazioni di implementazione, nessuna fuori dal piano:
  - Duplicati (5.2.1): prima l'ordinamento deterministico, poi si tiene il primo evento per `Id`. Così "il primo incontrato" non dipende dall'ordine in ingresso.
  - "Gli eventi successivi a `end` non incidono" (5.2.4) vale per pause e buchi, che si intersecano con `[start, end]`. Le correzioni (`Adjusted`) e le decisioni sui buchi (`GapResolved`) valgono anche se registrate dopo la chiusura: casi 25–27 e test `Calculate_GapResolvedAfterClose_StillApplies`.
  - Un `GapResolved` che punta a un buco inesistente si ignora.
  - Test aggiunti oltre i 33 casi: nessuna proprietà di tariffa o minimo negli eventi (criterio 7), dati del tipo sbagliato, `GapResolved` dopo la chiusura, `NewStart` senza `FirstGameStarted`, spareggio per `Sequence`, eventi dopo la fine, lista vuota, argomenti null.
- **Verifica `qa-engineer` (2026-12-10): esito verificato.** Tutti i 33 casi di §7 esistono con l'atteso del piano e passano; importi ricalcolati a mano (casi 5, 6, 14, 19, 23, 26). Criterio 2: nessun `double`/`float`/`TotalSeconds` in `Billing` e `Sessions`. Criterio 10: ogni test ha `[Trait("Req", …)]`. Prove negative sul calcolo (file ripristinato, SHA-256 identico): arrotondamento `ToEven` e intervalli esclusi senza unione vengono rilevati; **togliere la deduplicazione e ordinare prima gli eventi senza sequenza non veniva rilevato**, e lo spareggio per `Sequence` era rilevato solo per caso (`Guid.CreateVersion7` nello stesso millisecondo non ha un ordine garantito). Aggiunti 3 test con `Id` fissi in `tests/Underdome.Domain.Tests/Billing/BillingCalculatorOrderingTests.cs` (`GapDetected` duplicato contato una volta, sequenza prima dell'`Id`, eventi senza sequenza dopo, TR-04/TR-06): ora le tre prove negative falliscono. `./scripts/test.ps1` verde: .NET 714 (Domain 654, Server 58, Agent 2), Vitest 20, Pester 52, 0 falliti, 0 saltati. Stato: `testato`.

## Domande decise

Le domande sono numerate per tutta la M2 (Q01…Q35). Qui le trasversali e quelle del calcolo; le altre nei piani 006–015.

| # | Domanda | Decisione (proposta approvata) |
| --- | --- | --- |
| Q01 | **Librerie della M2.** Quali pacchetti aggiungere (gestione centralizzata, lock file)? | `Microsoft.EntityFrameworkCore.Sqlite` e `Microsoft.EntityFrameworkCore.Design` (solo `PrivateAssets=all`) **10.0.x**, ultima patch alla data, allineata al runtime; strumento `dotnet-ef` della stessa versione come strumento locale (`.config/dotnet-tools.json`); `System.Security.Cryptography.ProtectedData` 10.0.x per DPAPI; nei test `Microsoft.AspNetCore.SignalR.Client` (lo userà anche l'agente in M4), `Microsoft.Extensions.TimeProvider.Testing` (`FakeTimeProvider`) e `Microsoft.Extensions.Diagnostics.Testing` (`FakeLogger`, per verificare che i segreti non finiscano nei log). **Niente NSubstitute** in M2: bastano falsi scritti a mano (mittente WoL, orologio, notifiche); si rivaluta in M4. Niente Serilog, Polly, MediatR, AutoMapper. |
| Q02 | **Revisione di `security-reviewer`.** Per piano o a fine milestone? | Revisione dedicata per **008** (certificato, DPAPI) e **010** (registrazione e autenticazione degli agenti), che sono i punti più delicati; una revisione unica a fine M2 per 007, 009, 011, 013, 014 (rete, comandi, eventi). 005, 006, 012, 015 non toccano agente, rete o credenziali e non ne hanno bisogno, ma rientrano nella revisione finale come contesto. |
| Q03 | **Aggiunte a `04-progettazione-tecnica.md`.** I piani della M2 aggiungono dettagli non presenti in §2–§4: `TimeStartedAt`/`EndedAt` in `BillingResult`; trigger `AgentRestarted` (Q06); colonne `Station.EnrollmentCodeHash`, `EnrollmentCodeExpiresAt`, `LastAgentSequence` e `WakeSchedule.LastFiredAt`; `ProtocolVersion` in `AgentHello` e `ServerLastSequence` in `HelloResponse`; tipi di avviso `WakeFailed`, `BackupFailed`, `CertificateExpiring`, `ClockSkew`, `SessionGap`; comando `BeginCleanup` (Q28). | Approvarle insieme ai piani; la sessione principale aggiorna §2–§4 quando il piano relativo è chiuso. |
| Q04 | **Hash del PIN degli operatori** (serve in M3, si decide ora per non tornarci). §2 dice PBKDF2-SHA256 con sale e almeno 100 000 iterazioni. | API integrata `Rfc2898DeriveBytes.Pbkdf2` (nessuna libreria esterna), SHA-256, **600 000 iterazioni** (raccomandazione OWASP), sale casuale di 16 byte, formato versionato `v1$iterazioni$sale$hash` in Base64, confronto a tempo costante. Da misurare sul Surface (atteso < 0,5 s per login). Non si implementa in M2. |
| Q05 | **Correzioni multiple ed eventi incoerenti nel calcolo.** §7 dice "`NewStart` dell'ultimo `Adjusted`" e "se l'ultimo `Adjusted` ha `AmountOverrideCents`": se l'ultima correzione cambia solo la fine, l'inizio corretto prima va perso? E cosa fare con pause doppie o `Resumed` senza pausa? | **Orari per campo**: per `NewStart` e `NewEnd` vale l'ultima correzione che li valorizza, così una seconda correzione non annulla la prima. **Importo solo dall'ultima**: se l'ultima correzione non ha importo, l'importo torna calcolato (il gestore sta ricorreggendo gli orari). **Pause**: un secondo `Paused` mentre si è in pausa e un `Resumed` senza pausa si ignorano nel calcolo; il servizio del piano 012 li rifiuta comunque prima di salvarli. |

**Stato finale: `chiuso` (2026-12-10).** Verificato da `qa-engineer` (Esito: verificato); non richiede `security-reviewer` (Q02).
