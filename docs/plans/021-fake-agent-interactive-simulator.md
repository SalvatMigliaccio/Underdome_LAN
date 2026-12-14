# 021 – Simulatore interattivo `tools/Underdome.FakeAgent` per test locale del pannello

## 1. Obiettivo

Estendere `tools/Underdome.FakeAgent` da semplice mittente di heartbeat a un simulatore interattivo fedele del ciclo di vita della postazione, così da poter testare in locale dal vivo tutto il pannello M3 (richieste di accesso, avvio/cambio/chiusura giochi, tempo e conto, chiamate staff, pulizia riuscita/fallita, comandi dal pannello, catalogo) senza bisogno di 11 PC fisici né dell'agente M4.

## 2. Requisiti

- Milestone: **M3 – Pannello MVP** (strumento di verifica locale richiesto esplicitamente per provare dal vivo `PN-01`..`PN-10`, `TR-01`..`TR-07`, `WL-03`, `SC-13`, `D-19`, `D-20`).
- **CV-01..03** (simulazione fedele delle transizioni della macchina a stati e delle richieste di accesso), **AG-02..04** (ricezione comandi, `CommandResult`, invio eventi con sequenza crescente, `ReportAlert`, `ReportInstalled`), **FE-09..11** (scaricamento `/agent/catalog` su `CatalogChanged`), **SC-13** (solo HTTPS, token mai stampato né nei log; caching del token solo su file DPAPI locale di sviluppo se richiesto).

## 3. Lato

**Strumenti di sviluppo** (`tools/Underdome.FakeAgent`, test in `tests/Underdome.Server.Tests` o `tests/Underdome.FakeAgent.Tests` — vedi 5.4).

## 4. Implementatore

**`server-engineer`**. Dipende da **017** e **019** (usa tutti gli eventi, comandi, `/agent/catalog` e `ReportInstalled`). Nessun impatto sul codice di produzione del server.

## 5. Progettazione

### 5.1 Estensione opzioni CLI (`tools/Underdome.FakeAgent/FakeAgentOptions.cs`)

Mantenere la piena compatibilità con le opzioni M2 (`--server`, `--code`, `--mac`, `--trust-dev-certificate`, `--ca`) e aggiungere:
- `--token-file <percorso>`: opzionale (solo per sviluppo). Se il file esiste e `--code` non è passato, legge il token cifrato con DPAPI `CurrentUser` (`ProtectedData.Unprotect`) e salta `/agent/enroll`; se si registra con `--code`, salva il nuovo token cifrato con DPAPI `CurrentUser` nel file. Così al riavvio locale non serve rigenerare il codice di registrazione ogni volta, senza mai scrivere il token in chiaro su disco!
- `--auto-cleanup <true|false>` (default `true`): quando riceve `BeginCleanup` o `RetryCleanup` (o al boot senza sessione), attende 2 secondi, invia `CleanupStarted` e poi `CleanupSucceeded` (tornando `Ready`). Con `--auto-cleanup false` resta in `Cleaning` finché l'utente non digita `clean-ok` o `clean-fail`.
- `--no-interactive`: modalità non interattiva (come M2, utile per processi in background lanciati da script con input non collegato a console).

### 5.2 Stato locale e risposta automatica ai comandi (`tools/Underdome.FakeAgent/SimulatedStation.cs`)

Estrarre la logica di simulazione in una classe testabile `SimulatedStation` (che usa `StationStateMachine` di `Underdome.Domain`, sequenza eventi monotona a partire da `HelloResponse.ServerLastSequence + 1` e stato locale):
- All'avvio dopo `Hello`:
  - Scarica `GET /agent/catalog` e memorizza l'elenco locale dei giochi; invia `ReportInstalled` marcando tutte le voci del catalogo come installate (così il pannello vede subito i conteggi).
  - Se il server ha la postazione in `Off` o `Booting`, invia `AgentStarted` → `BootCompletedNoSession` (oppure riprende `SessionOpen`/`InGame` se `Hello` o stato successivo indica una sessione) e completa la pulizia automatica per arrivare in `Ready` pronta a ricevere comandi!
