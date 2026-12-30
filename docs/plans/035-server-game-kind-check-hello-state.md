# 035 – Server: il tempo parte solo per i giochi del catalogo, stato e sessione nel `Hello`, matcher validati

## 1. Obiettivo

Chiudere sul server quanto serve all'agente vero: far partire il tempo **solo** per una voce del catalogo di tipo `Game` assegnata alla postazione (la verifica promessa dalla decisione Q29 e mai implementata), riempire i campi nuovi di `HelloResponse` e `SessionView` (piano 034) e validare i matcher degli eseguibili con `ExecutableMatcher`.

## 2. Requisiti

- Milestone: **M4**, casella 3 ("inizio del tempo al primo gioco").
- **TR-03** (launcher e Discord non fanno partire il tempo), **TR-02**, **TR-04**, **D-07**, **SC-13** (il server non si fida dell'agente), **AG-02** (stato autorevole al collegamento), **TR-01**, **TR-07**, **D-23** (tariffa e minimo congelati verso l'agente), **AG-09**, **PN-10** (matcher validi nel catalogo), **NF-06**.
- Chiude la decisione **Q29** (piano 013): "in M3 il server verifica `Kind = Game`".

## 3. Lato

**Server** (`src/Underdome.Server`), più lo strumento `tools/Underdome.FakeAgent` e i test in `tests/Underdome.Server.Tests`.

## 4. Implementatore

**`server-engineer`**. Dipende da **034**. Può procedere in parallelo ai piani dell'agente (036–045), ma va chiuso prima del collaudo sul PC pilota (047).

## 5. Progettazione

### 5.1 Verifica del tipo di voce (TR-03, Q29, Q63)

