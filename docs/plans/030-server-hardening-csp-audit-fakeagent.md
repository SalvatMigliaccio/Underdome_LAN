# 030 – Irrobustimenti minori del server: CSP e header, audit dei risultati di comando estranei, FakeAgent

## 1. Obiettivo

Chiudere i rilievi minori della revisione finale M2/M3 sul server e sullo strumento di sviluppo `tools/Underdome.FakeAgent`: CSP che consente WebSocket solo verso il proprio host e header `Cross-Origin-Opener-Policy`, limite di frequenza sull'audit dei `CommandResult` con id estraneo, gestione dell'errore di rete del FakeAgent in registrazione e nuova opzione `--code-env` per ricevere il codice di registrazione senza metterlo sulla riga di comando (necessaria al piano 033).

## 2. Requisiti

- Milestone: **M3 – Pannello MVP**, correzioni della revisione finale `security-reviewer` di M2/M3 (rilievi **m3**, **m4**, extra QA sul FakeAgent, prerequisito di **m7**).
- **SC-13** (traffico cifrato, nessuna credenziale in chiaro: codice di registrazione fuori dalla riga di comando), **SC-14** (CSP del pannello), **NF-04** (robustezza: un agente difettoso o ostile non deve gonfiare il registro), **NF-06** (il registro resta significativo), **NF-09** (limiti da configurazione).
- Riferimenti: piano `020` par. 5.2 (CSP, Q51), piano `011`/`013` (`CommandResult`, `AgentAlertRateLimiter`), piani `010`/`021` (FakeAgent).

## 3. Lato

**Server** (`src/Underdome.Server/Panel/Hosting`, `src/Underdome.Server/Commands`, `src/Underdome.Server/Agents/Ingestion`) e **strumenti di sviluppo** (`tools/Underdome.FakeAgent`, di competenza `server-engineer` come nel piano 021). Test in `tests/Underdome.Server.Tests`.

## 4. Implementatore

**`server-engineer`**. Dopo il piano **029** (stesso implementatore). Il piano **033** (`lockdown-engineer`) dipende dal par. 5.3 di questo piano. Ordine completo nel piano 029, par. 4.

## 5. Progettazione

### 5.1 Header di sicurezza del pannello (m3)

`Panel/Hosting/PanelSecurityHeadersMiddleware.cs`:
- `connect-src` non contiene più `wss:` generico. La CSP diventa un modello con il WebSocket legato all'host della richiesta:
  `default-src 'self'; script-src 'self'; style-src 'self'; img-src 'self' data: blob:; font-src 'self'; connect-src 'self' wss://{host}; frame-ancestors 'none'; base-uri 'self'; form-action 'self'; object-src 'none'`
  dove `{host}` è `context.Request.Host.ToUriComponent()` (host e porta). Se l'host è vuoto o contiene caratteri fuori da `[A-Za-z0-9.\-:\[\]]`, si usa `connect-src 'self'` senza la voce `wss://`. Motivo: `'self'` copre i WebSocket dello stesso origin nei browser CSP3 recenti, ma la voce esplicita evita dipendenze dalla versione del browser del telefono del gestore.
- Costante pubblica `DefaultContentSecurityPolicy` sostituita da un metodo `public static string BuildContentSecurityPolicy(HostString host)`; aggiornare i test esistenti che confrontano la stringa.
- Nuovo header **`Cross-Origin-Opener-Policy: same-origin`**, aggiunto solo se non già presente (stessa regola degli altri header).
- **`Strict-Transport-Security` non viene aggiunto**: è la proposta consigliata della domanda **Q55**; se l'utente sceglie l'alternativa, aggiungere `max-age` da configurazione `Panel:Hsts:MaxAgeSeconds` (nessun `includeSubDomains`, nessun `preload`), solo fuori da `Development`.
- Le risposte che impostano già una CSP propria (`/api/media/*`) restano invariate.

### 5.2 Limite sull'audit dei `CommandResult` estranei (m4)

