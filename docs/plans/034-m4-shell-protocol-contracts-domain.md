# 034 – Contratti shell↔agente, aggiunte al protocollo agente↔server e logica pura per M4

## 1. Obiettivo

Fissare in `Underdome.Contracts` i messaggi della named pipe shell↔agente (§5) e le poche aggiunte al protocollo agente↔server che servono all'agente vero, e mettere in `Underdome.Domain` due funzioni pure usate dall'agente e dal server: il riconoscimento dei processi del catalogo (`ExecutableMatcher`) e la stima del conto mostrata al cliente (`SessionEstimator`).

## 2. Requisiti

- Milestone: **M4 – Agente e shell**, base comune delle caselle 1–4.
- **AG-04** (segnalazioni: applicazione in primo piano, Q61), **AG-07** (la shell non passa mai comandi o percorsi), **AG-09** e **TR-03** (riconoscimento del processo dal nome e dal percorso), **AG-10** (chiusura ordinata, Q73), **TR-07** (stima di tempo e importo per il cliente), **TR-01**, **TR-02** (la stima usa la tariffa e il minimo congelati della sessione), **CV-03** (esito della richiesta mostrato al cliente), **FE-04** (notifica del primo piano), **FE-09**, **FE-10**, **FE-11** (catalogo per la shell senza comandi di avvio, immagini locali), **NF-09**, **NF-10**.
- Decisioni: **D-07**, **D-23**.

## 3. Lato

**Condiviso**: `src/Underdome.Contracts`, `src/Underdome.Domain`, test in `tests/Underdome.Domain.Tests` e `tests/Underdome.Server.Tests` (serializzazione dei contratti). Più l'aggiornamento di `docs/04-progettazione-tecnica.md` §4 e §5.

## 4. Implementatore

**`server-engineer`** (proprietario di `Contracts` e `Domain`). È il **primo** piano di M4: tutti gli altri (035–047) ne dipendono. Nessuna dipendenza da piani M4.

## 5. Progettazione

### 5.1 Protocollo della pipe: `src/Underdome.Contracts/Shell/`

Regole generali:
- Serializzazione `System.Text.Json` con `JsonSerializerDefaults.Web` (camelCase). Gerarchia polimorfica con `[JsonPolymorphic(TypeDiscriminatorPropertyName = "type")]` e un `[JsonDerivedType]` per ogni messaggio: discriminatore sconosciuto = errore di deserializzazione (elenco chiuso, §5).
- Gli enum della pipe viaggiano **come stringhe**: `[JsonConverter(typeof(JsonStringEnumConverter<T>))]` sugli enum nuovi di questa cartella; per gli enum già condivisi con l'hub (`StationState`, `CatalogItemKind`, `CatalogLauncher`) il convertitore va **sulla proprietà** (`[property: JsonConverter(...)]`), mai sul tipo, per non cambiare il formato numerico del protocollo SignalR.
- Nessuna logica: solo record, enum e costanti (§1).

`ShellProtocol.cs`:
```csharp
public static class ShellProtocol
{
    public const int Version = 1;
    public const int MaxMessageBytes = 65536;   // §5; il nome della pipe NON è qui: è configurazione (NF-09)
    public static class ErrorCodes { NotAllowedInState = "not-allowed-in-state", UnknownItem = "unknown-item",
        NotInstalled = "not-installed", ServerOffline = "server-offline", LaunchFailed = "launch-failed",
        Busy = "busy", RateLimited = "rate-limited", ProtocolMismatch = "protocol-mismatch",
        AgentUnavailable = "agent-unavailable" /* risposta della shell quando la pipe è giù */ }
}
```

`ShellMessages.cs` — base `abstract record ShellMessage`. Messaggi e direzione:

