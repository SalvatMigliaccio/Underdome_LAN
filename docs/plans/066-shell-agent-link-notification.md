# 066 – Shell: avviso al frontend quando la pipe verso l'agente cade e quando si ricollega

## 1. Obiettivo

Quando la pipe verso l'agente cade, la shell lo dice subito al frontend con un messaggio locale `agentLinkChanged { connected: false }`. Quando la stretta di mano riesce di nuovo manda `agentLinkChanged { connected: true }`. Oggi la shell risponde `agent-unavailable` solo alle richieste (piano 042), quindi senza azioni del cliente il frontend resta sulla schermata di prima (limite emerso nel piano 060, §10). Il messaggio nasce nella shell, non passa dall'agente e non serve polling.

## 2. Requisiti

- Milestone: **M5**, casella 1 (schermate scelte dallo stato: "Collegamento in corso" del piano 060). È una correzione del 042 e del 060.
- **NF-04**: dopo un crash o un arresto dell'agente la postazione mostra lo stato giusto e si riallinea da sola.
- **AG-08**: l'avviso è coerente con il riavvio e l'adozione della shell da parte dell'agente (040, 054 Q93).
- **AG-07**, **SC-01**: elenco chiuso dei messaggi. `agentLinkChanged` lo genera solo la shell; dalla pipe non si accetta, verso l'agente non si inoltra.
- **FE-04**, **NF-03**: con WebView2 sospeso (gioco in primo piano) l'avviso aspetta la ripresa, come gli altri messaggi, e non risveglia il browser.

## 3. Lato