- Nuovo file `Agents/StationFixedWindowLimiter.cs` (namespace `Underdome.Server.Agents`, dove già stanno le utilità per postazione come `StationPresenceTracker`): sposta qui l'algoritmo a finestra fissa per postazione oggi in `AgentAlertRateLimiter` (`TryAcquire(Guid stationId, DateTimeOffset now, int permitLimit, int windowSeconds)`), con in più `bool IsFirstRejectionInWindow` nel risultato (struct `FixedWindowDecision { bool Allowed; bool FirstRejection; }`) per sapere quando registrare il riepilogo.
- `AgentAlertRateLimiter` resta (stessa API pubblica, i test del piano 013 non cambiano) e delega a un'istanza propria di `StationFixedWindowLimiter`.
- Nuova classe singleton `Commands/ForeignCommandResultLimiter.cs` che delega a un'altra istanza; registrata in DI accanto a `AgentAlertRateLimiter`.
- `CommandOptions`: nuova sottosezione `ForeignResultAuditLimit { PermitLimit, WindowSeconds }`, validata in `CommandOptionsValidator` (entrambi `>= 1`); in `appsettings.json` `"ForeignResultAuditLimit": { "PermitLimit": 5, "WindowSeconds": 60 }` (valori della domanda **Q56**). Nessun valore predefinito nel codice (NF-09).
- `CommandService.CompleteAsync`, ramo `command is null || command.StationId != stationId`:
  - limite consentito → comportamento attuale (log `CommandResultForeign` + riga di audit `CommandResultForeign`);
  - limite superato → **nessuna** riga di audit e nessun log per messaggio; solo alla prima esclusione della finestra un log `Warning` nuovo `CommandResultForeignSuppressed(stationId, permitLimit, windowSeconds)` (EventId nuovo e univoco in `CommandsLog`);
  - in entrambi i casi restituisce `CompleteOutcome.Foreign` (il chiamante non cambia).

### 5.3 FakeAgent (extra QA e prerequisito di m7)

`tools/Underdome.FakeAgent`:
- **Errore di rete in registrazione.** Spostare la chiamata `POST /agent/enroll` da `Program.cs` in una classe testabile `EnrollmentClient` (`static Task<EnrollmentOutcome> EnrollAsync(HttpClient http, string code, string mac, CancellationToken ct)`). `HttpRequestException`, `TaskCanceledException` non dovuta a Ctrl+C e `AuthenticationException` (certificato rifiutato) producono un esito di errore: `Program` scrive su stderr `Server non raggiungibile su <url>: <messaggio>. Controlla che il server sia avviato e che il certificato sia attendibile.` e termina con **codice 1**, senza stack trace. Il codice di registrazione non compare mai nel messaggio.
- **Nuova opzione `--code-env <NOME>`** in `FakeAgentOptions`:
  - `NOME` deve rispettare `^[A-Z][A-Z0-9_]{0,63}$`, altrimenti `ArgumentException`;
  - mutuamente esclusiva con `--code` (`ArgumentException` "Usa --code oppure --code-env, non entrambi.");
  - `Parse(string[] args, Func<string, string?>? readEnvironment = null)`: il secondo parametro (predefinito `Environment.GetEnvironmentVariable`) rende testabile la lettura; variabile assente o vuota → `ArgumentException` "Variabile d'ambiente <NOME> assente o vuota." (mai il valore);
  - il codice letto popola `Code` come oggi; il record espone anche `CodeEnvironmentVariable` (nome) così che `Program` chiami `Environment.SetEnvironmentVariable(nome, null)` subito dopo il parsing, togliendo il valore dall'ambiente del proprio processo;
  - `Usage` aggiornato: `--code-env <NOME>  legge il codice monouso dalla variabile d'ambiente <NOME> (non visibile nella riga di comando)`.
- Nessun cambiamento al protocollo agente-server.

### 5.4 File da creare / modificare