| `type` | Record | Direzione | Inoltrabile dal/al frontend |
| --- | --- | --- | --- |
| `shellHello` | `ShellHello(Guid RequestId, int ProtocolVersion, string ShellVersion)` | shell → agente | no (solo shell) |
| `getSnapshot` | `GetSnapshot(Guid RequestId)` | shell → agente | sì |
| `requestAccess` | `RequestAccess(Guid RequestId)` | shell → agente | sì |
| `cancelAccessRequest` | `CancelAccessRequest(Guid RequestId)` | shell → agente | sì |
| `launchItem` | `LaunchItem(Guid RequestId, Guid CatalogItemId)` | shell → agente | sì |
| `closeItem` | `CloseItem(Guid RequestId, Guid CatalogItemId)` | shell → agente | sì |
| `endSession` | `EndSession(Guid RequestId)` | shell → agente | sì |
| `callStaff` | `CallStaff(Guid RequestId)` | shell → agente | sì |
| `foregroundReport` | `ForegroundReport(int? ProcessId)` | shell → agente | no (Q61) |
| `closeWindowsDone` | `CloseWindowsDone(Guid OperationId, int WindowsSignalled)` | shell → agente | no (Q73) |
| `result` | `RequestResult(Guid RequestId, ShellRequestOutcome Outcome, string? ErrorCode)` | agente → shell | sì |
| `snapshot` | `SnapshotResult(Guid RequestId, StationSnapshot Snapshot)` | agente → shell | sì |
| `stateChanged` | `StateChanged(StationState State, Guid? SessionId)` | agente → shell | sì |
| `sessionTick` | `SessionTickNotification(SessionTick Tick)` | agente → shell | sì |
| `catalogChanged` | `CatalogChangedNotification(long CatalogVersion)` | agente → shell | sì |
| `launchProgress` | `LaunchProgress(Guid CatalogItemId, LaunchStep Step, string? ErrorCode)` | agente → shell | sì |
| `foregroundChanged` | `ForegroundChanged(bool ShellInForeground, bool GameInForeground, Guid? CatalogItemId)` | agente → shell | sì |
| `showMessage` | `ShowMessage(string Text, DateTimeOffset ReceivedAt)` | agente → shell | sì |
| `accessRequestChanged` | `AccessRequestChanged(AccessRequestStatus Status)` | agente → shell | sì |
| `connectivityChanged` | `ConnectivityChanged(bool ServerOnline)` | agente → shell | sì |
| `closeWindows` | `CloseWindows(Guid OperationId, IReadOnlyList<int> ProcessIds)` | agente → shell | no (Q73) |
| `shellInfo` | `ShellInfo(string MediaBaseUrl, int ProtocolVersion)` | shell → frontend | solo shell → frontend |

Tipi di supporto (`ShellViews.cs`):
- `enum ShellRequestOutcome { Accepted, Rejected, Failed }`.
- `enum LaunchStep { Requested, ProcessStarted, LauncherDetected, GameDetected, Failed, TimedOut }`.
- `enum AccessRequestStatus { None, Pending, Rejected, Expired, Cancelled, Accepted }`.
- `StationSnapshot(int StationNumber, string DisplayName, StationState State, bool ServerOnline, SessionTick? Session, long RateCentsPerHour, int MinimumMinutes, AccessRequestStatus AccessRequest, long CatalogVersion, IReadOnlyList<ShellCatalogItem> Catalog, ShowMessage? PendingMessage)`.
- `SessionTick(Guid SessionId, bool TimeStarted, bool IsPaused, long EffectiveSeconds, long EstimatedAmountCents, bool IsEstimate, DateTimeOffset AsOf)` (TR-07: solo visualizzazione).
- `ShellCatalogItem(Guid Id, string Name, CatalogItemKind Kind, CatalogLauncher Launcher, string Description, string? CoverFileName, string? LogoFileName, string Row, int SortOrder)`: **mai** `LaunchCommand`, `LaunchArguments` o `ExecutableMatchers` (AG-07). `CoverFileName`/`LogoFileName` = `<sha256>.<ext>`, il frontend li compone con `ShellInfo.MediaBaseUrl` (FE-11).

