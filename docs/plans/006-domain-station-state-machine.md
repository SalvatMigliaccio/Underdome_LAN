# 006 – Dominio: macchina a stati della postazione

## 1. Obiettivo

Implementare in `Underdome.Domain` la macchina a stati della postazione di §3 di `04-progettazione-tecnica.md` come funzione pura `StationStateMachine.Apply(state, trigger)`, con l'elenco chiuso delle transizioni ammesse, chi può farle scattare e la scelta dello stato all'avvio. I test si scrivono prima del codice.

## 2. Requisiti

- Milestone: **M2 – Server minimo** (base per "Sessioni a eventi" e "Hub agenti"; la persistenza degli stati è nel piano 011).
- Requisiti: **CV-01** (transizioni esplicite, ogni cambio è un evento: qui il modello, il salvataggio nel piano 011), **CV-02** (pulizia sempre prima di Pronta), **CV-03** (scadenza della richiesta), **TR-06** (ripresa dopo riavvio), **SC-10** (pulizia fallita → Bloccata), **TR-05** (pausa come attributo, non come stato). Decisioni **D-19**, **D-21**, **D-22**.

## 3. Lato

**Condiviso**: `src/Underdome.Contracts` (enum dello stato, viaggia nel protocollo) e `src/Underdome.Domain` (trigger e regole); test in `tests/Underdome.Domain.Tests`.

## 4. Implementatore

**`server-engineer`**. Può procedere in parallelo con 005 e 007 (vedi la tabella nel piano 005). Nessuna dipendenza.

## 5. Progettazione

### 5.1 File

| File | Contenuto |
| --- | --- |
| `src/Underdome.Contracts/Stations/StationState.cs` | `enum StationState { Off, Booting, Maintenance, Ready, AccessRequested, SessionOpen, InGame, Closing, Cleaning, Blocked }` con commento XML del nome italiano (Spenta, Avvio, Manutenzione, Pronta, RichiestaAccesso, SessioneAperta, InGioco, Chiusura, Pulizia, Bloccata). Valori numerici espliciti (`Off = 0`, …) perché viaggiano nel protocollo |
| `src/Underdome.Domain/Stations/StationTrigger.cs` | `enum StationTrigger { AgentStarted, AgentRestarted, BootCompletedNoSession, BootCompletedSessionOpen, BootCompletedInGame, BootCompletedMaintenance, AccessRequested, AccessRejected, AccessExpired, AccessCancelled, AccessAccepted, SessionOpened, FirstGameStarted, Paused, Resumed, SessionEnded, BillSettled, CleanupSucceeded, CleanupFailed, RetryCleanup, EnterMaintenance, MaintenanceCompleted, Shutdown }`. `BootCompleted(…)` di §3 diventa quattro trigger senza parametri, così `Apply` resta `(stato, trigger)` |
| `src/Underdome.Domain/Stations/ActorType.cs` | `enum ActorType { Operator, Agent, System, Client }` (come `StationStateEvent.ActorType` in §2) |
| `src/Underdome.Domain/Stations/Actor.cs` | `public sealed record Actor(ActorType Type, Guid? Id)` con fabbriche `Actor.System`, `Actor.Agent(stationId)`, `Actor.Client(stationId)`, `Actor.Operator(id)` |
| `src/Underdome.Domain/Stations/TransitionError.cs` | `enum TransitionError { NotAllowed, SourceNotAllowed }` |
| `src/Underdome.Domain/Stations/TransitionResult.cs` | `public readonly record struct TransitionResult(bool IsSuccess, StationState State, TransitionError? Error)`; `State` = nuovo stato se riuscita, stato invariato se rifiutata |
| `src/Underdome.Domain/Stations/StationTransition.cs` | `public sealed record StationTransition(StationState From, StationTrigger Trigger, StationState To)` |
| `src/Underdome.Domain/Stations/StationStateMachine.cs` | `public static class StationStateMachine` con: `TransitionResult Apply(StationState current, StationTrigger trigger)`; `TransitionResult Apply(StationState current, StationTrigger trigger, ActorType source)` (verifica anche la fonte); `IReadOnlyCollection<StationTransition> Transitions`; `IReadOnlySet<ActorType> AllowedSources(StationTrigger trigger)`. Tabelle in `FrozenDictionary`/`FrozenSet` costruiti una volta (immutabili) |
| `src/Underdome.Domain/Stations/BootDecision.cs` | `public static StationTrigger Decide(bool maintenanceRequested, bool hasOpenSession, bool timeStarted)`: sessione aperta con tempo partito → `BootCompletedInGame`; sessione aperta senza tempo → `BootCompletedSessionOpen`; altrimenti manutenzione richiesta → `BootCompletedMaintenance`; altrimenti `BootCompletedNoSession`. **La sessione ha la precedenza sulla manutenzione** (Q06). La userà l'agente in M4; il server la usa nei test di riconciliazione |

