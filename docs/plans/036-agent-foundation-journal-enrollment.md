# 036 – Agente: configurazione, journal locale, registrazione della postazione e token protetto

## 1. Obiettivo

Dare all'agente le fondamenta su cui poggiano tutti gli altri piani M4: configurazione validata all'avvio, cartelle dati con ACL ristretta, **journal locale SQLite** (stato, coda eventi numerati, comandi eseguiti, sessione locale), token della postazione protetto con DPAPI e il comando `enroll` per registrare la postazione sul server.

## 2. Requisiti

- Milestone: **M4**, casella 1 (servizio agente), parte di base.
- **AG-01** (l'host parte come servizio di Windows, codici di uscita per la riavviabilità), **AG-02** e **TR-04** (journal persistente: eventi numerati, coda offline, nessun contatore in memoria), **NF-04** (un crash non perde eventi), **SC-13** (token per postazione, CA fissata), **SC-01** (dati leggibili solo da SYSTEM e amministratori), **NF-09** (percorsi, server, impronta da configurazione), **WL-01** (MAC inviato alla registrazione), **CLAUDE.md** regola 5 (segreti mai nei log né nel repository).
- Progettazione: `docs/04-progettazione-tecnica.md` §3 "Riconciliazione" (journal) e §4 "Registrazione" e "Verifica dell'agente".

## 3. Lato

**Postazione**: `src/Underdome.Agent`, `tests/Underdome.Agent.Tests`.

## 4. Implementatore

**`windows-agent-engineer`**. Dipende da **034**. Primo piano dell'agente: 037–045 ne dipendono.

## 5. Progettazione

### 5.1 Avvio e modalità

`Program.cs`:
- `Host.CreateApplicationBuilder(args)` + `AddWindowsService` (nome da `Agent:ServiceName`, già esistente).
- Fonti di configurazione, in ordine: `appsettings.json`, `appsettings.{Environment}.json`, `<Agent:DataDirectory>\agent.settings.json` (facoltativo, scritto da `enroll`), riga di comando. Nessuna variabile d'ambiente con segreti.
- Sottocomandi (primo argomento): nessuno = esecuzione normale (servizio o console); `enroll` (5.5); `status` (stampa numero postazione, URL del server, impronta della CA, sequenze del journal; **mai** il token).
- Codici di uscita (come D-30 sul server): `0` ok, `1` errore operativo (server irraggiungibile, codice rifiutato), `2` uso errato o privilegi insufficienti, `3` configurazione o dati non validi (EventId dedicato, nessuna eccezione usata come scorciatoia).

`Configuration/AgentOptions.cs` (+ `AgentOptionsValidator`, `ValidateOnStart`, errore → codice 3):

| Chiave | Predefinito in `appsettings.json` | Note |
| --- | --- | --- |
| `Agent:DataDirectory` | `%ProgramData%\Underdome\Agent` | espanso con `Environment.ExpandEnvironmentVariables` |
| `Agent:CacheDirectory` | `%ProgramData%\Underdome\Cache` | catalogo e immagini (039) |
| `Agent:SessionMode` | `Wts` | `CurrentUser` ammesso **solo** con ambiente `Development` (Q70), altrimenti codice 3 |
| `Agent:ClientUserName` | `""` | obbligatorio in `Wts` (es. `Cliente`); usato da 040–041 |
| `Agent:Journal:LastAliveIntervalSeconds` | `30` | §3 |
| `Agent:Journal:ExecutedCommandsRetention` | `500` | ultimi comandi ricordati per l'idempotenza |
| `Agent:Server:Url`, `Agent:Server:CaCertificateFile`, `Agent:Server:CaSha256` | assenti | scritti da `enroll` in `agent.settings.json` |
| `Agent:Tls:TrustDevelopmentCertificate` | `false` | `true` ammesso solo in `Development` e con host di loopback |
| `Agent:MacAddressOverride` | `""` | facoltativo, per PC con più schede di rete |

`appsettings.Development.json` (versionato, solo valori di sviluppo): `SessionMode = CurrentUser`, `DataDirectory = %LOCALAPPDATA%\Underdome\Agent.Dev`, `CacheDirectory = %LOCALAPPDATA%\Underdome\Cache.Dev`. Nessun indirizzo, porta o impronta nei file versionati (NF-09); `appsettings.Local.json.example` documenta le chiavi.

### 5.2 Cartelle e ACL (`Storage/DataDirectories.cs`)

- In `Wts`: crea `DataDirectory` con ACL esplicita **senza ereditarietà**: `SYSTEM` controllo completo, `Administrators` controllo completo, nessun altro. A ogni avvio verifica l'ACL: se `Users`, `Authenticated Users`, `Everyone` o `INTERACTIVE` hanno qualunque accesso → codice 3 (stesso principio di D-31). `CacheDirectory`: solo creazione qui (l'ACL con il SID del cliente in sola lettura la imposta il piano 039).
- In `CurrentUser` (sviluppo): cartelle sotto `%LOCALAPPDATA%`, nessun controllo ACL.
- API .NET standard (`DirectorySecurity`, `FileSystemAclExtensions`), nessun P/Invoke.