- Creare: `src/Underdome.Server/Agents/StationFixedWindowLimiter.cs`, `src/Underdome.Server/Commands/ForeignCommandResultLimiter.cs`, `tools/Underdome.FakeAgent/EnrollmentClient.cs`.
- Modificare: `Panel/Hosting/PanelSecurityHeadersMiddleware.cs`, `Agents/Ingestion/AgentAlertIngestionService.cs` (solo `AgentAlertRateLimiter`), `Agents/AgentsServiceCollectionExtensions.cs` (registrazione DI), `Commands/CommandOptions.cs`, `Commands/CommandOptionsValidator.cs`, `Commands/CommandService.cs`, `Commands/CommandsLog.cs`, `appsettings.json`, `tools/Underdome.FakeAgent/Program.cs`, `tools/Underdome.FakeAgent/FakeAgentOptions.cs`.
- Test: `tests/Underdome.Server.Tests/Panel/*SecurityHeaders*` (esistenti da aggiornare), nuovi `ForeignCommandResultAuditTests.cs`, `FakeAgentToolTests.cs` (estensione).
- Alla chiusura la sessione principale aggiorna `docs/04-progettazione-tecnica.md` (CSP) e annota nel piano 020 la nuova CSP.

## 6. Criteri di accettazione

1. Ogni risposta HTML/API del pannello ha `connect-src 'self' wss://<host della richiesta>` e nessuna voce `wss:` generica; con host non valido la CSP ha `connect-src 'self'`. Le risposte di `/api/media/*` mantengono la propria CSP. [SC-14, SC-13]
2. Ogni risposta non WebSocket ha `Cross-Origin-Opener-Policy: same-origin`; `Strict-Transport-Security` assente (salvo diversa risposta a Q55). [SC-13]
3. Con il pannello servito dal server (build SPA, `Panel:StaticRoot`) l'hub `/hubs/panel` si collega via WebSocket senza violazioni CSP nella console del browser. [SC-14, PN-01]
4. Oltre `Commands:ForeignResultAuditLimit.PermitLimit` `CommandResult` estranei nella finestra, la stessa postazione non produce altre righe di audit né altri log per messaggio, ma un solo log `CommandResultForeignSuppressed` per finestra; alla finestra successiva l'audit riprende; le altre postazioni non sono influenzate. [NF-04, NF-06]
5. Configurazione `Commands:ForeignResultAuditLimit` mancante o con valori `< 1` → avvio fermato come per le altre opzioni non valide (codice 3, D-30). [NF-09]
6. `AgentAlertRateLimiter` mantiene esattamente il comportamento del piano 013 (test esistenti verdi). [SC-13, PN-05]
7. FakeAgent con `--code` e server irraggiungibile termina con codice `1` e un messaggio su stderr, senza eccezione non gestita né il codice nel testo. [SC-13]
8. FakeAgent con `--code-env NOME` legge il codice dalla variabile, la rimuove dal proprio ambiente, rifiuta nome non valido, variabile vuota e uso insieme a `--code`; il valore non compare mai nei messaggi di errore. [SC-13]
9. Intera suite verde (`./scripts/test.ps1`), nessun warning di compilazione. [D-03]

## 7. Casi di test