### 5.2 Transizioni ammesse (elenco chiuso)

| Da | Trigger | A | Fonti ammesse |
| --- | --- | --- | --- |
| Off | AgentStarted | Booting | Agent |
| Booting | BootCompletedNoSession | Cleaning | Agent |
| Booting | BootCompletedSessionOpen | SessionOpen | Agent |
| Booting | BootCompletedInGame | InGame | Agent |
| Booting | BootCompletedMaintenance | Maintenance | Agent |
| Ready | AccessRequested | AccessRequested | Client |
| AccessRequested | AccessRejected | Ready | Operator |
| AccessRequested | AccessExpired | Ready | System |
| AccessRequested | AccessCancelled | Ready | Client |
| AccessRequested | AccessAccepted | SessionOpen | Operator |
| Ready | SessionOpened | SessionOpen | Operator |
| SessionOpen | FirstGameStarted | InGame | Agent |
| SessionOpen | Paused, Resumed | SessionOpen | Operator |
| InGame | Paused, Resumed | InGame | Operator |
| SessionOpen | SessionEnded | Closing | Client, Operator |
| InGame | SessionEnded | Closing | Client, Operator |
| Closing | BillSettled | Cleaning | Operator, System |
| Cleaning | CleanupSucceeded | Ready | Agent |
| Cleaning | CleanupFailed | Blocked | Agent |
| Blocked | RetryCleanup | Cleaning | Operator |
| Blocked | EnterMaintenance | Maintenance | Operator |
| Ready | EnterMaintenance | Maintenance | Operator, System |
| Maintenance | MaintenanceCompleted | Cleaning | Agent |
| Ready, Maintenance, Blocked | Shutdown | Off | Operator, System |
| ogni stato tranne Off | AgentRestarted | Booting | Agent (Q06) |

Totale: 28 transizioni della tabella di §3 + 9 di `AgentRestarted` = **37**. Ogni altra coppia (stato, trigger) delle 10 × 23 = 230 è rifiutata con `NotAllowed`. Una coppia ammessa con fonte non ammessa è rifiutata con `SourceNotAllowed`.

`Paused`/`Resumed` non cambiano lo stato: la pausa è un attributo della sessione (TR-05), la sua coerenza (niente doppia pausa) la controlla il servizio di sessione (piano 012).

`AgentRestarted` copre il caso di §3 "spegnimento o mancanza di corrente durante una sessione": il server ha la postazione in `InGame`, l'agente si ripresenta dopo un riavvio. La tabella di §3 ammette `AgentStarted` solo da Spenta, quindi senza questo trigger la ripresa (TR-06) e la pulizia dopo un crash (CV-02) sarebbero transizioni rifiutate. È un'aggiunta a §3, vedi Q06.

## 6. Criteri di accettazione