In `Sessions/SessionService.RecordGameStartedAsync` (usato dall'ingestione degli eventi `FirstGameStarted` e `GameStarted`, piano 013) aggiungere, prima di decidere se è il primo gioco, la classificazione della voce:

| Condizione su `payload.CatalogItemId` | Esito |
| --- | --- |
| valorizzato, voce esistente, `IsEnabled`, `Kind = Game`, assegnata alla postazione (`CatalogAssignments`) | **fatturabile**: comportamento attuale (primo → `FirstGameStarted` + trigger `FirstGameStarted`; altrimenti `GameStarted`) |
| `null` | non fatturabile, motivo `no-catalog-item` |
| voce inesistente o disabilitata | non fatturabile, motivo `unknown-item` |
| `Kind = Launcher` o `App` | non fatturabile, motivo `not-a-game` |
| non assegnata alla postazione | non fatturabile, motivo `not-assigned` |

Non fatturabile = si salva un `SessionEvent` di tipo `GameStarted` (solo statistiche) **senza** trigger di stato e senza far partire il tempo; `AuditEntry` `SessionGameStartedNotBillable` con `stationId`, `catalogItemId`, `processName`, motivo; `Warning` strutturato (EventId nuovo nell'intervallo di `SessionsLog`). L'evento **non** va in `Rejected` (è un fatto vero, solo non fatturabile): l'agente lo toglie dalla coda normalmente.

Classificazione in un metodo privato con una sola query (`CatalogItems` join `CatalogAssignments` filtrato per `StationId`). La classificazione usa il catalogo **al momento dell'ingestione** (anche per eventi tardivi dopo una disconnessione).

`GameStopped` resta invariato (solo statistiche).

### 5.2 `Hello` con stato e sessione (Q72)

In `Agents/AgentHub.Hello`: `ServerState = Stations.CurrentState`; `OpenSession` = `SessionView` della sessione `Open` della postazione (stessa costruzione di `SessionUpdated`, con il calcolo del conto a `now`), altrimenti `null`.

### 5.3 `SessionView` con valori congelati

Ovunque si costruisce `SessionView` (`SessionService.BuildSessionView` e simili): `RateCentsPerHourSnapshot = session.RateCentsPerHourSnapshot`, `MinimumMinutesSnapshot = session.MinimumMinutesSnapshot`. Rimuovere i `// TODO 035` lasciati dal piano 034.

### 5.4 Validazione dei matcher (Q65)

In `Catalog/CatalogService.ValidateInput`: ogni matcher passa da `ExecutableMatcher.TryParse` (Domain); errore → `400` con messaggio italiano che cita le tre forme ammesse. Le voci già salvate con matcher non validi **non** vengono migrate né cancellate: restano servite a `GET /agent/catalog` (l'agente ignora i matcher non validi e lo segnala, piano 044) e diventano modificabili solo con matcher validi. All'avvio, `Warning` una tantum con il numero di voci abilitate che hanno matcher non validi (nessun dato personale).

### 5.5 FakeAgent

`tools/Underdome.FakeAgent/SimulatedStation.StartGameAsync`: il comando `game` sceglie **solo** voci `Kind = Game`; se il catalogo non ne ha, stampa "Nessun gioco nel catalogo: aggiungine uno dal pannello" e non invia nulla (prima mandava `CatalogItemId = null` con "Fortnite", che ora non farebbe più partire il tempo). Nuovo comando `app [nome o indice]` che avvia una voce `Launcher`/`App` e invia `GameStarted` (per provare dal vivo che il tempo non parte). Aggiornare `help`, `docs/guides/dev-demo.md` se cita il comportamento.

### 5.6 Test esistenti

I test che inviano `FirstGameStarted`/`GameStarted` con `CatalogItemId` nullo o inventato (circa 24 punti in 11 file, `Grep "new GamePayload\("`) vanno aggiornati con un helper comune in `tests/Underdome.Server.Tests/Support/` (`CatalogSeed.AddGameAsync(stationIds)`) che crea una voce `Game` assegnata. Nessun test va cancellato o indebolito: dove il test verificava l'avvio del tempo, deve continuare a farlo con una voce valida.

### 5.7 File

- Modificare: `Sessions/SessionService.cs`, `Sessions/SessionsLog.cs`, `Persistence/AuditActions.cs`, `Agents/AgentHub.cs`, `Catalog/CatalogService.cs`, `tools/Underdome.FakeAgent/SimulatedStation.cs`, `ConsoleCommandLoop.cs`, test esistenti.
- Creare: `tests/Underdome.Server.Tests/Support/CatalogSeed.cs`, `tests/Underdome.Server.Tests/Sessions/GameKindBillingTests.cs`, `tests/Underdome.Server.Tests/Agents/HelloStateTests.cs`.
- Nessuna migrazione.

## 6. Criteri di accettazione

1. Un `FirstGameStarted` per una voce `Game` assegnata fa partire il tempo come prima. [TR-03]
2. Un `FirstGameStarted` o `GameStarted` per launcher, app, voce nulla, inesistente, disabilitata o non assegnata **non** fa partire il tempo, non cambia lo stato (`SessionOpen` resta tale), è salvato come `GameStarted`, confermato nell'`Ack` senza rifiuto e registrato con il motivo. [TR-03, SC-13, NF-06]
3. Dopo un launcher non fatturabile, il primo gioco vero fa partire il tempo da quell'istante. [TR-03, D-07]
4. `Hello` restituisce lo stato corrente della postazione e la sessione aperta (o `null`). [AG-02]
5. Ogni `SessionView` inviato all'agente porta tariffa e minimo congelati della sessione, anche dopo un cambio di tariffa. [TR-01, D-23, TR-07]
6. Il catalogo rifiuta matcher fuori dalle tre forme; le voci già salvate restano leggibili dall'agente. [AG-09, PN-10]
7. Il FakeAgent non fa più partire il tempo senza una voce `Game`; `app` manda un evento non fatturabile. [TR-03]
8. Tutta la suite resta verde, senza test rimossi. [TR-04]

## 7. Casi di test

`T0` = 2026-12-14T15:00:00Z, `FakeTimeProvider`, postazione 1 a 3,00 €/h, minimo 30.

| Criterio | Tipo | Input | Atteso |
| --- | --- | --- | --- |
| 1 | xUnit `GameKindBillingTests` | sessione aperta T0; `FirstGameStarted` voce `Game` assegnata a T0+10m; chiusura T0+50m | `InGame`; conto 40 min → **200 c** (caso obbligatorio "tempo prima del primo gioco"). Trait `TR-03` |
| 2 | xUnit `[Theory]` | `FirstGameStarted` con: `null`; `Guid` casuale; voce `Launcher`; voce `App`; voce `Game` disabilitata; voce `Game` assegnata solo alla postazione 2 | stato `SessionOpen`; evento `GameStarted`; `Ack` senza `Rejected`; `AuditEntry` `SessionGameStartedNotBillable` con motivo `no-catalog-item` / `unknown-item` / `not-a-game` / `not-a-game` / `unknown-item` / `not-assigned`. Trait `TR-03`, `SC-13` |
| 2 | xUnit | come sopra e chiusura a T0+20m | conto **150 c** (minimo, caso obbligatorio "nessun gioco avviato"). Trait `TR-02` |
| 3 | xUnit | launcher a T0+5m, gioco a T0+15m, chiusura T0+75m | 60 min → **300 c**. Trait `TR-03`, `D-07` |
| 3 | xUnit | come sopra con lotto rimandato due volte | stesso conto **300 c**, un solo `FirstGameStarted` (caso obbligatorio "eventi duplicati"). Trait `TR-04` |
| 4 | xUnit `HelloStateTests` | `Hello` con postazione `Ready` senza sessione; poi `InGame` con sessione | `ServerState = Ready`, `OpenSession = null`; `InGame` + `SessionView` con `TimeStartedAt`. Trait `AG-02` |
| 5 | xUnit | sessione aperta a 3,00 €/h; tariffa portata a 5,00 €/h dal pannello; `PauseSession` | `SessionUpdated.RateCentsPerHourSnapshot = 300` (caso obbligatorio "tariffa cambiata durante la sessione"). Trait `TR-01`, `D-23` |
| 6 | xUnit `CatalogValidationTests` (estensione) | `*.exe`; `..\a.exe`; `\\srv\a.exe`; `a.txt`; valido `D:\Games\` | `400` per i primi quattro, `201` per l'ultimo. Trait `AG-09` |
| 6 | xUnit | voce con matcher `*.exe` inserita direttamente nel database | `GET /agent/catalog` la restituisce; `Warning` di avvio con conteggio 1. Trait `PN-10` |
| 7 | xUnit (FakeAgent) | catalogo con solo un launcher → `game`; poi `app 1` | nessun evento e messaggio; `GameStarted` non fatturabile, stato `SessionOpen`. Trait `TR-03` |
| 8 | Comando (qa) | `./scripts/test.ps1` | verde, numero di test non inferiore al precedente |

Casi obbligatori di `billing-rules` coinvolti: "tempo prima del primo gioco" (200 c), "nessun gioco avviato" (150 c), "eventi duplicati dopo riconnessione" (300 c), "tariffa cambiata durante la sessione" (snapshot). Gli altri restano nei piani 005 e 012 e devono restare verdi.

## 8. Vincoli e rischi

- **Soldi**: nessun `double`; il calcolo resta in `BillingCalculator`. La regola nuova toglie solo eventi dall'inizio del tempo, non ne aggiunge.
- **Voce rimossa durante la sessione**: un gioco tolto dal catalogo mentre il cliente gioca non fa partire il tempo se è il primo evento ricevuto dopo la rimozione. Caso raro, registrato con motivo; il gestore può correggere (PN-09).
- **Eventi tardivi** (disconnessione): classificati con il catalogo attuale, non con quello di quando sono avvenuti. Accettabile, registrato.
- **Test da aggiornare**: lavoro meccanico ma esteso; l'helper unico evita copie.
- Revisione `security-reviewer`: sì (conteggio e fiducia nell'agente, SC-13, TR-03).

## 9. Fuori ambito

- Riconoscimento dei processi sull'agente (044).
- Pannello: nessuna modifica all'interfaccia (il messaggio d'errore dei matcher arriva già nella finestra "Aggiungi gioco" tramite la risposta `400`).

## 10. Domande decise

| # | Domanda | Proposta consigliata | Alternative |
| --- | --- | --- | --- |
| Q63 | **Quando parte il tempo (TR-03, D-07)?** "Al primo avvio di una voce di tipo gioco, sia lanciata dalla shell sia riconosciuta dall'agente tra i processi" si può leggere come "quando il cliente preme Gioca" oppure "quando il processo del gioco compare". | Il tempo parte quando l'agente **vede comparire il processo del gioco** (matcher della voce `Game`) nella sessione del cliente, sia che il gioco sia stato avviato con "Gioca" sia dall'interno di un launcher. Premere "Gioca" apre il launcher ma non fa partire il tempo: aggiornamenti e login non si pagano, come dice la schermata Avvio ("il tempo non è ancora partito"). | (B) Il tempo parte alla pressione di "Gioca" su una voce `Game`: più semplice, ma fa pagare l'apertura del launcher e gli aggiornamenti (contrario a D-07). |
| Q74 | **Eventi di gioco per voci che non sono giochi.** Quando l'agente (per errore o per un catalogo cambiato) dichiara un primo gioco su un launcher o un'app, il server deve rifiutare l'evento o salvarlo senza far partire il tempo? | Salvarlo come `GameStarted` (solo statistiche) senza far partire il tempo, con un motivo nel registro: è un fatto vero e non va rimandato all'infinito dall'agente (è la decisione Q29 già approvata). | (B) Rifiutarlo con un motivo nuovo `NotAGame` nell'`Ack` (richiede un nuovo valore di `EventRejectionReason`). |

## 11. Stato

`approvato` (2026-12-15). L'utente ha approvato in blocco tutte le proposte consigliate delle domande aperte Q61–Q77.

`implementato` (2026-12-15, `server-engineer`). `dotnet build Underdome.sln -c Debug`: 0 avvisi, 0 errori; `dotnet test Underdome.sln`: Domain 731, Agent 2, Server 1130 (prima 1109), tutti verdi, nessun test rimosso.

Note e scostamenti:
- **Classificazione condivisa**: invece di un metodo privato di `SessionService`, la query unica sta in `Sessions/GameBillability.cs` (interno), usata sia da `SessionService.RecordGameStartedAsync` sia dal ramo degli **eventi tardivi** di `AgentEventIngestionService.HandleLateGameEventAsync` (evento arrivato dopo una chiusura offline ma avvenuto prima): senza, un launcher tardivo avrebbe ancora fatto partire il tempo (par. 8 "eventi tardivi classificati con il catalogo attuale"). Nel ramo tardivo la voce di registro è `SessionGameStartedNotBillable` con `lateEvent = true` e `reason`.
- Ordine dei controlli: nulla → `no-catalog-item`; inesistente o disabilitata → `unknown-item`; launcher/app → `not-a-game`; non assegnata → `not-assigned`. `Warning` `SessionsLog` EventId 1268 `SessionGameStartedNotBillable`.
- Validazione matcher: il controllo di lunghezza/caratteri di controllo esistente resta; poi `ExecutableMatcher.TryParse` con messaggio `CatalogService.InvalidMatcherMessage` (italiano, tre forme). Avviso di avvio in `Catalog/CatalogMatcherStartupCheck.cs` (`IHostedService`, gira in `StartAsync` dopo le migrazioni), `CatalogLog` EventId 1504, solo se il conteggio è > 0.
- FakeAgent: `game` non ripiega più su "Fortnite" né su un nome libero; un nome non trovato stampa un messaggio e non invia nulla. `app` invia sempre `GameStarted` e non cambia lo stato locale. Il nome del processo simulato si ricava dal primo matcher (nome del file o ultimo segmento del percorso). Guida aggiornata: `docs/guides/local-dev-panel.md` (`docs/guides/dev-demo.md` non esiste).
- Test esistenti: helper `tests/Underdome.Server.Tests/Support/CatalogSeed.cs` (voce fissa `DefaultGameId`, idempotente, scrittura diretta senza cambiare `CatalogVersion`); `SessionTestHelpers.Game` usa `DefaultGameId` per default e `SessionTestHelpers.BringStationToReadyAsync` (quindi anche `PrepareOnlineReadyStationAsync`) e `SessionEndpointsTests.PrepareReadyStationAsync` assegnano la voce alla postazione. Dove i test usavano `CatalogItemId = null` o un `Guid` inventato si usa `CatalogSeed.DefaultGameId`; nei test che preparano la postazione a mano la voce si assegna esplicitamente. Le asserzioni sull'avvio del tempo sono invariate.
- `docs/04-progettazione-tecnica.md` §3 (transizione `FirstGameStarted`) aggiornato con la regola e il motivo nel registro.

File toccati:
- Creati: `src/Underdome.Server/Sessions/GameBillability.cs`, `src/Underdome.Server/Catalog/CatalogMatcherStartupCheck.cs`; `tests/Underdome.Server.Tests/Support/CatalogSeed.cs`, `tests/Underdome.Server.Tests/Sessions/GameKindBillingTests.cs`, `tests/Underdome.Server.Tests/Agents/HelloStateTests.cs`.
- Modificati: `src/Underdome.Server/Sessions/SessionService.cs`, `SessionsLog.cs`, `src/Underdome.Server/Persistence/AuditActions.cs`, `src/Underdome.Server/Agents/AgentHub.cs`, `src/Underdome.Server/Agents/Ingestion/AgentEventIngestionService.cs`, `src/Underdome.Server/Catalog/CatalogService.cs`, `CatalogLog.cs`, `CatalogServiceCollectionExtensions.cs`; `tools/Underdome.FakeAgent/SimulatedStation.cs`, `ConsoleCommandLoop.cs`; `docs/guides/local-dev-panel.md`, `docs/04-progettazione-tecnica.md`; test: `Sessions/SessionTestHelpers.cs`, `Panel/CatalogValidationTests.cs` (estensione), `Agents/FakeAgentSimulatorTests.cs` (test nuovo per `game`/`app` e flusso end-to-end con voce Game), `Agents/QaFakeAgentSimulatorTests.cs`, `Agents/QaEventIngestionTests.cs`, `Panel/SessionAdjustTests.cs`, `SessionGapResolveTests.cs`, `SessionEndpointsTests.cs`, `SessionHourlyMonitorTests.cs`, `PanelStationsApiTests.cs`, `QaPanelStationsHubTests.cs`, `QaPanelSessionsReportsTests.cs`.

`testato` (2026-12-18, `qa-engineer`). Verifica indipendente dal piano: criteri 1–3 `GameKindBillingTests` (200 c, sei motivi non fatturabili con stato `SessionOpen`, 150 c, 300 c, lotto rimandato due volte = un solo `FirstGameStarted`); 4 `HelloStateTests`; 5 `SessionUpdated_AfterRateChange_CarriesFrozenRateAndMinimum`; 6 `CatalogValidationTests` (forme dei matcher, voce legacy servita e contata all'avvio); 7 `FakeAgentSimulatorTests`; 8 suite verde senza test rimossi.

- Test aggiunti da qa: due casi in `CatalogValidationTests.CreateCatalogItem_ValidatesMatcherForms` (`D:\` → 201, D-34; `D:` → 400). Scostamento "classificazione condivisa anche per gli eventi tardivi" coerente con TR-03 (evita che un launcher tardivo faccia partire il tempo).
- Suite: `./scripts/ci.ps1` verde (build Release 0 avvisi; xUnit 2 450 passati, 0 falliti, 1 saltato [`PublishedStation_HasOnlyAllowedNativeBinaries_AndNoDrivers`, senza `artifacts/station`]: Domain 740, Agent 303, Agent.IntegrationTests 19, Shell 126, Server 1 262; Vitest 400 [design-system 90, client-ui 65, panel 245]; Pester 202, 0 falliti; PSScriptAnalyzer pulito); `dotnet test Underdome.sln` ripetuto 5 volte di fila: 5 su 5 verdi, ognuna con 2 450 passati, 0 falliti, 1 saltato.
- Da collaudare sul PC pilota: guida `docs/guides/pilot-m4-agent-shell.md` §12 (esiti in `docs/06-collaudo-pilota.md`): voci 7a–7d, passi 1 e 4 (launcher e Discord non fanno partire il tempo).

**Stato finale: `chiuso` (2026-12-29).** M4 chiusa: QA verificato, revisione di sicurezza approvata con riserve (rilievi rimandati a M6 in `docs/02-piano-di-lavoro.md`), prova generale tablet + PC di Max riuscita (`docs/06-collaudo-pilota.md`).