Elenchi chiusi esposti come costanti per shell e frontend (`ShellMessageRouting.cs`, solo dati): `FrontendToAgentTypes` (7 tipi: `getSnapshot` … `callStaff`), `AgentToFrontendTypes` (10 tipi), `ShellOnlyTypes` (`shellHello`, `foregroundReport`, `closeWindows`, `closeWindowsDone`, `shellInfo`).

### 5.2 Aggiunte al protocollo agente↔server (Q72)

Aggiunte **in coda** ai record posizionali (nessun cambio di `AgentProtocol.Version`: nessun agente è ancora in produzione):
- `HelloResponse` + `StationState ServerState`, `SessionView? OpenSession` — l'agente conosce subito lo stato autorevole e la sessione aperta, senza indovinare il trigger di avvio.
- `SessionView` + `long RateCentsPerHourSnapshot`, `int MinimumMinutesSnapshot` — la stima del cliente usa la tariffa e il minimo congelati (TR-01, D-23), non la tariffa corrente di `StationConfig`.

Il server li riempie nel piano 035; qui si aggiornano solo i tipi e i punti di costruzione esistenti (server, `tools/Underdome.FakeAgent`, test) con valori provvisori compilabili (`ServerState = StationState.Off`, `OpenSession = null`, snapshot `0`), marcati `// TODO 035`. Il piano 035 li sostituisce.

### 5.3 `Underdome.Domain/Catalog/ExecutableMatcher.cs` (Q65)