1. Ognuna delle 37 transizioni ammesse dà lo stato di destinazione atteso. [CV-01]
2. Ognuna delle 193 coppie non ammesse è rifiutata con `NotAllowed` e lo stato resta invariato. [CV-01]
3. Le fonti non ammesse sono rifiutate con `SourceNotAllowed` (es. `AccessAccepted` da `Agent`, `CleanupSucceeded` da `Operator`). [SC-13, CV-01]
4. Da `Booting` senza sessione si va solo in `Cleaning`, mai direttamente in `Ready`; nessuna transizione porta in `Ready` se non da `Cleaning` o `AccessRequested`. [CV-02]
5. `CleanupFailed` porta in `Blocked`; da `Blocked` si esce solo con `RetryCleanup`, `EnterMaintenance`, `Shutdown` (o `AgentRestarted`). [SC-10, D-22]
6. `AccessExpired` riporta `AccessRequested` in `Ready`, solo da fonte `System`. [CV-03]
7. `BootDecision.Decide` copre le 8 combinazioni dei tre parametri con la precedenza di 5.1. [TR-06, D-21]
8. `BillSettled` da `Closing` porta in `Cleaning` (pagato o da pagare: il trigger è lo stesso). [D-19]
9. `Contracts` non referenzia `Domain` né altri assembly `Underdome.*` (test di architettura esistenti verdi). [D-03]

## 7. Casi di test

`tests/Underdome.Domain.Tests/Stations/StationStateMachineTests.cs` e `BootDecisionTests.cs`. Il test contiene una **propria copia** della tabella 5.2 (non legge `StationStateMachine.Transitions`), così un errore nel codice non si ripete nel test.

| Criterio | Tipo | Input | Atteso |
| --- | --- | --- | --- |
| 1 | xUnit `[Theory]` | 37 righe (stato, trigger, fonte ammessa) | `IsSuccess`, `State` = destinazione. Trait `CV-01` |
| 2 | xUnit `[Theory]` con `MemberData` | tutte le coppie di `Enum.GetValues` meno le 37 | `IsSuccess = false`, `Error = NotAllowed`, `State = current`. Trait `CV-01` |
| 2 bis | xUnit | `StationStateMachine.Transitions` | contiene esattamente le 37 righe della copia del test (né più né meno). Trait `CV-01` |
| 3 | xUnit | `(AccessRequested, AccessAccepted, Agent)`, `(Cleaning, CleanupSucceeded, Operator)`, `(Ready, SessionOpened, Client)`, `(AccessRequested, AccessExpired, Operator)` | `SourceNotAllowed`. Trait `SC-13` |
| 4 | xUnit | `(Booting, BootCompletedNoSession)`; ricerca nella tabella di tutte le righe con `To = Ready` | `Cleaning`; righe con `To = Ready` solo da `Cleaning` e `AccessRequested`. Trait `CV-02` |
| 5 | xUnit | tutte le righe con `From = Blocked` | esattamente `RetryCleanup`, `EnterMaintenance`, `Shutdown`, `AgentRestarted`. Trait `SC-10`, `D-22` |
| 6 | xUnit | `(AccessRequested, AccessExpired, System)` | `Ready`. Trait `CV-03` |
| 7 | xUnit `[Theory]` | 8 combinazioni di `(maintenance, session, timeStarted)` (con `timeStarted = true` e `session = false` → trattato come nessuna sessione) | tabella di 5.1. Trait `TR-06`, `D-21` |
| 7 bis | xUnit | sequenza `InGame` → `AgentRestarted` → `BootDecision(false, true, true)` → `Apply` | `InGame`. Trait `TR-06` |
| 7 ter | xUnit | sequenza `Cleaning` → `AgentRestarted` → `BootDecision(false, false, false)` → `Apply` | `Cleaning` (la pulizia si ripete). Trait `CV-02` |
| 8 | xUnit | `(Closing, BillSettled, Operator)` e `(Closing, BillSettled, System)` | `Cleaning`. Trait `D-19` |
| 9 | xUnit | `ArchitectureTests` esistenti | verdi |