- Alla ricezione di `ExecuteCommand(CommandEnvelope)`:
  - `GrantAccess` / `OpenSession`: salva `OpenSessionId`, aggiorna stato locale a `SessionOpen`, risponde `CommandResult(Succeeded)`.
  - `DenyAccess`: torna in `Ready`, risponde `CommandResult(Succeeded)` e stampa il motivo (`Rejected`/`Expired`).
  - `EndSession`: aggiorna stato a `Closing`, ferma eventuale gioco simulato, risponde `CommandResult(Succeeded)`.
  - `PauseSession` / `ResumeSession`: aggiorna flag locale pausa, risponde `CommandResult(Succeeded)` e stampa avviso.
  - `BeginCleanup` / `RetryCleanup`: passa a `Cleaning`, risponde `CommandResult(Succeeded)` e, se `autoCleanup == true`, invia `CleanupStarted` → (2 s) → `CleanupSucceeded` (tornando `Ready`).
  - `Lock`: torna `Ready`, risponde `CommandResult(Succeeded)`.
  - `ShowMessage`: stampa il messaggio del gestore in evidenza in console (`[MESSAGGIO DAL GESTORE] ...`), risponde `CommandResult(Succeeded)`.
  - `CloseApp`: azzera gioco in esecuzione, invia `GameStopped`, risponde `CommandResult(Succeeded)`.
  - `EnterMaintenance` / `ExitMaintenance`: aggiorna stato `Maintenance` / `Cleaning`→`Ready`, risponde `CommandResult(Succeeded)`.
  - `Shutdown` / `Restart`: risponde `CommandResult(Succeeded)`, stampa `[SPEGNIMENTO SIMULATO]` e chiude pulitamente la connessione (per `Restart` si riconnette dopo 3 s).
- Alla ricezione di `CatalogChanged(version)`: riscarica `GET /agent/catalog`, stampa il numero di voci ricevute e rimanda `ReportInstalled`.
- Alla ricezione di `ConfigChanged(config)` e `SessionUpdated(session)`: stampa il riepilogo aggiornato in console (tariffa, minimo, stato, tempo, importo).
- `Heartbeat` periodico invia lo stato effettivo corrente (`State`, `ForegroundApp`, `RunningCatalogItemId`) invece del `Ready` fisso di M2!

### 5.3 Comandi interattivi da console (`tools/Underdome.FakeAgent/ConsoleCommandLoop.cs`)

Quando la console è interattiva (non `--no-interactive`), mostra un prompt `PC <N> [<Stato>]>` e accetta comandi brevi:

| Comando | Effetto simulato verso il server |
| --- | --- |
| `help` | Stampa elenco comandi disponibili |
| `status` | Mostra stato locale, sessione aperta, gioco corrente, tariffa, voci catalogo |
| `req` | Invia evento `AccessRequested` (fa apparire la richiesta con suono sul pannello, `PN-02`) |
| `cancel` | Invia evento `AccessCancelled` |
| `game [nome o indice]` | Avvia una voce `Kind=Game` del catalogo (o `"Fortnite"` di default se il catalogo è vuoto): invia `FirstGameStarted` se è il primo gioco della sessione (fa partire il tempo, `TR-03`), altrimenti `GameStarted`, e aggiorna `Heartbeat` |
| `stop` | Invia `GameStopped` e azzera `ForegroundApp` |
| `end` | Invia `CloseRequested` (chiusura sessione lato cliente) |
| `staff [nota]` | Invia `ReportAlert(StaffCall)` (`PN-05`) |
| `clean-ok` | Invia `CleanupSucceeded` (porta in `Ready`) |
| `clean-fail [codice]` | Invia `CleanupFailed` (porta in `Blocked` con avviso, `SC-10`) |
| `gap <minuti>` | Invia `GapDetected` retroattivo di `<minuti>` sulla sessione aperta (per testare `TR-06` dal vivo!) |
| `catalog` | Forza download `GET /agent/catalog` e stampa le voci |
| `quit` / `Ctrl+C` | Disconnette pulitamente e termina |

### 5.4 File da creare / modificare