```csharp
public enum ExecutableMatcherKind { FileName, FullPath, Folder }
public sealed record ExecutableMatcher(ExecutableMatcherKind Kind, string Value)
{
    public static bool TryParse(string? raw, [NotNullWhen(true)] out ExecutableMatcher? matcher, out string? error);
    public bool RequiresPath { get; }                         // FullPath e Folder
    public bool Matches(string processFileName, string? processFullPath);
}
```
Sintassi (proposta Q65):
- **FileName**: nessun `\`, `/`, `:`; termina in `.exe`; niente caratteri jolly `*` `?` né caratteri non validi nei nomi; confronto `OrdinalIgnoreCase` con il nome dell'immagine del processo.
- **FullPath**: `X:\…\nome.exe` assoluto locale (niente UNC, `..`, `.`, flussi alternativi `:`), confronto `OrdinalIgnoreCase` sul percorso completo normalizzato (separatori `\`, niente `\` doppi).
- **Folder**: `X:\…\` assoluto locale terminato da `\`; corrisponde a qualunque `.exe` **sotto** la cartella (confine di segmento: `D:\Games\Fort\` non corrisponde a `D:\Games\Fortnite\x.exe`).
- `Matches` con `processFullPath == null` e matcher che richiede il percorso → `false` (mai eccezioni).
- Lunghezza massima 260 (allineata al server).

### 5.4 `Underdome.Domain/Billing/SessionEstimator.cs` (TR-07)

```csharp
public sealed record SessionEstimate(long EffectiveSeconds, long BilledSeconds, long AmountCents, bool MinimumApplied);
public static class SessionEstimator
{
    // effectiveSecondsAtAsOf: secondi effettivi noti all'istante asOf (dal server o dal journal locale);
    // running: tempo partito e sessione non in pausa. Nessun double: secondi in long, importo in decimal.
    public static SessionEstimate Estimate(long effectiveSecondsAtAsOf, DateTimeOffset asOf, bool running,
        long rateCentsPerHour, int minimumMinutes, DateTimeOffset now);
}
```
- Secondi effettivi = `effectiveSecondsAtAsOf + (running ? max(0, now − asOf in secondi interi) : 0)`.
- Fatturati e importo con **la stessa funzione di arrotondamento** di `BillingCalculator` (estrarre in `Billing/BillingMath.cs` un metodo `internal static long AmountCents(long rateCentsPerHour, long billedSeconds)` usato da entrambi; nessun cambio di comportamento di `BillingCalculator`).
- Prima del primo gioco (`effectiveSecondsAtAsOf = 0`, `running = false`) restituisce il minimo (TR-02): il frontend decide se mostrarlo (M5).

### 5.5 Documentazione

Aggiornare `docs/04-progettazione-tecnica.md`: §4 (campi nuovi di `HelloResponse` e `SessionView`), §5 (tabella completa dei messaggi di 5.1, regola degli enum come stringhe, `foregroundReport`/`closeWindows` solo shell, `shellInfo`), con riferimento a questo piano e alle domande Q61, Q72, Q73.

### 5.6 File

- Creare: `src/Underdome.Contracts/Shell/ShellProtocol.cs`, `ShellMessages.cs`, `ShellViews.cs`, `ShellMessageRouting.cs`; `src/Underdome.Domain/Catalog/ExecutableMatcher.cs`; `src/Underdome.Domain/Billing/SessionEstimator.cs`, `BillingMath.cs`.
- Modificare: `src/Underdome.Contracts/Agents/Hello.cs`, `SessionView.cs`, `BillingCalculator.cs` (solo per usare `BillingMath`), punti di costruzione di `HelloResponse`/`SessionView` nel server, in `tools/Underdome.FakeAgent` e nei test.
- Test: `tests/Underdome.Domain.Tests/Catalog/ExecutableMatcherTests.cs`, `Billing/SessionEstimatorTests.cs`; `tests/Underdome.Server.Tests/Agents/ShellContractsSerializationTests.cs` (o file nuovo nello stesso progetto, che già referenzia `Contracts`).
- Fixture d'oro: `tests/fixtures/shell-protocol/*.json`, un file per tipo di messaggio (generati dal test e confrontati: se cambia il JSON il test fallisce). Le useranno anche agente (041), shell (042) e frontend (043).

## 6. Criteri di accettazione

1. Ogni messaggio di 5.1 si serializza con il `type` previsto e si deserializza nel tipo giusto; un `type` sconosciuto o assente è un errore; gli enum della pipe sono stringhe. [AG-07, NF-09]
2. `ShellCatalogItem` non ha proprietà per comando, argomenti o matcher (verifica per riflessione). [AG-07]
3. Gli elenchi `FrontendToAgentTypes`, `AgentToFrontendTypes`, `ShellOnlyTypes` sono disgiunti e coprono tutti i `JsonDerivedType`. [AG-07]
4. Il formato JSON dell'hub agente non cambia per `StationState`, `CatalogItemKind`, `CatalogLauncher` (restano numerici sull'hub). [AG-02]
5. `HelloResponse` e `SessionView` hanno i campi nuovi; la soluzione compila e tutti i test esistenti restano verdi. [AG-02, TR-07, TR-01]
6. `ExecutableMatcher` accetta e rifiuta secondo 5.3 e confronta senza distinzione di maiuscole, con confini di cartella corretti. [AG-09, TR-03]
7. `SessionEstimator` dà gli stessi importi di `BillingCalculator` sui casi obbligatori di `billing-rules` applicabili a una sessione aperta, e non usa `double`. [TR-07, TR-02]
8. `docs/04-progettazione-tecnica.md` §4 e §5 aggiornati. [AG-04]

## 7. Casi di test

| Criterio | Tipo | Input | Atteso |
| --- | --- | --- | --- |
| 1 | xUnit `ShellContractsSerializationTests` (`[Theory]` su tutti i tipi) | ogni messaggio con valori d'esempio; JSON con `"type":"launchItemX"`; JSON senza `type` | JSON uguale alla fixture d'oro; eccezione per gli ultimi due. Trait `AG-07` |
| 1 | xUnit | `RequestResult` con `Outcome = Rejected` | `"outcome":"Rejected"` (stringa). Trait `NF-09` |
| 2 | xUnit | riflessione su `ShellCatalogItem` e `StationSnapshot` | nessuna proprietà `LaunchCommand`, `LaunchArguments`, `ExecutableMatchers`, `Path`. Trait `AG-07` |
| 3 | xUnit | insiemi di 5.1 contro gli attributi `JsonDerivedType` | unione = tutti, intersezioni vuote. Trait `AG-07` |
| 4 | xUnit | `StationStatus(StationState.InGame, …)` serializzato come fa SignalR | `"state":6`. Trait `AG-02` |
| 5 | Comando (qa) | `./scripts/test.ps1` | tutto verde |
| 6 | xUnit `ExecutableMatcherTests` `[Theory]` | `FortniteClient-Win64-Shipping.exe` vs processo `fortniteclient-win64-shipping.EXE`; `D:\Games\LoL\Game\League of Legends.exe` vs stesso percorso con maiuscole diverse; cartella `D:\Games\Fort\` vs `D:\Games\Fortnite\a.exe` (falso) e `D:\Games\Fort\bin\a.exe` (vero); rifiuti: `*.exe`, `..\a.exe`, `\\srv\a.exe`, `C:\a.exe:ads`, `a.txt`, stringa di 261 caratteri, vuota; matcher `FullPath` con `processFullPath = null` | come descritto. Trait `AG-09`, `TR-03` |
| 7 | xUnit `SessionEstimatorTests` | casi obbligatori `billing-rules` come sessione aperta (`asOf` = inizio, `now` = inizio + durata, `running = true`): 20 min 3,00 €/h → 150; 20 min 4,00 €/h → 200; 30 min → 150; 1 h 40 min → 500 e 667; 50 min 4,00 → 333; 1 h 12 min → 360; 2 h 05 min → 625; nessun gioco (`running = false`, 0 s) → 150; 40 min 30 s → 203 | importi indicati. Trait `TR-07`, `TR-02` |
| 7 | xUnit | `running = false` con 2 700 s noti e `now` +10 min (pausa) | 2 700 s, 225 c (pausa non fatturata, TR-05) |
| 7 | xUnit | `now < asOf` (orologio indietro) | nessun secondo negativo |
| 7 | Ispezione (qa) | `Grep "double\|float\|TotalSeconds\|TotalMinutes" src/Underdome.Domain/Billing` | nessuna occorrenza nuova |
| 8 | Ispezione (qa) | `docs/04-progettazione-tecnica.md` §4–§5 | tabelle aggiornate |

Casi obbligatori di `billing-rules`: quelli applicabili a una stima di sessione aperta sono nel criterio 7; tariffa cambiata durante la sessione (vale lo snapshot) è coperta dal fatto che la stima riceve `RateCentsPerHourSnapshot` (verificato nel piano 041); eventi duplicati e tempo prima del primo gioco sono sul server (005, 012, 035).

## 8. Vincoli e rischi

- **Compatibilità dell'hub**: mettere `JsonStringEnumConverter` sul tipo `StationState` romperebbe il protocollo SignalR con server e FakeAgent: il criterio 4 lo impedisce.
- **Record posizionali**: aggiungere parametri rompe i costruttori in server, FakeAgent e test; vanno aggiornati tutti in questo piano (valori provvisori), riempiti davvero nel 035.
- **Contracts senza logica** (§1): niente metodi di framing o validazione qui; framing della pipe in agente (041) e shell (042), verificati contro le stesse fixture.
- Nessun impatto su anticheat, privilegi o segreti.

## 9. Fuori ambito

- Implementazione della pipe (041, 042), del frontend (043), del riconoscimento dei processi (044).
- Riempimento dei campi nuovi lato server e verifica `Kind = Game` (035).

## 10. Domande decise

Le risposte vanno scritte qui prima dell'implementazione.

| # | Domanda | Proposta consigliata | Alternative |
| --- | --- | --- | --- |
| Q61 | **Chi rileva l'applicazione in primo piano (AG-04, FE-04)?** La progettazione (§5) fa mandare `ForegroundChanged` dall'agente alla shell, ma l'agente è un servizio nella sessione 0 e Windows non gli permette di leggere la finestra in primo piano della sessione del cliente (`GetForegroundWindow` funziona solo nel desktop del chiamante). | La **shell** legge la finestra in primo piano (`GetForegroundWindow` + `GetWindowThreadProcessId`, API standard, ogni secondo, solo quando cambia) e manda all'agente `foregroundReport(processId)`; l'agente associa il processo al catalogo con il proprio elenco dei processi, lo mette nell'heartbeat e rimanda `foregroundChanged` al frontend. Il conteggio (TR-03) non dipende mai dal primo piano. Si aggiorna §5. | (B) Un secondo piccolo eseguibile "sentinella" avviato dall'agente nella sessione del cliente: più superficie e un processo in più. (C) Rinunciare al primo piano nell'heartbeat e mandare solo la voce del catalogo in esecuzione; la shell sospende il frontend con i propri eventi di attivazione della finestra (AG-04 resterebbe parziale). |
| Q65 | **Formato dei matcher degli eseguibili (`ExecutableMatchers`, AG-09).** Il catalogo (piano 019) accetta qualunque stringa, ma non è definito come si confronta con i processi. | Tre forme, senza caratteri jolly: **nome del file** (`FortniteClient-Win64-Shipping.exe`), **percorso completo** (`D:\Games\…\gioco.exe`) e **cartella** terminata da `\` (qualunque `.exe` dentro). Confronto senza distinzione di maiuscole. Il server rifiuta da subito i formati diversi (piano 035). | (B) Ammettere i caratteri jolly `*` e `?` (più flessibile, più facile sbagliare e far partire il tempo per un processo sbagliato). (C) Solo nome del file (più semplice, ma due giochi con lo stesso nome di eseguibile non si distinguono). |
| Q72 | **Aggiunte al protocollo agente↔server (§4).** All'avvio l'agente non sa in che stato il server ha la postazione, e per stimare l'importo tra un aggiornamento e l'altro non conosce la tariffa congelata della sessione (TR-01) ma solo quella corrente. | Aggiungere in coda a `HelloResponse` lo stato del server e la sessione aperta, e a `SessionView` tariffa e minimo congelati. Nessun cambio di versione del protocollo (nessun agente installato). | (B) Lasciare §4 com'è: l'agente prova i trigger di avvio e accetta i rifiuti (come fa il FakeAgent) e stima con la tariffa corrente, sbagliando la stima quando la tariffa cambia durante una sessione. |
| Q73 | **Chiusura ordinata delle applicazioni (AG-10, WL-05).** L'agente nella sessione 0 non può mandare messaggi alle finestre della sessione del cliente, quindi da solo può solo terminare i processi in modo brusco (rischio di salvataggi persi). | Nuovo messaggio solo-shell `closeWindows(processIds)`: la shell manda `WM_CLOSE` (come la X della finestra) alle finestre di quei processi e risponde `closeWindowsDone`; dopo `Agent:Close:GraceSeconds` (10 s) l'agente termina quelli ancora aperti. Si aggiorna §5. | (B) Solo terminazione forzata dall'agente, senza passare dalla shell (più semplice, chiusura brusca). |

## 11. Stato

`approvato` (2026-12-15). L'utente ha approvato in blocco tutte le proposte consigliate delle domande aperte Q61–Q77.

`implementato` (2026-12-15, `server-engineer`). `dotnet build Underdome.sln -c Debug`: 0 avvisi, 0 errori; `dotnet test Underdome.sln`: Domain 731, Agent 2, Server 1109, tutti verdi.

Note:
- Test di dominio scritti prima del codice (`ExecutableMatcherTests`, `SessionEstimatorTests`, quest'ultimo confronta anche la stima con `BillingCalculator` sulla stessa sessione aperta).
- `ExecutableMatcher`: `Value` è il testo accettato così com'è (niente normalizzazione del matcher); `/` nel matcher è rifiutato (solo `\`). Il percorso del processo invece si normalizza (`/` → `\`, prefisso `\\?\` tolto, `\` doppi compressi) e un percorso del processo con segmenti `.`/`..` non corrisponde mai. Nomi con spazio iniziale/finale o punto finale sono rifiutati. La cartella radice (`D:\`) è ammessa (il piano non la esclude). I messaggi d'errore di `TryParse` sono tecnici in inglese: il server li traduce (piano 035).
- `SessionEstimator`: secondi noti negativi portati a 0; tariffa o minimo negativi → `ArgumentOutOfRangeException`.
- Fixture d'oro in `tests/fixtures/shell-protocol/<type>.json` (22 file, JSON compatto senza a capo); si rigenerano solo di proposito con `UNDERDOME_UPDATE_FIXTURES=1`.
- `HelloResponse`/`SessionView`: valori provvisori `// TODO 035` in `AgentHub.Hello` e `SessionService.BuildSessionView`; nessun altro punto di costruzione esisteva (FakeAgent e test ricevono solo i tipi).

File toccati:
- Creati: `src/Underdome.Contracts/Shell/ShellProtocol.cs`, `ShellMessages.cs` (con `ShellMessageTypes`), `ShellViews.cs`, `ShellMessageRouting.cs`; `src/Underdome.Domain/Catalog/ExecutableMatcher.cs`; `src/Underdome.Domain/Billing/SessionEstimator.cs`, `BillingMath.cs`; `tests/Underdome.Domain.Tests/Catalog/ExecutableMatcherTests.cs`, `tests/Underdome.Domain.Tests/Billing/SessionEstimatorTests.cs`; `tests/Underdome.Server.Tests/Agents/ShellContractsSerializationTests.cs`; `tests/fixtures/shell-protocol/*.json`.
- Modificati: `src/Underdome.Contracts/Agents/Hello.cs`, `SessionView.cs`; `src/Underdome.Domain/Billing/BillingCalculator.cs` (solo `BillingMath`); `src/Underdome.Server/Agents/AgentHub.cs`, `src/Underdome.Server/Sessions/SessionService.cs` (valori provvisori); `docs/04-progettazione-tecnica.md` §4 e §5.

`testato` (2026-12-18, `qa-engineer`). Verifica indipendente dal piano: criteri 1–4 `ShellContractsSerializationTests` (fixture d'oro, tipo sconosciuto/assente, enum stringa sulla pipe e numerici sull'hub, viste senza comandi, elenchi disgiunti); 5 `HelloResponseAndSessionView_CarryNewFieldsAtTheEnd` e suite verde; 6 `ExecutableMatcherTests`; 7 `SessionEstimatorTests` (tutti i casi obbligatori applicabili di `billing-rules`, pausa, orologio indietro; ispezione: nessun `double`/`float`/`TotalSeconds`/`TotalMinutes` in `src/Underdome.Domain/Billing`); 8 `docs/04` §4–§5 aggiornati.

- Test aggiunto da qa: `ExecutableMatcherTests.Matches_DriveRootFolder_EveryExeOnThatDriveOnly` (D-34: `D:\` ammesso come cartella, ogni `.exe` dell'unità corrisponde, launcher compresi; mai un'altra unità, una `.dll` o un percorso con `..`). Scostamenti dello Stato coerenti con requisiti e decisioni (radice di unità ammessa = D-34).
- Suite: `./scripts/ci.ps1` verde (build Release 0 avvisi; xUnit 2 450 passati, 0 falliti, 1 saltato [`PublishedStation_HasOnlyAllowedNativeBinaries_AndNoDrivers`, senza `artifacts/station`]: Domain 740, Agent 303, Agent.IntegrationTests 19, Shell 126, Server 1 262; Vitest 400 [design-system 90, client-ui 65, panel 245]; Pester 202, 0 falliti; PSScriptAnalyzer pulito); `dotnet test Underdome.sln` ripetuto 5 volte di fila: 5 su 5 verdi, ognuna con 2 450 passati, 0 falliti, 1 saltato.
- Da collaudare sul PC pilota: guida `docs/guides/pilot-m4-agent-shell.md` §12 (esiti in `docs/06-collaudo-pilota.md`): nessun passo specifico (codice condiviso); la stima è visibile nella schermata provvisoria (voci 3 e 7a–7d).

**Stato finale: `chiuso` (2026-12-29).** M4 chiusa: QA verificato, revisione di sicurezza approvata con riserve (rilievi rimandati a M6 in `docs/02-piano-di-lavoro.md`), prova generale tablet + PC di Max riuscita (`docs/06-collaudo-pilota.md`).