Casi obbligatori di `billing-rules`: non applicabili (nessun calcolo dell'importo).

## 8. Vincoli e rischi

- Codice puro, nessuno stato statico mutabile: le tabelle sono `Frozen*` inizializzate una volta.
- I valori numerici di `StationState` fanno parte del protocollo: non riordinarli in futuro (aggiungere solo in fondo).
- Nessun impatto su anticheat, privilegi o segreti.

## 9. Fuori ambito

- Salvataggio di stato ed eventi (`StationStateEvent`), concorrenza, registro (piano 011).
- Composizione "Termina sessione e spegni" di D-20: è una sequenza di transizioni orchestrata dal pannello (M3), non una scorciatoia nella macchina a stati.
- Connettività (`Online`/`Offline`/`WakingUp`): è separata dallo stato (piano 010).

## 10. Stato

`approvato` (2026-12-10). L'utente ha approvato in blocco tutte le proposte delle domande aperte (Q01–Q35), comprese le correzioni alla progettazione Q06 (`AgentRestarted`, D-26), Q28 (`BeginCleanup`, D-27) e Q26 (`Lock`, D-28).

`implementato, in attesa di qa-engineer` (2026-12-10, `server-engineer`). Test scritti prima del codice in `tests/Underdome.Domain.Tests/Stations/`. Note di implementazione:
- la fonte si verifica **per singola transizione** (chiave stato + trigger), non per trigger: la tabella 5.2 ammette `EnterMaintenance` da `Ready` con `Operator, System` ma da `Blocked` solo con `Operator` (D-22). `AllowedSources(trigger)` restituisce quindi l'unione delle fonti delle transizioni del trigger ed è documentata come tale;
- con l'overload a tre parametri una coppia non ammessa dà sempre `NotAllowed`, qualunque sia la fonte; `SourceNotAllowed` solo per coppie ammesse;
- `Lock` (D-28) e `BeginCleanup` (D-27) sono comandi, non trigger: nessun impatto sulla tabella 5.2 (si applicano nei piani 011 e 012).

**Verifica `qa-engineer` (2026-12-10): esito verificato.** La copia della tabella nel test coincide riga per riga con 5.2 (37 righe, fonti comprese). Casi eseguiti (dal trx): 37 transizioni ammesse, 193 coppie rifiutate senza fonte e 193 con ognuna delle 4 fonti, 44 combinazioni con fonte ammessa e 104 con fonte vietata (37 × 4 − 44), i 4 esempi del criterio 3, 8 combinazioni di `BootDecision`, 7 bis, 7 ter, criterio 8 con `Operator` e `System`, architettura verde. Prove negative (file ripristinati, SHA-256 identici), tutte rilevate: `BootCompletedNoSession` verso `Ready`, `EnterMaintenance` da `Blocked` anche con `System`, `AgentRestarted` anche da `Off`, manutenzione con precedenza sulla sessione in `BootDecision`. Nessun test aggiunto. `./scripts/test.ps1` verde: .NET 714 (Domain 654), Vitest 20, Pester 52, 0 falliti, 0 saltati. Stato: `testato`.

## Domande decise

| # | Domanda | Decisione (proposta approvata) |
| --- | --- | --- |
| Q06 | **Riavvio imprevisto e precedenza all'avvio.** §3 ammette `AgentStarted` solo da Spenta, ma dopo una mancanza di corrente il server ha ancora la postazione in `InGame` (o `Cleaning`, `Maintenance`…): con la tabella letterale la ripresa (TR-06) e la pulizia dopo un crash (CV-02) sarebbero rifiutate. Inoltre, se all'avvio ci sono sia una sessione aperta sia una manutenzione richiesta, quale vince? | Aggiungere il trigger **`AgentRestarted`** (fonte `Agent`) da ogni stato tranne Spenta verso `Booting`, registrato con motivo "riavvio imprevisto"; da lì `BootDecision` sceglie come sempre. All'avvio **vince la sessione aperta** (il cliente non perde la postazione); la manutenzione resta in attesa e si fa quando la postazione torna Pronta o Spenta. Aggiornare §3 e il diagramma di conseguenza. |

**Stato finale: `chiuso` (2026-12-10).** Verificato da `qa-engineer` (Esito: verificato); non richiede `security-reviewer` (Q02).