**Condiviso + postazione** (`docs/04-progettazione-tecnica.md` §1):
- `src/Underdome.Contracts/Shell/ShellMessages.cs`, `ShellMessageRouting.cs`;
- `tests/fixtures/shell-protocol/agentLinkChanged.json` (nuova);
- `src/Underdome.Shell` (`Bridge/WebBridge.cs`, `Bridge/FrontendQueue.cs` nuovo, `MainWindow.xaml.cs`);
- test in `tests/Underdome.Server.Tests` (contratti), `tests/Underdome.Shell.Tests`, `tests/Underdome.Agent.Tests` (solo l'elenco dei tipi rifiutati);
- `docs/04-progettazione-tecnica.md` §5;
- `docs/guides/pilot-m5-client-ui.md`.

## 4. Implementatore

**`windows-agent-engineer`**. È il primo di due piani: il **067** (`frontend-engineer`, `web/client-ui`) dipende da questo, cioè da contratto, fixture e comportamento della shell.

**Dipendenza temporanea sui test web.** Il test `fixtures.test.ts` di `web/client-ui` controlla che ogni fixture in `tests/fixtures/shell-protocol/` corrisponda a un tipo noto al frontend. Dopo questo piano, finché non si chiude il 067, quel test fallisce per la sola `agentLinkChanged`: è previsto. Chi implementa il 066 **non tocca `web/`** (lì sta lavorando `frontend-engineer` sul 062). Il QA si fa una volta sola dopo 066 + 067, con la suite intera verde.

## 5. Progettazione

### 5.1 Contratto (`Underdome.Contracts.Shell`)

In `ShellMessages.cs`, nella sezione "shell → frontend":

```text
ShellMessageTypes.AgentLinkChanged = "agentLinkChanged"
[JsonDerivedType(typeof(AgentLinkChanged), ShellMessageTypes.AgentLinkChanged)]

/// Stato della pipe shell↔agente, generato dalla shell per il frontend (piano 066). Mai dalla pipe, mai verso l'agente.
// Req: NF-04, AG-07
public sealed record AgentLinkChanged(bool Connected) : ShellMessage;
```

- In `ShellMessageRouting.ShellOnlyTypes` si aggiunge `ShellMessageTypes.AgentLinkChanged`, come `shellInfo`. `FrontendToAgentTypes` (7) e `AgentToFrontendTypes` (10) restano invariati.
- `ShellProtocol.Version` resta invariato. Il messaggio non attraversa la pipe; un frontend vecchio lo scarta come tipo sconosciuto e una shell vecchia non lo manda, quindi il frontend 067 torna al comportamento di oggi.
- Nuova fixture d'oro `tests/fixtures/shell-protocol/agentLinkChanged.json`, generata dal test dei contratti con `Connected = false`: `{"type":"agentLinkChanged","connected":false}`.

**Perché in Contracts con fixture.** Si segue il precedente di `shellInfo`: un solo elenco chiuso di tipi, discriminatore nel `JsonDerivedType` e fixture d'oro condivisa da shell e frontend (allineamento C# ↔ TS, piano 043 §5.6). Un messaggio definito solo nella shell non avrebbe una fixture da far leggere al validatore del frontend.

### 5.2 La pipe non accetta il messaggio

- Shell: `ShellMessageCodec.TryDecodeFromAgent` ammette solo `FromAgentTypes`, cioè `AgentToFrontendTypes` più `closeWindows`. `agentLinkChanged` resta escluso senza modifiche al codice; serve solo il test (§7). Un agente compromesso, o un processo che si spaccia per l'agente, non può quindi falsare lo stato del collegamento.
- `WebBridge.OnAgentMessageAsync`: anche se il messaggio arrivasse, non è in `AgentToFrontend` e non si inoltra (già così).
- Agente: `ShellMessageCodec.TryDecodeInbound` rifiuta il tipo con `wrong-direction`, perché ammette solo `InboundTypes`. Nessuna modifica al codice; si aggiunge `"agentLinkChanged"` all'elenco `NotInbound` di `PipeProtocolTests`.
- Frontend → shell: `agentLinkChanged` non è in `FrontendToAgentTypes`, quindi `OnWebMessageAsync` lo scarta come `not-allowed` (già così; serve solo il test).

### 5.3 Quando la shell manda l'avviso (`WebBridge`)

Nuovi metodi pubblici di `WebBridge`:

```text
/// Cambio di stato della pipe: avviso al frontend (piano 066). Chiamato in modo sincrono dal gestore di
/// IAgentLink.ConnectionChanged, sul thread del ciclo della pipe.
public void OnAgentLinkChanged(bool connected) => Post(new AgentLinkChanged(connected));

/// Pagina caricata (NavigationCompleted riuscito, anche dopo il ricaricamento del render): shellInfo e poi lo
/// stato attuale della pipe. Sostituisce SendShellInfo().
public void OnPageReady()
{
    Post(new ShellInfo(_mediaBaseUrl, ShellProtocol.Version));
    Post(new AgentLinkChanged(_agent.IsConnected));
}
```

- `SendShellInfo()` viene rinominato in `OnPageReady()`, con i test aggiornati.
- **Ordine rispetto ai messaggi dell'agente.** `AgentPipeClient.ServeAsync` alza `ConnectionChanged(true)` *prima* di passare il primo messaggio (`MessageReceived(first)`) e `ConnectionChanged(false)` nel `finally`, *dopo* l'ultimo. In `MainWindow` il gestore chiama `_bridge.OnAgentLinkChanged(connected)` **in modo sincrono** sul thread della pipe e solo dopo rimanda il resto al dispatcher:

  ```text
  _agent.ConnectionChanged += (_, connected) =>
  {
      _bridge.OnAgentLinkChanged(connected);                               // accodato subito: ordine garantito
      Dispatcher.BeginInvoke(() => OnAgentConnectionChanged(connected));
  };
  ```

  `IFrontendPort.Post` mette in coda con `Dispatcher.BeginInvoke` nello stesso ordine in cui `MessageReceived` accoda i messaggi dell'agente. Così il frontend riceve `connected: true` prima di qualunque messaggio della nuova connessione e `connected: false` dopo l'ultimo della vecchia. L'ordine di `AgentPipeClient` resta com'è oggi e si fissa con un test (§7, criterio 3).
- **Nessun avviso a vuoto.** `ConnectionChanged` si alza solo dopo una stretta di mano riuscita (`true`) e, per quella connessione, una sola volta alla caduta (`false`). I tentativi falliti (pipe assente, timeout, server rifiutato da `PipeServerVerifier`, `shellHello` rifiutato) non producono avvisi: con l'agente fermo la shell non manda un `false` ogni `ReconnectMilliseconds`.
- **Pagina caricata dopo il cambio.** `PostNow` scarta i messaggi finché `_pageReady` è falso, quindi un avviso mandato prima del caricamento si perde. Per questo `OnPageReady` rimanda lo stato attuale. Lo stato finale è sempre giusto: `_connected` viene scritto *prima* che parta l'evento, e tutti i `Post` passano dallo stesso dispatcher. Al peggio il frontend riceve un doppione, che il 067 tratta come idempotente.

### 5.4 Coda con WebView2 sospeso (`Bridge/FrontendQueue.cs`, nuovo)

La coda dei messaggi tenuti da parte durante la sospensione (oggi `LinkedList` e `MaxPendingWhileSuspended` dentro `MainWindow`) passa in una classe pura e testabile:

```text
/// Messaggi per il frontend tenuti da parte mentre WebView2 è sospeso (FE-04, NF-03; piani 042 e 066).
// Req: FE-04, NF-03, NF-04
internal sealed class FrontendQueue
{
    public FrontendQueue(int capacity);            // MainWindow: 256, come oggi
    public void Enqueue(ShellMessage message);
    public IReadOnlyList<ShellMessage> Drain();    // in ordine d'arrivo, svuota la coda
    public int Count { get; }
}
```

Regole:
1. `SessionTickNotification`: si tiene solo l'ultimo; il precedente si toglie dalla sua posizione e il nuovo va in fondo (come oggi).
2. `AgentLinkChanged`: si tengono **tutti**, nell'ordine. Non si sostituiscono: l'ordine rispetto ai messaggi della vecchia e della nuova connessione conta. Sono pochi, perché ogni avviso corrisponde a una stretta di mano riuscita o a una caduta.
3. Oltre `capacity` si toglie il messaggio **più vecchio che non sia un `AgentLinkChanged`**. Se in coda ci sono solo `AgentLinkChanged`, non si toglie nulla: la crescita resta limitata dal numero di cadute. Altrimenti un `connected: true` scartato lascerebbe il frontend su "Collegamento in corso" senza motivo.

`MainWindow.IFrontendPort.Post` usa `FrontendQueue.Enqueue` quando `_suspended`; `ResumeWebView` usa `Drain()` e passa ogni messaggio a `PostNow`. Il comportamento visibile resta quello di oggi, salvo la regola 3.

### 5.5 Fotografia alla riconnessione: tolta dalla shell (Q107 = A, da confermare)

Oggi, su `ConnectionChanged(true)`, `MainWindow.OnAgentConnectionChanged` chiama `_bridge.OnAgentConnectedAsync()`, che manda un `getSnapshot` "per conto del frontend" (piano 042 §5.4). Quella risposta però ha un `requestId` che il frontend non conosce: il ponte del frontend non la abbina a nessuna richiesta e `useShellState` la ignora (`applyMessage`, `case 'snapshot': return state`). È lavoro sprecato per l'agente. Con il 067 è il frontend a chiedere la fotografia quando riceve `connected: true`.

- Con **Q107 = A** si toglie `WebBridge.OnAgentConnectedAsync` e la sua chiamata. `OnAgentConnectionChanged(true)` continua solo a fare `_foreground.Reset()`, così il primo piano viene rimandato all'agente. Il test `OnAgentConnected_RequestsSnapshot` viene sostituito da quello del criterio 7.
- Con **Q107 = B** il codice resta com'è.

### 5.6 Rapporto con il riavvio della shell da parte dell'agente (AG-08, 040, 054)

Nessuna modifica all'agente. I casi, tutti coperti da §5.3:

| Caso | Cosa succede alla pipe | Avvisi al frontend |
| --- | --- | --- |
| Agente fermato (`Stop-Service`) o in crash, shell viva | 040: all'arresto l'agente non chiude la shell; la pipe cade | `false` subito |
| Agente riavviato | al primo controllo adotta la shell già presente (Q93); la shell, che ritenta ogni `ReconnectMilliseconds`, rifà la stretta di mano | `true`, poi i messaggi dell'agente (`stateChanged`, `connectivityChanged`) |
| Agente riavviato, ma la shell non è più quella sorvegliata (054) | la pipe rifiuta la shell (`not-supervised-shell`); l'agente la chiude e ne avvia una nuova | resta `false`; la shell nuova carica la pagina e manda `shellInfo` + `false`, poi `true` alla prima stretta di mano |
| Shell in crash o chiusa, riavviata dall'agente entro 3 s | pagina nuova, pipe da ricollegare | dopo il caricamento: `shellInfo` + stato attuale (`false` o `true`), poi `true` al collegamento |
| Ricaricamento del render (`RenderProcessExited`, una volta) | pipe invariata | `OnPageReady` rimanda lo stato attuale |
| Logout del cliente | la sessione e la shell si chiudono | nessuno (non c'è più pagina) |

### 5.7 Documentazione

- `docs/04-progettazione-tecnica.md` §5: nuova riga della tabella, `agentLinkChanged` | `AgentLinkChanged(Connected)` | shell → frontend | solo shell → frontend. Nel paragrafo "Shell ↔ frontend": "`ShellOnlyTypes` non attraversano mai il ponte (tranne `shellInfo` e `agentLinkChanged`, generati dalla shell)", più una frase sull'ordine (§5.3) e sulla coda (§5.4). Con Q107 = A, nota che la shell non chiede più la fotografia alla riconnessione.
- `docs/guides/pilot-m5-client-ui.md`: sezione "Piano 066" con i passi di collaudo di §7 (Q96: ogni implementatore scrive il collaudo della sua parte).

## 6. Criteri di accettazione

1. `AgentLinkChanged(bool Connected)` esiste, si serializza come `{"type":"agentLinkChanged","connected":false}` uguale alla fixture d'oro e si deserializza nello stesso tipo. Sta in `ShellOnlyTypes`; i tre elenchi di instradamento restano disgiunti e coprono tutti i tipi derivati; `FrontendToAgentTypes` resta a 7 e `AgentToFrontendTypes` a 10. [AG-07, NF-04]
2. La shell rifiuta `agentLinkChanged` arrivato dalla pipe (`TryDecodeFromAgent` → `null`), l'agente lo rifiuta con `wrong-direction` (`TryDecodeInbound`) e il ponte lo scarta se arriva dal frontend (`not-allowed`, nulla mandato all'agente). [SC-01, AG-07]
3. `AgentPipeClient` alza `ConnectionChanged(true)` dopo la stretta di mano riuscita e prima del primo `MessageReceived`, e `ConnectionChanged(false)` una volta sola alla caduta, dopo l'ultimo `MessageReceived`. Nessun `ConnectionChanged` per pipe assente, server rifiutato, `shellHello` rifiutato o timeout della stretta di mano. [NF-04]
4. `WebBridge.OnAgentLinkChanged(false/true)` manda al frontend `agentLinkChanged` con il valore giusto. In una sequenza "caduta → riconnessione → messaggio dell'agente" il frontend riceve, in ordine, `connected:false`, `connected:true` e poi il messaggio. [NF-04]
5. `WebBridge.OnPageReady()` manda `shellInfo` e subito dopo `agentLinkChanged` con `IsConnected` del collegamento (vero o falso). [NF-04, FE-11]
6. `FrontendQueue`: dei tick tiene solo l'ultimo; tiene tutti gli `AgentLinkChanged` in ordine; oltre la capacità toglie il più vecchio che non sia un `AgentLinkChanged`; `Drain` restituisce i messaggi in ordine e svuota la coda. `MainWindow` usa `FrontendQueue` al posto della lista interna. [FE-04, NF-03, NF-04]
7. (Q107 = A) Al collegamento la shell non manda più `getSnapshot` all'agente per conto del frontend; `OnAgentConnectionChanged(true)` fa solo il reset del primo piano. (Q107 = B: invariato.) [NF-03]
8. Nessun testo nuovo visibile al cliente nella shell; nessuna configurazione nuova; nessuna API nuova di Windows. [NF-10, NF-09, AG-11]
9. `docs/04-progettazione-tecnica.md` §5 e la guida del pilota sono aggiornati (§5.7). [NF-04]
10. `dotnet build -c Debug` e `-c Release` senza warning; `dotnet test` verde. Il solo test web rosso previsto, fino al 067, è la copertura delle fixture in `web/client-ui/src/bridge/fixtures.test.ts`. [NF-04]

## 7. Casi di test

| Criterio | Tipo | Input | Atteso |
| --- | --- | --- | --- |
| 1 | xUnit `ShellContractsSerializationTests` (Server.Tests): campione `[ShellMessageTypes.AgentLinkChanged] = new AgentLinkChanged(Connected: false)`; fixture rigenerata una volta con `UNDERDOME_UPDATE_FIXTURES=1` e poi controllata a mano | serializzazione e deserializzazione | JSON uguale alla fixture; stesso tipo; `RoutingLists_AreDisjointAndCoverAllDerivedTypes` verde con i conteggi 7/10. Trait `AG-07` |
| 2 | xUnit `PipeFramingTests` (Shell.Tests) | `AgentFixtures_AcceptedFromAgent_ShellToAgentRejected` con `agentLinkChanged` fra i rifiutati; `AllFixtures` comprende `agentLinkChanged` (scrittura e rilettura del frame) | `TryDecodeFromAgent` → `null`; frame identico. Trait `SC-01` |
| 2 | xUnit `PipeProtocolTests` (Agent.Tests) | `"agentLinkChanged"` aggiunto a `NotInbound` | `TryDecodeInbound` falso, `reason = "wrong-direction"`. Trait `AG-07` |
| 2 | xUnit `WebBridgeTests` | `OnWebMessageAsync(origine giusta, {"type":"agentLinkChanged","connected":true})`; `OnAgentMessageAsync(new AgentLinkChanged(true))` | falso, `FakeAgentLink.Sent` vuoto, nulla inviato al frontend; falso, nulla inviato al frontend. Trait `SC-01` |
| 3 | xUnit `AgentPipeClientTests` (pipe vera con il server finto esistente) | stretta di mano riuscita, il server manda `stateChanged` e chiude; gli eventi si registrano in un'unica lista ordinata | ordine `Connection(true)`, `Message(stateChanged)`, `Connection(false)`; un solo `false`. Trait `NF-04` |
| 3 | stessa classe | pipe assente per 3 tentativi; server rifiutato dalla verifica; `shellHello` rifiutato con `result` dello stesso id; timeout della stretta di mano | nessun `ConnectionChanged`. Trait `NF-04` |
| 4 | xUnit `WebBridgeTests` (`FakeAgentLink`, `FakeFrontendPort`), gestore collegato come in `MainWindow` (`ConnectionChanged` → `OnAgentLinkChanged`, `MessageReceived` → `OnAgentMessageAsync`) | `RaiseConnection(false)`; `RaiseConnection(true)`; `Raise(new StateChanged(Ready, null))` | `Posted` = `agentLinkChanged false`, `agentLinkChanged true`, `stateChanged`, in quest'ordine. Trait `NF-04` |
| 5 | xUnit `WebBridgeTests` | `IsConnected = true`, poi `OnPageReady()`; `IsConnected = false`, poi `OnPageReady()` | `shellInfo`, poi `agentLinkChanged true`; `shellInfo`, poi `agentLinkChanged false`. Trait `NF-04`, `FE-11` |
| 6 | xUnit `FrontendQueueTests` (nuovo) | capacità 3: tick1, `link(false)`, tick2 → `Drain` | `link(false)`, tick2. Trait `FE-04` |
| 6 | stessa classe | capacità 3: `stateChanged`, `link(false)`, `link(true)`, `catalogChanged` | `link(false)`, `link(true)`, `catalogChanged` (tolto `stateChanged`). Trait `NF-04` |
| 6 | stessa classe | capacità 2: `link(false)`, `link(true)`, `link(false)` | tutti e tre, in ordine; poi `Count = 0` dopo `Drain`. Trait `NF-04` |
| 7 | xUnit `WebBridgeTests` (Q107 = A) | `RaiseConnection(true)` con il gestore di §5.3 | `FakeAgentLink.Sent` vuoto (nessun `getSnapshot`); `Posted` = `agentLinkChanged true`. Trait `NF-03` |
| 8 | Ispezione (qa) | `Grep "SetWindowsHookEx\|ReadProcessMemory\|WriteProcessMemory" src/Underdome.Shell`; diff di `Properties/Resources.resx` e `appsettings*.json` | nessuna occorrenza nuova; nessuna chiave nuova |
| 9 | Ispezione | `docs/04` §5 e `docs/guides/pilot-m5-client-ui.md` | riga e frasi presenti |
| 10 | Comando | `./scripts/test.ps1` dopo 066 + 067 | tutto verde |

### Collaudo sul PC pilota (guida `docs/guides/pilot-m5-client-ui.md`, insieme al 067)

1. Shell aperta sulla schermata Blocco o Home, nessuna azione: `Stop-Service UnderdomeAgent` (nome del servizio come da installazione). Entro 1 s compare "Collegamento in corso", senza toccare il controller.
2. `Start-Service`: entro pochi secondi la shell si ricollega (adozione Q93) e torna sulla schermata giusta per lo stato.
3. Gioco in primo piano, agente fermato e poi riavviato mentre il gioco resta aperto; si torna alla shell: nessun risveglio del browser durante il gioco (Gestione attività: CPU di `msedgewebview2` ferma). Al ritorno si vede la schermata giusta.
4. Agente fermato e shell chiusa con Gestione attività (come amministratore): al riavvio dell'agente parte una shell nuova, che mostra "Collegamento in corso" e poi la schermata giusta.

## 8. Vincoli e rischi

- **Anticheat (AG-11..13).** Nessuna API nuova: solo eventi della pipe già esistenti e `PostWebMessageAsJson`. Niente hook, niente overlay.
- **Privilegi (SC-01).** Il messaggio nasce nella shell (utente standard) e porta un solo booleano. La pipe non può falsarlo (§5.2), né in un senso (finto `true` con l'agente giù) né nell'altro.
- **Segreti.** Nessuno; i log restano quelli di oggi (`AgentConnected`, `AgentDisconnected`).
- **NF-09.** Nessuna configurazione nuova; la capacità della coda (256) resta una costante interna, come oggi.
- **Ordine dei messaggi.** La garanzia di §5.3 regge solo finché `ConnectionChanged` si gestisce in modo sincrono prima di passare al dispatcher. Un futuro `BeginInvoke` nel gestore la romperebbe; il test del criterio 4 la protegge.
- **Cadute brevi.** Se la pipe cade e si ricollega in poche centinaia di millisecondi (errore di I/O con l'agente vivo), il frontend mostra "Collegamento in corso" per un istante. È accettato: l'utente ha chiesto l'avviso immediato, e con l'agente vivo questi casi sono rari. Nessun ritardo artificiale.
- **Richieste in volo alla caduta.** Le richieste già inoltrate all'agente prima della caduta non ricevono risposta e scadono nel frontend (`timeout`, `REQUEST_TIMEOUT_MS`). La shell non tiene traccia delle richieste in volo; resta così (§9).
- **Suite web rossa tra 066 e 067** (§4): va detto al QA e alla sessione principale.
- **Da verificare sul pilota:** i passi di §7, in particolare il 3 (sospensione).

## 9. Fuori ambito

- Comportamento del frontend sull'avviso (schermata, nuova fotografia): piano **067**.
- Risposta `agent-unavailable` alle richieste rimaste in volo quando la pipe cade.
- Modifiche all'agente, al supervisore della shell o all'adozione (040, 054).
- Fotografia periodica o polling.

## 10. Stato

`testato` (2026-12-29, `qa-engineer`, ricontrollo del rilavoro di §12). Ordine di §5.3 rispettato: l'unico `agentLinkChanged` in coda va in fondo, dopo i messaggi della connessione caduta e prima di quelli della nuova (`ThousandLinkFlaps_BoundedAndOnlyLastStateInOrder`); ordine caduta → riconnessione → messaggio ancora coperto da `LinkDownThenUpThenAgentMessage_FrontendReceivesInOrder`; `MainWindow` chiama `OnAgentLinkChanged` in modo sincrono prima del `BeginInvoke`. Il test sostituito non lascia scoperto il criterio 6 come modificato da §12: `Drain` che svuota e `Count = 0` stanno in `LinkMessages_OnlyLastKept_MovedToEnd`, l'avviso mai tolto oltre la capacità in `OverCapacity_DropsOldestNonLinkMessage`; il caso 3 di §7 per il criterio 6 ("tutti e tre in ordine") è superato dalla decisione di §12. Criterio 5 ora dallo stato registrato (`OnPageReady_*`, 3 test). `./scripts/ci.ps1` verde: build Release 0 avvisi; xUnit 2 755 (2 754 passati, 0 falliti, 1 saltato `PublishedStation_HasOnlyAllowedNativeBinaries_AndNoDrivers`); Vitest 662 (design-system 101, client-ui 316, panel 245); Pester 259; PSScriptAnalyzer pulito.

`testato` (2026-12-29, `qa-engineer`). Criteri 1–10 verificati (`ShellContractsSerializationTests`, `PipeFramingTests`, `PipeTests`, `AgentPipeClientTests`, `WebBridgeTests`, `FrontendQueueTests`); nessuna API nativa nuova, nessuna chiave o risorsa nuova. Collaudo: sezione 066 della guida (corretto il passo 3: Select+Start è M8).

`implementato` (2026-12-29, `windows-agent-engineer`). Risposte dell'utente: Q107 = A (si toglie il getSnapshot della shell al ricollegamento).

Note di implementazione:
- Criterio 1: `AgentLinkChanged` e `ShellMessageTypes.AgentLinkChanged` in `src/Underdome.Contracts/Shell/ShellMessages.cs`; aggiunto a `ShellOnlyTypes` in `ShellMessageRouting.cs`. Fixture `tests/fixtures/shell-protocol/agentLinkChanged.json` scritta a mano con lo stesso contenuto che produrrebbe `UNDERDOME_UPDATE_FIXTURES=1` (senza rigenerare le altre fixture); il campione in `ShellContractsSerializationTests` la verifica.
- Criterio 2: nessuna modifica al codice di filtro; test in `PipeFramingTests` (fra i rifiutati e in `AllFixtures`), `PipeTests` dell'agente (`NotInbound`), `WebBridgeTests.AgentLinkChanged_FromFrontendOrAgent_Discarded`.
- Criterio 3: `AgentPipeClient` invariato; test `Connection_TrueBeforeFirstMessage_SingleFalseAfterLast`, `PipeMissing_NoConnectionChanged` (circa 6,5 s, tre tentativi da 2 s), `UnverifiedServer_NoConnectionChanged`, `HandshakeTimeout_NoConnectionChanged` (circa 5 s); il `shellHello` rifiutato era già coperto da `HelloRejected_NotConnected` (`changes` vuoto).
- Criteri 4, 5, 7: `WebBridge.OnAgentLinkChanged`, `WebBridge.OnPageReady` (sostituisce `SendShellInfo`); tolto `OnAgentConnectedAsync`. In `MainWindow` il gestore di `ConnectionChanged` chiama `OnAgentLinkChanged` in modo sincrono e poi `BeginInvoke(OnAgentConnectionChanged)`, che fa solo `_foreground.Reset()`. Test in `WebBridgeTests`.
- Criterio 6: `src/Underdome.Shell/Bridge/FrontendQueue.cs` (nuovo), usato da `MainWindow` (capacità 256); test in `FrontendQueueTests`.
- Criterio 8: nessuna API nativa, nessun testo in `Resources.resx`, nessuna chiave in `appsettings*.json`.
- Criterio 9: `docs/04-progettazione-tecnica.md` §5 (riga della tabella e paragrafo "Shell ↔ frontend"), `docs/guides/pilot-m5-client-ui.md` sezione "Piano 066". La nota "Limite noto" della sezione del piano 060 nella guida resta: la toglie il 067, che cambia il comportamento visibile.
- Criterio 10: build Debug e Release senza warning per Shell, Agent e i loro test; Server.Tests in Debug. Il test web `fixtures.test.ts` resta rosso per `agentLinkChanged` fino al 067 (non eseguito qui, `web/` non toccato).

## 11. Domande decise

| # | Domanda | Proposta consigliata | Alternative |
| --- | --- | --- | --- |
| Q107 | **Fotografia chiesta dalla shell alla riconnessione.** Oggi la shell manda un `getSnapshot` "per conto del frontend" quando si ricollega (042), ma il frontend scarta la risposta perché non riconosce il `requestId`. Con il 067 è il frontend a chiedere la fotografia quando riceve `connected: true` (in più l'agente manda `connectivityChanged`, che fa già rileggere la fotografia). | **(A) Toglierla**: la shell non chiede più nulla per conto del frontend e l'agente ha una richiesta in meno a ogni riconnessione. | **(B) Lasciarla com'è** (nessun effetto sul frontend, una richiesta sprecata). |

## 12. Rilavoro dopo revisione M5

2026-12-29, `windows-agent-engineer`. Riserve minori della revisione di sicurezza di M5, approvate dall'utente. Cambiano la regola 2 e 3 di §5.4 e la fonte dello stato in `OnPageReady` di §5.3 (criteri 5 e 6).

- **Coda limitata anche con soli avvisi di collegamento** (`src/Underdome.Shell/Bridge/FrontendQueue.cs`). Degli `agentLinkChanged` ora si tiene solo l'ultimo, come per i tick: il precedente si toglie dalla sua posizione e il nuovo va in fondo. L'ultimo avviso resta quindi dopo tutti i messaggi delle connessioni cadute e prima di quelli della connessione nuova, come chiede §5.3; si perdono solo le transizioni intermedie. Il frontend si riallinea lo stesso, perché a ogni stretta di mano l'agente manda `stateChanged` e `connectivityChanged` (`ShellRequestRouter`), e `connectivityChanged` fa rileggere la fotografia. La regola "oltre la capacità si toglie il più vecchio che non sia un `agentLinkChanged`" resta, e con un solo avviso in coda trova sempre un messaggio da togliere: `Count <= capacità` vale sempre. Test in `FrontendQueueTests`: `LinkMessages_OnlyLastKept_MovedToEnd` (sostituisce `OnlyLinkMessages_NeverDropped_DrainEmptiesQueue`), `ThousandLinkFlaps_BoundedAndOnlyLastStateInOrder` (1000 alternanze, capacità 8, ultimo stato fra i messaggi della vecchia e della nuova connessione), `OverCapacity_DropsOldestNonLinkMessage` riscritto con un solo avviso.
- **Stato di `OnPageReady` da un'unica fonte** (`src/Underdome.Shell/Bridge/WebBridge.cs`). `OnAgentLinkChanged` registra lo stato in un campo sotto un lock e manda l'avviso dentro lo stesso lock; `OnPageReady` legge quel campo e manda l'avviso sotto lo stesso lock, non legge più `IAgentLink.IsConnected`. Dato che `IFrontendPort.Post` mette in coda sul dispatcher senza bloccare, l'ordine dei `Post` segue quello delle registrazioni e l'ultimo `agentLinkChanged` mandato è sempre l'ultimo stato registrato. Valore iniziale: falso (la pipe parte dopo la costruzione del ponte). Test in `WebBridgeTests`: `OnPageReady_ShellInfoThenCurrentLinkState` (ora parte da `OnAgentLinkChanged`), `OnPageReady_UsesLastRegisteredState_EventAfterwardsIsLast` (sequenza della corsa, con `IsConnected` già cambiato ma evento non ancora gestito), `OnPageReady_ConcurrentWithLinkChanges_LastNoticeIsLastState` (50 giri di thread in parallelo); supporto `ConcurrentFrontendPort` in `tests/Underdome.Shell.Tests/Support/Fakes.cs`.
- Nessuna API nuova di Windows, nessuna chiave di configurazione, nessun testo visibile. `MainWindow` invariata.

**Stato finale: `chiuso` (2026-12-29).** M5 chiusa: QA "verificato" (anche sul rilavoro dopo la revisione), revisione di sicurezza approvata. Collaudo sul PC pilota: `docs/guides/pilot-m5-client-ui.md`.