- Creare in `tools/Underdome.FakeAgent/`: `SimulatedStation.cs`, `ConsoleCommandLoop.cs`, `DevTokenStore.cs`.
- Modificare: `tools/Underdome.FakeAgent/FakeAgentOptions.cs`, `tools/Underdome.FakeAgent/Program.cs`.
- Test: aggiungere test unitari/integrazione in `tests/Underdome.Server.Tests/Tools/FakeAgentSimulatorTests.cs` (o referenziando la logica condivisa tramite progetto di test) verificando parsing opzioni, sequenza comandi e flusso end-to-end contro `WebApplicationFactory`.

## 6. Criteri di accettazione

1. `FakeAgent` si avvia sia con `--code` sia con `--token-file` (cifrato DPAPI `CurrentUser`, mai token in chiaro su disco né in console/log). [SC-13]
2. I comandi interattivi (`req`, `cancel`, `game`, `stop`, `end`, `staff`, `clean-ok`, `clean-fail`, `gap`, `catalog`) inviano eventi validi con sequenza monotona e vengono accettati dal server senza errori. [CV-01, TR-03, TR-04, TR-06, PN-02, PN-05]
3. `FakeAgent` reagisce automaticamente ai comandi del server (`GrantAccess`, `OpenSession`, `EndSession`, `PauseSession`, `ResumeSession`, `BeginCleanup`, `Lock`, `ShowMessage`, `CloseApp`, `Shutdown`, `EnterMaintenance`, `RetryCleanup`) rispondendo `CommandResult(Succeeded)` e aggiornando l'heartbeat con stato e gioco in corso. [AG-03, AG-04, PN-01, PN-03]
4. Su `CatalogChanged`, `FakeAgent` scarica `GET /agent/catalog` e invia `ReportInstalled`. [FE-09, FE-10]
5. La modalità `--no-interactive` mantiene il comportamento non bloccante per esecuzione in background. [NF-09]

## 7. Casi di test

| Criterio | Tipo | Input | Atteso |
| --- | --- | --- | --- |
| 1 | xUnit `FakeAgentOptionsTests` + `DevTokenStoreTests` | Parse opzioni valide/invalide; salvataggio e rilettura token con DPAPI | Opzioni validate correttamente; file su disco non contiene il token in chiaro. Trait `SC-13` |
| 2 | xUnit `FakeAgentEndToEndTests` | `SimulatedStation` connesso a server in-memory: `req` → pannello accetta → `game` → `gap 10` → `staff` → `end` → pannello settle → auto-cleanup | Tutti gli eventi accettati (`EventAck.Rejected` vuoto), postazione arriva a `Ready`, avvisi e conto creati correttamente. Trait `PN-02`, `TR-03`, `TR-06`, `D-19` |
| 3 | xUnit `FakeAgentEndToEndTests` | Comandi `ShowMessage`, `PauseSession`, `ResumeSession`, `Lock`, `EnterMaintenance`, `Shutdown` | Tutti completati `CommandStatus.Succeeded`, heartbeat coerente. Trait `AG-03`, `PN-03` |
| 4 | xUnit `FakeAgentEndToEndTests` | Creazione voce catalogo dal pannello mentre `FakeAgent` è online | `FakeAgent` riceve `CatalogChanged`, scarica `/agent/catalog` e aggiorna `StationInstalledItems`. Trait `FE-09`, `FE-10` |
| 5 | xUnit | Avvio `FakeAgent` con `--no-interactive` e cancellazione token | Termina pulitamente con exit code `0` senza bloccarsi su stdin. |

Casi obbligatori di `billing-rules`: non applicabili (usa il calcolo del server).

## 8. Vincoli e rischi