| Criterio | Tipo | Input | Atteso |
| --- | --- | --- | --- |
| 1 | xUnit (`WebApplicationFactory`) | `GET /` e `GET /api/auth/csrf` con `Host: tablet.lan:5443`; `Host` con caratteri non ammessi costruito direttamente su `BuildContentSecurityPolicy`; `GET /api/media/<sha>` | CSP con `wss://tablet.lan:5443`, nessun `wss:` isolato; fallback `connect-src 'self'`; CSP media invariata. Trait `SC-14` |
| 2 | xUnit | `GET /` | `Cross-Origin-Opener-Policy: same-origin`; nessun `Strict-Transport-Security`. Trait `SC-13` |
| 3 | Collaudo manuale (utente, PC di sviluppo poi tablet) | Build del pannello servita dal server HTTPS, login, scheda POSTAZIONI | Indicatore realtime connesso, nessun errore CSP in console (Chrome/Edge sul tablet e browser del telefono del gestore). |
| 4 | xUnit `ForeignCommandResultAuditTests` (`FakeTimeProvider`, `FakeLogger`) | Limite 5/60 s; 8 `CompleteAsync` con id inesistente dalla postazione A; 1 dalla B; avanzamento 61 s; 1 dalla A | A: 5 righe audit, 1 log `Suppressed`; B: 1 riga; dopo 61 s: riga audit 6 per A; esito sempre `Foreign`. Trait `NF-04`, `NF-06` |
| 5 | xUnit (validazione opzioni) | `PermitLimit = 0`; sezione assente | Validazione fallita, codice 3. Trait `NF-09` |
| 6 | xUnit (regressione) | Test esistenti `AgentAlertRateLimiter` / ingestione alert | Verdi senza modifiche. Trait `SC-13` |
| 7 | xUnit `FakeAgentToolTests` | `EnrollmentClient.EnrollAsync` con `HttpMessageHandler` che lancia `HttpRequestException` | Esito di errore con messaggio che non contiene il codice; `Program` → codice 1 (verifica sull'esito; facoltativo un test di processo con porta chiusa su `127.0.0.1`). Trait `SC-13` |
| 8 | xUnit `FakeAgentToolTests` | `Parse(["--server", "https://localhost:5443", "--code-env", "UD_CODE", ...], name => "ABCD-EFGH")`; nome `ud-code`; variabile vuota; `--code` + `--code-env` | Codice letto; `ArgumentException` negli altri casi, messaggi senza il valore. Trait `SC-13` |
| 9 | `./scripts/test.ps1` | Suite completa | Verde. |

Casi obbligatori di `billing-rules`: non applicabili.

## 8. Vincoli e rischi

- **CSP con host della richiesta**: l'header `Host` è scelto dal client, ma influenza solo la risposta a quel client e Kestrel rifiuta già host malformati; il filtro sui caratteri impedisce l'iniezione di direttive. Alternativa più semplice se il collaudo lo consente: solo `connect-src 'self'`.
- **Proxy di sviluppo Vite**: la CSP non si applica alle pagine servite da Vite; la verifica del criterio 3 va fatta con la build servita dal server (guida `docs/guides/local-dev-panel.md`, piano 028).
- **HSTS (Q55)**: con certificato autogenerato (D-24) un errore di certificato con HSTS attivo non si può superare dal browser; in più i browser ignorano HSTS sugli indirizzi IP. Per questo la proposta è non attivarlo.
- **FakeAgent nell'installer (rilievo m5)**: lo strumento non deve finire nel pacchetto di installazione del server né delle postazioni. È lavoro di Fase 2 (`installer/`): rimandato e da annotare nel piano dell'installer, nessuna azione qui.
- **Variabile d'ambiente del codice**: resta visibile ad altri processi dello stesso utente finché il FakeAgent non la rimuove (pochi istanti) e nella finestra PowerShell che l'ha avviato; il codice è monouso e scade in 10 minuti (Q22). Rischio residuo accettabile per uno strumento di sviluppo.
- Nessun impatto su agente vero, shell o anticheat.

## 9. Fuori ambito

- Uso di `--code-env` in `scripts/dev.ps1` (piano **033**).
- Esclusione del FakeAgent dall'installer (Fase 2, rilievo m5).
- Sessioni del pannello e header di background (piani **029** e **032**).

## 10. Stato

`approvato` (2026-12-14). Risposte dell'utente alle domande del piano: Q55 = proposta consigliata (HSTS non attivato); Q56 = proposta consigliata (5 righe ogni 60 s per postazione).

`implementato` (2026-12-14, `server-engineer`). CSP con `connect-src 'self' wss://{host}` costruita per richiesta (`BuildContentSecurityPolicy(HostString)`, fallback `connect-src 'self'` per host vuoto o con caratteri non ammessi), header `Cross-Origin-Opener-Policy: same-origin`, nessun HSTS (Q55, commento nel middleware); `StationFixedWindowLimiter` con `FixedWindowDecision`, `AgentAlertRateLimiter` che delega (API invariata), `ForeignCommandResultLimiter` e `Commands:ForeignResultAuditLimit` (5/60 s in `appsettings.json`, validato `>= 1`); oltre il limite nessuna riga di audit né log per messaggio, un solo `CommandResultForeignSuppressed` (EventId 1217) per finestra. FakeAgent: `EnrollmentClient` (errore di rete/certificato/timeout → stderr "Server non raggiungibile su …", codice 1, codice di registrazione mai nel testo) e opzione `--code-env <NOME>` (regex del nome, esclusiva con `--code`, variabile rimossa dall'ambiente del processo subito dopo il parsing). Suite completa verde, build senza warning. Il criterio 3 (nessuna violazione CSP in console con la build servita dal server) resta da verificare a mano sul PC di sviluppo e sul tablet.
Scostamenti: `ForeignCommandResultLimiter` è registrato in DI in `AddUnderdomeStationsAndCommands` (accanto a `CommandService`, che ne dipende) e non in `AddUnderdomeAgentIngestion`: un host che registra i comandi senza l'ingestione (test `HostRunner_InvalidCommandOptions_ReturnsExitCode3AndLogsCritical1002`) altrimenti non si avvia. Il messaggio di errore per un nome `--code-env` non valido non ripete il nome (potrebbe essere il codice passato per errore). I test che costruiscono `CommandOptions` "valide" a mano (`CommandValidationTests`, `QaCommandsTests`) ora includono la sottosezione obbligatoria.
File: `src/Underdome.Server/Panel/Hosting/PanelSecurityHeadersMiddleware.cs`, `Agents/StationFixedWindowLimiter.cs` (nuovo), `Agents/Ingestion/AgentAlertIngestionService.cs`, `Commands/ForeignCommandResultLimiter.cs` (nuovo), `Commands/CommandOptions.cs`, `Commands/CommandOptionsValidator.cs`, `Commands/CommandService.cs`, `Commands/CommandsLog.cs`, `Commands/StationsCommandsServiceCollectionExtensions.cs`, `appsettings.json`, `tools/Underdome.FakeAgent/EnrollmentClient.cs` (nuovo), `FakeAgentOptions.cs`, `Program.cs`; test `tests/Underdome.Server.Tests/Panel/PanelSecurityHeadersTests.cs` (nuovo), `Commands/ForeignCommandResultAuditTests.cs` (nuovo), `Agents/FakeAgentToolTests.cs`, `Panel/PanelSpaHostingTests.cs`, `Commands/CommandValidationTests.cs`, `Commands/QaCommandsTests.cs`, `Underdome.Server.Tests.csproj` (link a `EnrollmentClient.cs`). Da aggiornare alla chiusura: `docs/04-progettazione-tecnica.md` (CSP) e nota nel piano 020.

`testato` (2026-12-14, qa-engineer) – esito: verificato (criterio 3 da collaudare). Scostamenti coerenti con i requisiti: registrazione di `ForeignCommandResultLimiter` accanto a `CommandService` (necessaria perché il servizio ne dipende); messaggio per nome `--code-env` non valido che non ripete il nome (più prudente di quanto richiesto, SC-13).

| Criterio | Test | Esito |
| --- | --- | --- |
| 1 – `connect-src 'self' wss://<host>`, fallback, CSP media invariata | `PanelSecurityHeadersTests` (host `tablet.lan:5443`, 5 host non validi, IPv4/IPv6/localhost); `MediaApiTests`, `QaCatalogMediaTests`, `AgentCatalogApiTests` (`default-src 'none'`) | passato |
| 2 – COOP `same-origin`, niente HSTS | `PanelSecurityHeadersTests.Responses_HaveHostBoundWssConnectSrc_Coop_AndNoHsts` | passato |
| 3 – WebSocket senza violazioni CSP in console | manuale | da collaudare (PC di sviluppo e tablet) |
| 4 – limite audit estranei per postazione e finestra | `ForeignCommandResultAuditTests.ForeignResults_OverLimit_SuppressAuditAndLogOncePerWindow_PerStation`, `StationFixedWindowLimiter_ReportsFirstRejectionOnlyOncePerWindow` | passato |
| 5 – configurazione mancante o `< 1` → avvio fermato | `Startup_InvalidForeignResultAuditLimit_RefusedWithEventId1002` (×2), `Validator_MissingForeignResultAuditLimitSection_Fails` | passato |
| 6 – `AgentAlertRateLimiter` invariato | test del piano 013 (ingestione alert) verdi senza modifiche | passato |
| 7 – FakeAgent con server irraggiungibile: codice 1, nessun codice nel testo | `FakeAgentToolTests.EnrollmentClient_NetworkOrCertificateError_…` (×3), `EnrollmentClient_RealClosedPort_ReturnsUnreachable`, `EnrollmentClient_CancelledByUser_PropagatesCancellation`; `Program.cs` restituisce 1 (lettura del codice) | passato |
| 8 – `--code-env` | `FakeAgentOptions_CodeEnv_…` (lettura, 4 nomi non validi, variabile assente/vuota/spazi, insieme a `--code`); rimozione dalla variabile in `Program.cs:28-30` (lettura del codice) | passato |
| 9 – suite verde, nessun warning | `ci.ps1` (2026-12-14) | passato |

Osservazione non bloccante (`server-engineer`): in `src/Underdome.Server/Panel/Hosting/PanelSecurityHeadersMiddleware.cs:73` il commento "Preserva eventuali CSP…" è duplicato sopra il blocco di `Cross-Origin-Opener-Policy` (quello corretto è alla riga 82).

Da collaudare a mano: build del pannello servita dal server HTTPS (`Panel:StaticRoot`, guida `docs/guides/local-dev-panel.md` sez. 9), login, scheda POSTAZIONI → indicatore realtime connesso e **nessun errore CSP nella console** (Edge/Chrome sul PC, poi tablet e telefono del gestore); FakeAgent con server spento → messaggio "Server non raggiungibile…" e codice di uscita 1.

`implementato` – rilavorazione 2026-12-14 (`server-engineer`, osservazioni di security-reviewer e qa-engineer, nessun cambio di comportamento oltre a questi punti):
- `tools/Underdome.FakeAgent/FakeAgentOptions.cs:145`: il messaggio per variabile `--code-env` assente o vuota non ripete più il nome passato (SC-13): "Variabile d'ambiente indicata da --code-env assente o vuota."; test `FakeAgentToolTests.FakeAgentOptions_CodeEnv_MissingOrEmptyVariable_Throws` aggiornato (testo e assenza del nome).
- `src/Underdome.Server/Panel/Hosting/PanelSecurityHeadersMiddleware.cs:73`: il commento duplicato sulla CSP sopra il blocco COOP è sostituito da un commento su `Cross-Origin-Opener-Policy`.

`testato` – rilavorazione 2026-12-14 (qa-engineer) – esito: verificato. Messaggio di `--code-env` senza il nome passato (test `FakeAgentOptions_CodeEnv_MissingOrEmptyVariable_Throws` passato); commento COOP corretto, solo commento, nessun cambio di comportamento (l'osservazione non bloccante sopra è risolta). Test Pester sulla guida `docs/guides/local-dev-panel.md` (sez. 8 con `--code-env` e `Read-Host -MaskInput`) passati. `ci.ps1` verde: .NET 1712 passati / 0 falliti / 0 saltati, Vitest 277 / 0 / 0, Pester 124 / 0 / 0, 0 avvisi. Resta da collaudare a mano quanto indicato sopra.

**Stato finale: `chiuso` (2026-12-14).** Verificato da `qa-engineer` (anche dopo la rilavorazione) e approvato da `security-reviewer` (2026-12-14). Criterio 3 (console senza errori CSP) da collaudare con l'utente.

## Domande decise

| # | Domanda | Proposta consigliata | Alternative |
| --- | --- | --- | --- |
| Q55 | **Attivare `Strict-Transport-Security` (HSTS) sul pannello?** Il server ascolta solo in HTTPS, con un certificato generato da lui stesso e installato su tablet e telefono (D-24). | **No.** Non esiste una porta HTTP da proteggere; i browser ignorano HSTS quando il pannello si apre con l'indirizzo IP; e se un giorno il certificato desse errore (scaduto o reinstallato), con HSTS il browser non permetterebbe nemmeno di proseguire e Max resterebbe chiuso fuori dal pannello. Si documenta la scelta. | Attivarlo fuori da `Development` con durata da configurazione (es. 1 giorno, senza sottodomini né preload), accettando il rischio di blocco in caso di problemi di certificato. |
| Q56 | **Valori predefiniti del limite sull'audit dei risultati di comando estranei.** Quante righe di registro accettare per postazione prima di sopprimerle? | **5 righe ogni 60 secondi per postazione**, poi un solo avviso nel log per finestra. Un agente sano non manda mai risultati estranei; 5 bastano per la diagnosi. | Valori più alti (es. 30/60 s come per gli avvisi dell'agente) oppure nessuna riga di audit, solo log campionato. |