### 5.3 Journal (`Storage/AgentJournal.cs`, `IAgentJournal`)

File `<DataDirectory>\agent.db`, `Microsoft.Data.Sqlite` **senza** EF Core (il test di architettura vieta EF nell'agente; più leggero per NF-03). `PRAGMA journal_mode=WAL`, `synchronous=FULL`, `foreign_keys=ON`. Schema versionato con tabella `Meta('SchemaVersion')` e script in ordine nel codice (`Storage/JournalSchema.cs`).

Schema v1:

| Tabella | Colonne | Uso |
| --- | --- | --- |
| `Meta` | `Key` PK, `Value` | `SchemaVersion`, `StationId`, `StationNumber`, `NextSequence`, `LastAckedSequence`, `LastExecutedCommandId`, `CatalogVersion`, `ClockOffsetTicks`, `LastAliveAt`, `CleanShutdown` (`0`/`1`), `BootedAt` |
| `Credentials` | `Id` PK (=1), `TokenProtected` BLOB, `IssuedAt` | token DPAPI (5.4) |
| `LocalState` | `Id` PK (=1), `State` INT, `OpenSessionId`, `SessionOpenedAt`, `TimeStartedAt`, `IsPaused`, `CleanupPending`, `MaintenanceRequested`, `AccessRequestStatus`, `UpdatedAt` | stato corrente e sessione |
| `Outbox` | `Sequence` INTEGER PK, `EventId` TEXT UNIQUE, `Type` INT, `OccurredAt` TEXT, `PayloadJson` TEXT, `CreatedAt` | eventi non confermati (TR-04) |
| `ExecutedCommands` | `CommandId` PK, `Type` INT, `Outcome` INT, `ErrorCode`, `ExecutedAt` | idempotenza (§4) |
| `LocalSessionEvents` | `EventId` PK, `SessionId`, `Type` INT, `OccurredAt` | stima offline (041) |

Operazioni (tutte `async`, una transazione ciascuna):
- `AppendEventAsync(type, payload, occurredAt)` → assegna `Sequence = NextSequence`, incrementa `NextSequence`, inserisce in `Outbox` (e in `LocalSessionEvents` se è un evento di sessione) **nella stessa transazione**; restituisce l'`AgentEvent`.
- `GetPendingEventsAsync(afterSequence, max)`; `AcknowledgeAsync(lastSequence)` → cancella `Outbox` fino a `lastSequence`, aggiorna `LastAckedSequence` (mai all'indietro).
- `TryGetCommandOutcomeAsync(commandId)`, `RecordCommandOutcomeAsync(...)` con potatura oltre `ExecutedCommandsRetention`.
- `GetStateAsync()` / `SaveStateAsync(LocalStationState)`; `TouchAliveAsync(now)`; `MarkCleanShutdownAsync()` / `ClearCleanShutdownAsync()`.
- `ResetForEnrollmentAsync(stationId, stationNumber)` → svuota `Outbox`, `ExecutedCommands`, `LocalSessionEvents`; `NextSequence = 1`, `LastAckedSequence = 0`, `LocalState` = `Off` (il server azzera `LastAgentSequence` alla registrazione, piano 010).
- Nessun contatore di tempo: solo orari di eventi (TR-04).

### 5.4 Token (`Security/TokenStore.cs`, `ISecretProtector`)

- `Wts`: `ProtectedData.Protect(..., DataProtectionScope.LocalMachine)` con entropia fissa `"Underdome.Agent.Token.v1"` (non segreta); il file del journal è già leggibile solo da SYSTEM/Administrators (5.2).
- `CurrentUser`: `DataProtectionScope.CurrentUser`.
- Il token esiste in chiaro solo in memoria, in un `string` passato all'intestazione `Authorization`; mai in log, eccezioni, `ToString()` o output di `status`.

### 5.5 Comando `enroll` (`Enrollment/EnrollCommand.cs`, Q71)

```
Underdome.Agent.exe enroll --server https://<tablet>:5443 --ca-file <root.cer> --ca-sha256 <hex> [--code XXXX-XXXX]
```
- In `Wts` richiede un processo **elevato** (`WindowsPrincipal.IsInRole(Administrators)`), altrimenti codice 2 con messaggio.
- Verifica che lo SHA-256 di `root.cer` sia uguale a `--ca-sha256` (quello mostrato in `root.cer.sha256.txt` sul tablet), altrimenti codice 3 senza contattare il server.
- Se `--code` manca, lo chiede da console senza eco (consigliato: non resta nella cronologia dei comandi).
- `POST /agent/enroll` (`EnrollRequest(Code, MacAddress, AgentVersion)`) con la validazione TLS di 5.6. `401` → "codice non valido o scaduto" (codice 1); `429` → "troppi tentativi, riprova tra un minuto" (codice 1).
- MAC: quello della scheda usata per raggiungere il server (scheda con l'indirizzo IPv4 locale scelto dal sistema verso l'host del server, tramite `NetworkInterface` e `Socket.Connect` UDP senza invio), oppure `Agent:MacAddressOverride`.
- Riuscita: copia `root.cer` in `<DataDirectory>\server-ca.cer`, scrive `agent.settings.json` (`Url`, `CaCertificateFile`, `CaSha256`, numero e id postazione) in modo atomico (`.tmp` + rinomina), salva il token protetto, `ResetForEnrollmentAsync`. Stampa "Postazione N registrata". Mai il token né il codice.

### 5.6 Validazione TLS (`Tls/ServerCertificateValidator.cs`)

Riprende la logica di `tools/Underdome.FakeAgent/CertificateTrust.cs` (copia adattata, non riferimento al tool), come in §4 "Verifica dell'agente": `X509ChainTrustMode.CustomRootTrust` con la sola CA di `CaCertificateFile`, controllo che la radice costruita sia **quella** CA, `serverAuth`, nessun download, nessuna revoca online, errore di nome → rifiuto. All'avvio verifica che lo SHA-256 del file CA coincida con `CaSha256` (altrimenti codice 3). `TrustDevelopmentCertificate` solo in `Development` e solo per `localhost`/`127.0.0.1`/`::1`. Usato da `enroll` qui e dalla connessione SignalR nel piano 037.

### 5.7 Interop e test di architettura

- Cartella unica `Interop/` per qualunque P/Invoke futuro (`LibraryImport`), un file per DLL. In questo piano **nessun** P/Invoke.
- `tests/Underdome.Agent.Tests/ArchitectureTests.cs`: sostituire il segnaposto `AgentAssembly_DeclaresNoNativeImports` con `AgentAssembly_NativeImports_AreInAllowlist`, che confronta ogni import (DLL + punto d'ingresso, letti con riflessione da `DllImportAttribute`/`LibraryImport` e dai metodi `PinvokeImpl`) con l'elenco chiuso `tests/Underdome.Agent.Tests/NativeApiAllowlist.cs` (vuoto in questo piano; i piani 040–045 aggiungono voci **esplicitamente elencate** nel proprio paragrafo; il 047 lo chiude). Aggiungere anche `AgentAssembly_NativeImports_AreOnlyInInteropNamespace`.

### 5.8 Pacchetti

Aggiungere `Microsoft.Data.Sqlite` (versione 10.0.x allineata, in `Directory.Packages.props`, motivo: journal §3). Riferire `System.Security.Cryptography.ProtectedData` (già centralizzato). Aggiornare i lock file.

## 6. Criteri di accettazione

1. L'agente parte da console (`dotnet run`) in `Development` con `SessionMode = CurrentUser` e si chiude con Ctrl+C; con `SessionMode = CurrentUser` fuori da `Development` esce con codice 3 ed EventId dedicato. [NF-09, SC-01]
2. Configurazione mancante o non valida (URL non HTTPS, impronta CA diversa dal file, cartella dati con ACL larga in `Wts`) → codice 3, mai avvio parziale. [SC-13, SC-01, NF-09]
3. Il journal assegna sequenze crescenti persistenti: dopo chiusura e riapertura la numerazione continua; `Acknowledge` non torna mai indietro; un evento accodato e uno di sessione sono scritti nella stessa transazione. [TR-04, NF-04]
4. Un comando registrato restituisce lo stesso esito alla seconda richiesta; oltre il limite i più vecchi vengono potati. [AG-03]
5. Il token salvato non compare in chiaro nel file `agent.db`, nei log, nell'output di `status` né in quello di `enroll`. [SC-13]
6. `enroll` rifiuta: processo non elevato (`Wts`), CA con impronta diversa, codice rifiutato (`401`), troppi tentativi (`429`), con i codici di uscita di 5.1; in caso di riuscita scrive `agent.settings.json` e azzera le sequenze. [SC-13, WL-01]
7. La validazione TLS accetta solo un certificato firmato dalla CA fissata e con nome corrispondente. [SC-13]
8. Il test di architettura con elenco chiuso degli import nativi sostituisce il segnaposto ed è verde. [AG-12]
9. Nessun indirizzo, porta, impronta o token nei file versionati. [NF-09]

## 7. Casi di test

### Automatici (PC di sviluppo)

| Criterio | Tipo | Input | Atteso |
| --- | --- | --- | --- |
| 1 | xUnit `AgentOptionsTests` | `SessionMode = CurrentUser` con ambiente `Production` | validazione fallita, codice 3. Trait `NF-09` |
| 1 | Manuale (qa) | `dotnet run --project src/Underdome.Agent` con `DOTNET_ENVIRONMENT=Development`, poi Ctrl+C | avvio, chiusura con codice 0; nessun servizio creato (`Get-Service Underdome*` vuoto) |
| 2 | xUnit `[Theory]` | URL `http://…`; `CaSha256` diverso; cartella con ACL `Users:Read` (cartella temporanea creata dal test) in modalità `Wts` simulata tramite `IAclInspector` | codice 3 per ciascuno. Trait `SC-13`, `SC-01` |
| 3 | xUnit `AgentJournalTests` | 3 `AppendEventAsync`, chiusura, riapertura, altri 2 | sequenze 1..5; `Acknowledge(4)` poi `Acknowledge(2)` → `LastAcked` 4, `Outbox` = {5}. Trait `TR-04` |
| 3 | xUnit | eccezione simulata a metà transazione (`IJournalFaultInjector` di test) | né `Outbox` né `LocalSessionEvents` hanno la riga; `NextSequence` invariato. Trait `NF-04` |
| 4 | xUnit | `RecordCommandOutcome` ×501 con retention 500; `TryGet` del primo e dell'ultimo | primo assente, ultimo presente con lo stesso esito. Trait `AG-03` |
| 5 | xUnit `TokenStoreTests` + `FakeLogger` | token noto salvato; lettura dei byte di `agent.db`; log di `enroll` e `status` | i byte non contengono il token (UTF-8 e Base64); nessun log lo contiene. Trait `SC-13` |
| 6 | xUnit `EnrollCommandTests` con `HttpMessageHandler` finto | elevazione negata (`IElevationCheck`); CA con impronta diversa; `401`; `429`; `200` | codici 2, 3, 1, 1, 0; nel caso `200` file `agent.settings.json` scritto, `NextSequence = 1`, nessun token/codice in output. Trait `SC-13`, `WL-01` |
| 7 | xUnit `ServerCertificateValidatorTests` | catena valida della CA fissata; stessa foglia firmata da un'altra CA; nome sbagliato; certificato di sviluppo con host remoto | vero, falso, falso, falso. Trait `SC-13` |
| 8 | xUnit | `ArchitectureTests` | verdi. Trait `AG-12` |
| 9 | Ispezione (qa) | `Grep "5443\|https://\|[0-9a-f]{64}" src/Underdome.Agent/*.json` | nessuna occorrenza |

### Collaudo sul PC pilota (con l'utente, dopo il piano 046)

1. Da prompt elevato: `Underdome.Agent.exe enroll --server … --ca-file root.cer --ca-sha256 …` con un codice generato dal pannello: "Postazione N registrata"; il pannello mostra il MAC giusto.
2. `icacls %ProgramData%\Underdome\Agent`: solo `SYSTEM` e `Administrators`.
3. Ripetere `enroll` con un codice scaduto: messaggio "codice non valido o scaduto", codice 1.

## 8. Vincoli e rischi

- **PC di sviluppo**: niente installazione del servizio né esecuzione come SYSTEM (CLAUDE.md regola 6, piano 002). Tutto in `CurrentUser`.
- **DPAPI LocalMachine**: chiunque sia amministratore sulla postazione può decifrare il token; accettato (il cliente non è amministratore, SC-01). L'ACL della cartella è la protezione principale.
- **SQLite nativo**: `Microsoft.Data.Sqlite` carica `e_sqlite3.dll`; non è un P/Invoke dell'agente ma una libreria nativa in più nella cartella del programma. Da includere nell'elenco dei file consentiti di AppLocker (M6).
- **Segreti**: il codice di registrazione è monouso e vale 10 minuti, ma non va comunque nei log.
- Anticheat: nessun impatto (nessuna API sui processi).
- Revisione `security-reviewer`: sì (credenziali, ACL, TLS).

## 9. Fuori ambito

- Connessione all'hub e riconnessione (037), comandi (038), catalogo (039), sessione del cliente e shell (040–042).
- Installazione del servizio (046), installer e aggiornamento automatico (Fase 2, NF-07, NF-08).

## 10. Domande decise

| # | Domanda | Proposta consigliata | Alternative |
| --- | --- | --- | --- |
| Q70 | **Come si prova l'agente sul PC di sviluppo**, visto che non si installa come servizio e quindi non gira come SYSTEM (le API per avviare programmi nella sessione di un altro utente richiedono SYSTEM)? | Modalità `CurrentUser` ammessa **solo** con ambiente `Development`: l'agente gira da console con il tuo utente, avvia shell e programmi nella tua sessione, usa una cartella dati sotto `%LOCALAPPDATA%` e DPAPI dell'utente. La modalità vera (`Wts`, servizio SYSTEM) si prova solo sul PC pilota. | (B) Eseguire l'agente come SYSTEM anche sul PC di sviluppo con uno strumento esterno (es. PsExec): richiede strumenti non installati e tocca il sistema; sconsigliato. (C) Provare l'agente solo sul PC pilota: niente prove rapide in sviluppo. |
| Q71 | **Come si registra la postazione con l'agente vero.** | Comando `Underdome.Agent.exe enroll` da prompt elevato sul PC pilota, con indirizzo del server, file `root.cer` e impronta letta dal tablet; il codice monouso si digita quando richiesto (senza eco, non resta nella cronologia). L'installer della Fase 2 riuserà lo stesso comando. | (B) Codice solo come argomento `--code` (resta nella cronologia di PowerShell per 10 minuti di validità). (C) Rimandare la registrazione all'installer della Fase 2 (in M4 non si potrebbe collaudare sul pilota). |

## 11. Stato

`approvato` (2026-12-15). L'utente ha approvato in blocco tutte le proposte consigliate delle domande aperte Q61–Q77.

`implementato` (2026-12-15, `windows-agent-engineer`). `dotnet build Underdome.sln -c Debug`: 0 avvisi, 0 errori; `dotnet test Underdome.sln`: Domain 731, Agent 35 (prima 2), Server 1130, tutti verdi.

Note e scostamenti:
- **Postazione non registrata** (nessun `Agent:Server:Url`): in esecuzione normale l'agente parte lo stesso con l'avviso `AgentNotEnrolled` (EventId 1008) e senza collegamento, invece di uscire con codice 3; serve al collaudo manuale del criterio 1 (`dotnet run` in `Development` prima di `enroll`) e a non far ripartire in ciclo il servizio appena installato. Configurazione del server **a metà** (CA senza URL, URL non HTTPS o con percorso, impronta assente o diversa dal file) resta codice 3.
- **Certificato di sviluppo in `enroll`**: in `Development`, con `--Agent:Tls:TrustDevelopmentCertificate=true` e server su loopback, `--ca-file`/`--ca-sha256` si possono omettere (il server di sviluppo usa il certificato di `dotnet dev-certs`, piano 028); in ogni altro caso sono obbligatori (codice 2).
- Sottocomandi: le opzioni di `enroll` (`--server`, `--ca-file`, `--ca-sha256`, `--code`) non arrivano mai alla configurazione dell'host; le impostazioni per l'host si passano come `--Agent:Chiave=valore`. Configurazione: le variabili d'ambiente generiche sono tolte dalle fonti (restano solo le `DOTNET_` dell'host).
- EventId dedicati: 1001 configurazione non valida, 1002 `SessionMode = CurrentUser` fuori da `Development`, 1003 ACL larga, 1004 impronta CA diversa, 1005 journal non valido, 1010 CA non leggibile.
- ACL in `Wts`: oltre alla cartella si controllano anche `agent.db`, `agent.settings.json` e `server-ca.cer` se esistono. Il validatore TLS verifica anche il nome (`MatchesHostname`) oltre a `SslPolicyErrors` (difesa in profondità).
- Journal: `AcknowledgeAsync` oltre la numerazione locale sposta anche `NextSequence` dopo l'ultima confermata (il server non deve mai rivedere una sequenza già usata). `ResetForEnrollmentAsync` riceve anche il token protetto, così token e azzeramento stanno nella stessa transazione.
- Pacchetto aggiunto: `Microsoft.Data.Sqlite` 10.0.16 (`Directory.Packages.props`); lock file aggiornati.

File toccati:
- Creati: `src/Underdome.Agent/Configuration/{AgentOptions,AgentOptionsValidator,MacAddressFormat}.cs`, `Hosting/{AgentExitCodes,AgentLog,AgentHostRunner,AgentHostBuilder,AgentCommandLine,AgentStartupChecks}.cs`, `Storage/{AclInspector,DataDirectories,AgentJournal,IAgentJournal,JournalSchema,LocalStationState,AgentJson}.cs`, `Security/TokenStore.cs`, `Enrollment/{EnrollCommand,EnrollmentSupport,StatusCommand}.cs`, `Tls/{ServerCertificateValidator,ServerTrust}.cs`, `Interop/README.md`, `appsettings.Development.json`; test: `tests/Underdome.Agent.Tests/NativeApiAllowlist.cs`, `Support/AgentTestSupport.cs`, `Configuration/AgentOptionsTests.cs`, `Storage/AgentJournalTests.cs`, `Enrollment/EnrollCommandTests.cs`, `Tls/ServerCertificateValidatorTests.cs`.
- Modificati: `src/Underdome.Agent/Program.cs`, `Underdome.Agent.csproj`, `appsettings.json`, `appsettings.Local.json.example`, `packages.lock.json`; `Directory.Packages.props`; `tests/Underdome.Agent.Tests/ArchitectureTests.cs` (segnaposto sostituito da `AgentAssembly_NativeImports_AreInAllowlist` e `AgentAssembly_NativeImports_AreOnlyInInteropNamespace`), `Underdome.Agent.Tests.csproj`, `packages.lock.json`.

`testato` (2026-12-18, `qa-engineer`). Verifica indipendente dal piano: criteri 1–2 `AgentOptionsTests` (`CurrentUser` fuori da `Development` → 3 con EventId dedicato; URL non HTTPS, impronta CA, ACL larga in `Wts` → 3); 3–4 `AgentJournalTests`; 5 `EnrollCommandTests.Enroll_Success_…`/`Status_AfterEnroll_…` (nessun token in chiaro o in Base64 nei file, nei log, in `status`); 6 `EnrollCommandTests` (2, 3, 1, 1, 0); 7 `ServerCertificateValidatorTests`; 8 `ArchitectureTests`; 9 ispezione `src/Underdome.Agent/*.json`: nessun indirizzo, porta o impronta. Il caso `TokenStoreTests` del piano è coperto dentro `EnrollCommandTests`.

- Scostamento da far confermare all'utente (non è un difetto di sicurezza): senza `Agent:Server:Url` l'agente parte con l'avviso 1008 e senza collegamento invece di uscire con codice 3; una configurazione del server a metà resta codice 3. Criterio 1 manuale (`dotnet run` + Ctrl+C) non eseguito da qa: è coperto dal passo `dev.ps1 -Only Station` del pilota/sviluppo.
- Suite: `./scripts/ci.ps1` verde (build Release 0 avvisi; xUnit 2 450 passati, 0 falliti, 1 saltato [`PublishedStation_HasOnlyAllowedNativeBinaries_AndNoDrivers`, senza `artifacts/station`]: Domain 740, Agent 303, Agent.IntegrationTests 19, Shell 126, Server 1 262; Vitest 400 [design-system 90, client-ui 65, panel 245]; Pester 202, 0 falliti; PSScriptAnalyzer pulito); `dotnet test Underdome.sln` ripetuto 5 volte di fila: 5 su 5 verdi, ognuna con 2 450 passati, 0 falliti, 1 saltato.
- Da collaudare sul PC pilota: guida `docs/guides/pilot-m4-agent-shell.md` §12 (esiti in `docs/06-collaudo-pilota.md`): voce 2 (enroll con codice dal pannello, MAC giusto) e i passi 1–3 del piano (icacls della cartella dati, codice scaduto → codice 1).

**Decisione dell'utente (2026-12-18):** senza `Agent:Server:Url` l'agente parte con un avviso nel registro e resta senza collegamento, invece di uscire con codice 3. Così il servizio non entra in un ciclo di riavvii e la shell continua a coprire la postazione. Scostamento accettato; `security-reviewer` lo considera accettabile perché le sessioni le apre solo il server.

**Stato finale: `chiuso` (2026-12-29).** M4 chiusa: QA verificato, revisione di sicurezza approvata con riserve (rilievi rimandati a M6 in `docs/02-piano-di-lavoro.md`), prova generale tablet + PC di Max riuscita (`docs/06-collaudo-pilota.md`).