- **Solo strumento di sviluppo**: `tools/Underdome.FakeAgent` non si installa sulle postazioni di produzione (dove in M4 gira `Underdome.Agent`).
- **Sicurezza token locale**: anche in sviluppo il token non va mai salvato in chiaro né stampato in console; usare DPAPI `CurrentUser` in `%LOCALAPPDATA%\Underdome\FakeAgent.Dev\`.
- **Nessuna dipendenza da Windows API di gioco**: nessun hook/iniezione.

## 9. Fuori ambito

- Agente reale di Windows (`Underdome.Agent`, M4).
- Script PowerShell di orchestrazione locale `scripts/dev.ps1` (piano `028`).

## 10. Stato

`testato` (2026-12-12, qa-engineer: esito verificato). L'utente ha approvato in blocco tutte le proposte delle domande aperte (Q36–Q53) e confermato l'allineamento dei mockup.

### Verifica qa-engineer (2026-12-12)

| Criterio | Test | Esito |
| --- | --- | --- |
| 1 – avvio con `--code` e con `--token-file` DPAPI, token mai in chiaro | `FakeAgentSimulatorTests.FakeAgentOptions_NewCliOptions_*`, `DevTokenStore_SaveAndLoad_*`; `QaFakeAgentSimulatorTests.FakeAgentOptions_Retrocompatibility*`, `DevTokenStore_AtomicOverwrite*`; `QaFakeAgentProcessTests.FakeAgentExe_CodeThenTokenFileNoInteractive_*` (eseguibile vero contro Kestrel HTTPS con `--ca`: prima `--code` + `--token-file`, poi solo `--token-file`; token assente da file, stdout/stderr e log del server) | passato |
| 2 – comandi interattivi, eventi validi con sequenza monotona | `FakeAgentSimulatorTests.SimulatedStation_EndToEndSessionFlow_*`; `QaFakeAgentSimulatorTests.ConsoleCommandLoop_TypedCommands_*` (comandi digitati: 8 eventi, sequenza +1 senza buchi, nessun rifiuto, avvisi CleanupFailed/SessionGap/StaffCall), `SimulatedStation_ReconnectResumesMonotonicSequence*`, `SimulatedStation_GameSwitching*`, `SimulatedStation_CommandsWithoutOpenSession*` | passato |
| 3 – risposta automatica ai comandi con `CommandResult(Succeeded)` e heartbeat coerente | `FakeAgentSimulatorTests.SimulatedStation_ServerCommandsAndManualCleanup_*`; `QaFakeAgentSimulatorTests.SimulatedStation_ServerCommands_ReplySucceededAndHeartbeat*` (presenza sul server: Ready → AccessRequested → SessionOpen → InGame con gioco e id catalogo → CloseApp → Closing → Ready; tutti i comandi Succeeded), `SimulatedStation_DenyAccessAndRestart*` | passato |
| 4 – `CatalogChanged` → `GET /agent/catalog` + `ReportInstalled` | `FakeAgentSimulatorTests.SimulatedStation_CatalogChanged_*` | passato |
| 5 – `--no-interactive` non bloccante | `FakeAgentSimulatorTests.SimulatedStation_NonInteractiveAndConsoleLoop_*`; `QaFakeAgentProcessTests.FakeAgentExe_CodeThenTokenFile*` (exit 0 su Shutdown, stdin aperto mai letto), `FakeAgentExe_MissingTokenFileOrInvalidArgs_*` (exit 1 / 64 senza attendere stdin) | passato |

Note non bloccanti: i test stanno in `tests/Underdome.Server.Tests/Agents/` invece che in `Tools/` (par. 5.4); con `--code` e server irraggiungibile `Program.cs:49` lascia propagare `HttpRequestException` (uscita con eccezione invece di un messaggio e codice 1), fuori dai criteri.

**Stato finale: `chiuso` (2026-12-14).** Approvato da `security-reviewer` nella revisione finale M2/M3 (2026-12-14).

## Domande decise

Domande trasversali (`Q36`–`Q42`) nel piano `016`. La domanda `Q52` (modalità interattiva + token cache locale di sviluppo) è condivisa con il piano `028`:

| # | Domanda | Proposta consigliata |
| --- | --- | --- |
| Q52 | **Flusso di test locale con `FakeAgent` e `scripts/dev.ps1`.** Come rendere immediato il test live del pannello sul PC di sviluppo? | `FakeAgent` interattivo con comandi brevi (`req`, `game`, `end`, `staff`, `clean-fail`, `gap`, ecc.), auto-cleanup predefinito e `--token-file` cifrato DPAPI `CurrentUser` in `%LOCALAPPDATA%\Underdome\FakeAgent.Dev\`; orchestrato da `./scripts/dev.ps1 -Only PanelTest -FakeAgents 1,2,7` (piano `028`). |
