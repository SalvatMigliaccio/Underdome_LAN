# 058 – Agente e contratti della shell: conto finale per "Fine sessione" e dispositivi esclusi nella fotografia

## 1. Obiettivo

Dare al frontend i due dati che oggi non riceve: il **tempo totale e l'importo calcolati dal server** quando la sessione è chiusa (schermata Fine sessione, stato `Closing`), e l'**elenco dei dispositivi di input esclusi** del profilo (FE-07). Oggi `SessionTickProducer.ComputeAsync` restituisce `null` fuori da `SessionOpen`/`InGame`, quindi in `Closing` la shell non ha né tempo né importo, anche se l'agente ha già la `SessionView` chiusa mandata dal server.

## 2. Requisiti

- Milestone: **M5**, caselle 1 (schermata Fine sessione) e 2 (FE-07).
- **TR-07** (il cliente vede il proprio stato), **TR-02** (l'importo è quello del server, nessun calcolo nuovo), **PN-06** (stesso conto del pannello), **FE-07**, **NF-03** (nessun lavoro in più con un gioco in primo piano), **AG-07** (la fotografia resta senza comandi).
- Parte FE-07 solo con **Q102 = A**; parte conto finale solo con **Q105 = A**.

## 3. Lato

**Condiviso + postazione**: `src/Underdome.Contracts/Shell/ShellViews.cs`, `tests/fixtures/shell-protocol/*.json`, `src/Underdome.Agent` (`Session/SessionTickProducer.cs`, `Pipes/SnapshotBuilder.cs`, `Shell/ShellNotifications.cs`), `tests/Underdome.Agent.Tests`.

## 4. Implementatore

**`windows-agent-engineer`**. Dipende dal **057** per la parte FE-07 (campo `StationConfig.ExcludedInputDevices`). I piani del frontend **060** e **064** dipendono da questo.

## 5. Progettazione

### 5.1 Contratti della shell (in coda, `ShellProtocol.Version` invariato)

```text
public sealed record SessionTick(
    Guid SessionId, bool TimeStarted, bool IsPaused, long EffectiveSeconds,
    long EstimatedAmountCents, bool IsEstimate, DateTimeOffset AsOf,
    bool IsFinal = false);                                   // nuovo: valori definitivi del server, sessione chiusa

public sealed record StationSnapshot(
    ..., ShowMessage? PendingMessage,
    IReadOnlyList<string>? ExcludedInputDevices = null);     // nuovo, FE-07
```

- `IsFinal = true` solo quando la `SessionView` del server ha `Status = Closed`: allora `EffectiveSeconds` e `EstimatedAmountCents` sono **esattamente** `view.EffectiveSeconds` e `view.AmountCents` (nessuna stima, nessun `SessionEstimator`), `IsEstimate = false`.
- Fixture d'oro aggiornate: `snapshot.json` (con `excludedInputDevices`), `sessionTick.json` (con `isFinal`); nuova fixture `sessionTick-final.json`. Le fixture vecchie senza i campi restano valide in un test di compatibilità.

### 5.2 Tick in `Closing`

`SessionTickProducer.ComputeAsync`:
- Stati ammessi: `SessionOpen`, `InGame` (come oggi) **e `Closing`**.
- In `Closing`, con `local.OpenSessionId` = `S`:
  - se `_serverData.LastSession` ha `SessionId == S` e `Status == Closed` → tick finale (5.1);
  - altrimenti (server non ancora arrivato o offline) → stima come oggi ma **ferma**: `running = false`, `IsFinal = false`, `IsEstimate = true` se manca la vista del server.
- `Cleaning`, `Ready` e gli altri stati: `null` come oggi (la schermata di pulizia non mostra importi).
- Verificare che in `Closing` lo stato locale conservi `OpenSessionId` (fino a `BillSettled` → `Cleaning`) e che `ShellNotifications.OnStateChanged` mandi `StateChanged(Closing, S)` con l'id: il frontend toglie il tempo quando `sessionId` è `null`. Se oggi l'id si perde all'ingresso in `Closing`, conservarlo fino a `Cleaning`.
- Cadenza: in `Closing` il tick si manda solo quando cambia (confronto con l'ultimo inviato), non ogni secondo; all'arrivo di `SessionUpdated` con `Status = Closed` si chiede un tick immediato (`SessionTickRequested`).
- La stima resta solo per la shell: mai al server né nel journal (TR-02, TR-04).

### 5.3 Dispositivi esclusi nella fotografia (Q102 = A)

`SnapshotBuilder.BuildAsync`: `ExcludedInputDevices = _serverData.Config?.ExcludedInputDevices ?? []`. Verificare che `ServerDataStore` persista la configurazione nel journal con il campo nuovo, così l'elenco vale anche senza server dopo un riavvio (FE-09, AG-02). `ConfigChanged` → il frontend riceve già `connectivityChanged`/`catalogChanged` per rileggere la fotografia: aggiungere l'invio di una notifica che faccia rileggere la fotografia al frontend. Si usa `CatalogChangedNotification(catalogVersion corrente)` (il frontend su `catalogChanged` chiede una nuova fotografia, piano 043): nessun tipo di messaggio nuovo.

### 5.4 Documentazione

`docs/04-progettazione-tecnica.md` §5: `SessionTick` con `IsFinal`, `StationSnapshot` con `ExcludedInputDevices`, frase sul tick in `Closing`.

## 6. Criteri di accettazione

1. In `Closing`, con la `SessionView` chiusa del server, la shell riceve un `sessionTick` con `isFinal: true`, `effectiveSeconds` e `estimatedAmountCents` uguali a quelli del server, e la fotografia ha lo stesso `session`. [TR-07, TR-02, PN-06]
2. In `Closing` senza vista chiusa (server offline) il tick è fermo (due tick a distanza di 10 s hanno gli stessi secondi), `isFinal: false`. [TR-07, TR-04]
3. `stateChanged` verso `Closing` porta l'id della sessione; verso `Cleaning` e `Ready` il tick non c'è più. [TR-07]
4. In `Closing` non si mandano tick identici ogni secondo. [NF-03]
5. La fotografia contiene `excludedInputDevices` del profilo (vuoto senza configurazione) e il valore sopravvive a un riavvio dell'agente senza server. [FE-07, NF-09, AG-02]
6. Un `ConfigChanged` con un elenco diverso porta il frontend a rileggere la fotografia (`catalogChanged` inviato). [FE-07]
7. Fixture d'oro aggiornate, compatibilità con le vecchie, nessun comando o percorso nella fotografia. [AG-07]

## 7. Casi di test

| Criterio | Tipo | Input | Atteso |
| --- | --- | --- | --- |
| 1 | xUnit `SessionTickProducerTests` | stato `Closing`, `LastSession` con `Status=Closed`, `EffectiveSeconds=6000`, `AmountCents=500` (caso 4 di `billing-rules`) | tick `IsFinal=true`, 6000 s, 500 c, `IsEstimate=false`. Trait `TR-07` |
| 1 | xUnit | come sopra con 4,00 €/h e 6000 s, `AmountCents=667` (caso 5) | 667 c, identico al server, nessun ricalcolo |
| 1 | xUnit | `Closing`, vista chiusa con sessione senza giochi, `AmountCents=150` (caso 9) | `TimeStarted=false`, 150 c, `IsFinal=true` |
| 2 | xUnit (`FakeTimeProvider`) | `Closing`, nessuna vista, eventi locali con primo gioco 40 min prima | due calcoli a 10 s di distanza: stessi secondi, `IsFinal=false`, `IsEstimate=true` |
| 3 | xUnit `ShellNotificationsTests` | `SessionEnded` → `Closing`, poi `BillSettled` → `Cleaning` | `StateChanged(Closing, S)`; poi `StateChanged(Cleaning, …)` e `ComputeAsync` = `null` |
| 4 | xUnit | `Closing` per 5 s con vista invariata | un solo `sessionTick` inviato |
| 5 | xUnit `SnapshotBuilderTests` | config con `["Fanatec"]`; config senza campo | `["Fanatec"]`; `[]` |
| 5 | xUnit integrazione (journal SQLite) | config salvata, riavvio dell'agente senza server | fotografia con `["Fanatec"]` |
| 6 | xUnit | `ConfigChanged` con elenco nuovo e shell collegata | `catalogChanged` inviato una volta |
| 7 | xUnit `ShellFixtureTests` | fixture nuove e vecchie | deserializzate; JSON della fotografia senza `launchCommand`, `arguments`, `matchers` |

Collaudo sul PC pilota: nel 064 (Fine sessione con importo del server) e nel 060 (controller escluso).

## 8. Vincoli e rischi

- **Nessun calcolo d'importo nuovo**: il tick finale copia i valori del server (regola 4 di `CLAUDE.md`). La stima offline usa `SessionEstimator` come oggi, con `long`, mai `double`.
- **NF-03**: in `Closing` non c'è gioco in corso, ma niente tick ripetuti inutili.
- Il frontend aggiornato (060) deve accettare i campi nuovi; il frontend del M4 li ignora (validatori che controllano solo i campi obbligatori).
- Anticheat: nessun impatto (nessuna API nuova).
- `security-reviewer`: sì (agente e protocollo della pipe), dentro la revisione finale di M5.

## 9. Fuori ambito

- Schermate del frontend (060, 064).
- Pulsante "Chiudi gioco" dal menu sessione con il gioco attivo (M8).
- Avanzamento della manutenzione (MN-11, Fase 2).

## 10. Stato

`testato` (2026-12-29, `qa-engineer`). Criteri 1–7 verificati con `FinalBillTickTests` e `ShellFixtureTests` (casi 4, 5, 9 di `billing-rules`; fixture `variants/` e `compat/`); coerenza C#↔TS delle fixture verificata anche dal lato web (`src/qa/m5Verification.test.tsx`). Collaudo: sezioni 060 e 064 della guida.

`implementato` (2026-12-29; approvato lo stesso giorno). Risposte dell'utente a Q97–Q106: tutte le opzioni consigliate (A), approvate in blocco.

### Note di implementazione (windows-agent-engineer)

1. **Tick finale in `Closing`.** `src/Underdome.Agent/Session/SessionTickProducer.cs` (`ComputeCoreAsync`): con stato `Closing` e `LastSession` della stessa sessione con `Status = Closed` il tick copia `EffectiveSeconds` e `AmountCents` della vista (`IsFinal = true`, `IsEstimate = false`, nessun `SessionEstimator`). La fotografia usa lo stesso calcolo (`SnapshotBuilder` → `ComputeAsync`). Contratto: `SessionTick.IsFinal` in coda in `src/Underdome.Contracts/Shell/ShellViews.cs`. Test: `SessionTickClosingTests.Closing_ClosedServerView_FinalTickCopiesServerValues` (casi 4 e 5, 500 c e 667 c con tariffa di configurazione diversa), `Closing_ClosedViewWithoutGames_Minimum150Cents_TimeNotStarted` (caso 9).
2. **Stima ferma senza conto.** Stesso metodo: in `Closing` senza vista chiusa la stima si calcola all'istante di ingresso nello stato (`LocalStationState.UpdatedAt`), sia dalla vista aperta del server sia dagli eventi locali; `IsFinal = false` e `IsEstimate = true` in entrambi i casi (Q105: "indicativa"). Test: `Closing_NoView_LocalEstimateFrozen_NotFinal` (due calcoli a 10 s, stessi secondi), `Closing_OpenViewNotYetClosed_EstimateFrozenAtClosing_MarkedEstimate`.
3. **`stateChanged` con l'id; niente tick dopo.** Verificato: `EndSession` e `BeginCleanup` (`SessionCommandHandler`, `SameSession`) conservano `OpenSessionId`, e `HelloReconciler` non adotta lo stato del server mentre la sessione locale è aperta; nessuna modifica necessaria. `ShellStateBridge.OnStateChanged` (`src/Underdome.Agent/Shell/ShellNotifications.cs`) ora chiede un tick anche a ogni cambio di stato, così l'ingresso in `Closing` produce subito la stima ferma. `Cleaning`, `Ready` e gli altri stati: `ComputeAsync` = `null`. Test: `ShellNotificationsClosingTests`.
4. **Nessun tick ripetuto in `Closing`.** `SessionTickProducer.TickOnceAsync`: in `Closing` si invia solo se il tick differisce dall'ultimo inviato (confronto senza `AsOf`); `ServerDataStore.SessionUpdated` con `Status = Closed` chiede un tick immediato. Test: `Closing_UnchangedView_OneTickOnly_FinalTickSentWhenBillArrives`, `SessionUpdatedClosed_ImmediateFinalTick`.
5. **Dispositivi esclusi nella fotografia.** `src/Underdome.Agent/Pipes/SnapshotBuilder.cs`: `ExcludedInputDevices = Config?.ExcludedInputDevices ?? []`; contratto `StationSnapshot.ExcludedInputDevices` in coda. `ServerDataStore` salva già l'intera `StationConfig` nel journal (`JournalMetaKeys.StationConfigJson`), quindi il campo nuovo sopravvive al riavvio senza modifiche. Test: `SnapshotExcludedDevicesTests.Snapshot_ProfileDevices_OrEmptyWithoutField`, `Snapshot_DevicesSurviveAgentRestartWithoutServer` (journal SQLite reale, nuovo `ServerDataStore`, server offline).
6. **`catalogChanged` su `ConfigChanged`.** Nuovo evento `ServerDataStore.ShellConfigChanged` (`src/Underdome.Agent/Lifecycle/ServerDataStore.cs`), alzato solo se cambia un campo della fotografia (numero, nome, tariffa, minimo, dispositivi esclusi: `AffectsShellSnapshot`), così un `Hello` con configurazione identica non fa rileggere nulla. `ShellNotifier` (`src/Underdome.Agent/Pipes/ShellNotifier.cs`) lo inoltra come `CatalogChangedNotification(catalogVersion corrente)`. Test: `ConfigChanged_NewDeviceList_CatalogChangedSentOnce`, `AffectsShellSnapshot_OnlySnapshotFields`.
7. **Fixture.** Rigenerate `tests/fixtures/shell-protocol/snapshot.json` (con `excludedInputDevices: ["Fanatec"]` e `session.isFinal`) e `sessionTick.json` (con `isFinal: false`) dal test d'oro `tests/Underdome.Server.Tests/Agents/ShellContractsSerializationTests.cs` (campione della fotografia aggiornato). La fixture nuova sta in `tests/fixtures/shell-protocol/variants/sessionTick-final.json` e le copie pre-058 in `compat/snapshot-m4.json` e `compat/sessionTick-m4.json` (vedi scostamenti). Test: `ShellFixtureTests` (deserializzazione nuove e vecchie, fixture finale uguale alla serializzazione, JSON della fotografia senza `launchCommand`, `arguments`, `matchers`).

**Scostamenti.**
- La fixture `sessionTick-final.json` e le fixture di compatibilità stanno in sottocartelle (`variants/`, `compat/`) e non nella radice di `tests/fixtures/shell-protocol`: il test del frontend `web/client-ui/src/bridge/fixtures.test.ts` richiede che ogni file nella radice abbia il nome del proprio `type` e che l'elenco copra solo i tipi noti; una fixture `sessionTick-final.json` nella radice lo avrebbe rotto. Il frontend (060/064) può leggerle dalle sottocartelle.
- L'inoltro di `ConfigChanged` è in `Pipes/ShellNotifier.cs` (che già inoltra connettività e catalogo) e non in `Shell/ShellNotifications.cs`; `ShellNotifier` riceve `ServerDataStore` nel costruttore.
- In `Closing` senza conto, anche con una vista aperta del server, `IsEstimate = true` (il par. 5.2 lo chiedeva "se manca la vista"; Q105 chiede di indicare come indicativa qualunque stima precedente al conto).
- Collaudo sul PC pilota: rimandato ai piani 060 e 064 come indica il par. 7; nessuna sezione nuova in `docs/guides/pilot-m5-client-ui.md`.


## 11. Domande decise

| # | Domanda | Proposta consigliata | Alternative |
| --- | --- | --- | --- |
| Q105 | **Tempo e importo nella schermata "Fine sessione".** La specifica chiede "tempo totale, importo, Paga al banco", ma oggi in `Closing` l'agente non manda più né tempo né importo alla shell. | **(A) L'agente li manda** copiando i valori del conto chiuso dal server (`isFinal`); se il server non ha ancora risposto mostra l'ultima stima, ferma e indicata come "indicativa". | **(B) Nessuna modifica all'agente**: la schermata mostra solo "Sessione terminata – Paga al banco", senza tempo né importo (non rispetta la tabella delle schermate). **(C)** Il frontend tiene in memoria l'ultimo tick visto prima di `Closing`: tempo e importo possono non coincidere col conto del server (minimo, arrotondamento al secondo della chiusura). |

Q102 (dispositivi esclusi) è nel piano 059.

**Stato finale: `chiuso` (2026-12-29).** M5 chiusa: QA "verificato" (anche sul rilavoro dopo la revisione), revisione di sicurezza approvata. Collaudo sul PC pilota: `docs/guides/pilot-m5-client-ui.md`.
