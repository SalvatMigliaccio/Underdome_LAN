# 016 – Autenticazione operatori con PIN, cookie di sessione, CSRF e gestione operatori

## 1. Obiettivo

Introdurre gli operatori del pannello (`Admin` e `Operator`) con PIN protetto da PBKDF2-SHA256 (Q04) + pepper DPAPI, autenticazione via cookie di sessione con scadenza per inattività e protezione CSRF, rate limiting e blocco progressivo sui tentativi falliti, API REST `/api/auth/*` e `/api/operators`, e i comandi CLI `admin create-operator` / `admin reset-pin` per il bootstrap senza segreti nel repository.

## 2. Requisiti

- Milestone: **M3 – Pannello MVP**, casella 1 ("Login operatore con PIN, scadenza per inattività (PN-14, SC-14)").
- **PN-14** (operatori con PIN personale, ogni azione registra chi l'ha fatta), **SC-14** (login con PIN, scadenza per inattività), **SC-13** (solo HTTPS, nessuna credenziale in chiaro o nei log), **NF-06** (registro delle azioni con operatore), **NF-09** (parametri di sicurezza e inattività da configurazione/`Settings`), **D-31** (ACL ristretta per cartelle con chiavi/segreti DPAPI).

## 3. Lato

**Server** (`src/Underdome.Server/Persistence`, `src/Underdome.Server/Panel/Auth`, `src/Underdome.Server/Admin`, test in `tests/Underdome.Server.Tests`).

## 4. Implementatore

**`server-engineer`**. Primo piano della Milestone M3: da eseguire prima di tutti gli altri piani REST/hub del pannello (`017`–`020`, `023`–`027`). Richiede revisione **dedicata** di `security-reviewer` (Q37).

## 5. Progettazione

### 5.1 Persistenza e migrazione EF Core

Nuova entità `Persistence/Entities/Operator.cs` (e configurazione `Persistence/Configurations/OperatorConfiguration.cs`):

| Colonna | Tipo C# | Vincoli / Note |
| --- | --- | --- |
| `Id` | `Guid` | PK (`Guid.CreateVersion7`) |
| `Name` | `string` | obbligatorio, max 64 caratteri, trimmato, indice unico case-insensitive (`COLLATE NOCASE`) |
| `PinHash` | `string` | obbligatorio, formato `v1$<iterations>$<saltB64>$<hashB64>` (Q04, Q42) |
| `Role` | `OperatorRole` (`Admin`, `Operator`) | salvato come testo |
| `IsEnabled` | `bool` | default `true` |
| `FailedAttempts` | `int` | default `0` |
| `LockedUntil` | `DateTimeOffset?` | UTC ticks |
| `SecurityStamp` | `string` | 16 byte casuali Base64url; ruota a ogni cambio PIN, cambio ruolo, disabilitazione o logout forzato per invalidare subito i cookie attivi |
| `CreatedAt` | `DateTimeOffset` | UTC ticks |
| `UpdatedAt` | `DateTimeOffset` | UTC ticks |

- Aggiungere `DbSet<Operator> Operators => Set<Operator>();` in `UnderdomeDbContext`.
- Aggiungere `OperatorRole` in `Persistence/Entities/Enums.cs`.
- Migrazione EF Core versionata: `AddOperators`.
- Aggiornare `AuditActions` con: `OperatorCreated`, `OperatorUpdated`, `OperatorPinChanged`, `OperatorUnlocked`, `OperatorLoginSucceeded`, `OperatorLoginFailed`, `OperatorLockedOut`, `OperatorLogout`. Mai scrivere PIN o hash nei dettagli JSON né nei log.

### 5.2 Hashing del PIN (Q04, Q42)

- File `Panel/Auth/PinHasher.cs` (`IPinHasher`):
  - Validazione formato PIN: solo cifre ASCII `'0'..'9'`, lunghezza compresa tra `Panel:Auth:MinPinLength` (default `6`) e `Panel:Auth:MaxPinLength` (default `8`) (Q43).
  - **Pepper del server (Q42)**: `Panel/Auth/PinPepperProvider.cs` genera al primo avvio 32 byte casuali (`RandomNumberGenerator.GetBytes(32)`) e li salva cifrati con `ISecretProtector` (DPAPI `LocalMachine`, piano 008) in `<dati>\keys\pin-pepper.dpapi` (stessa politica ACL di `certs\`, D-31; cartella `keys\` esclusa dai backup esattamente come `certs\`). Se il file esiste ma non è decifrabile, l'avvio si ferma con codice 3 (`HostExitCodes.InvalidConfiguration`, D-30) senza rigenerarlo.
  - Calcolo derivato: `prehash = HMACSHA256(pepper, UTF8(pin))`, poi `Rfc2898DeriveBytes.Pbkdf2(prehash, salt16, iterations, HashAlgorithmName.SHA256, 32)` con `iterations = 600_000` (Q04, configurabile in `Panel:Auth:Pbkdf2Iterations` con minimo 100 000; nei test unitari/integrazione si può impostare un valore ridotto solo per i test veloci, con test dedicato che verifica il default 600 000).
  - Verifica con `CryptographicOperations.FixedTimeEquals`. In caso di operatore inesistente/disabilitato, eseguire comunque un hash fittizio (dummy verify) per evitare timing oracle.

### 5.3 Data Protection, cookie di sessione e scadenza per inattività (SC-14, Q39)

- File `Panel/Auth/PanelAuthentication.cs`:
  - Costanti: `Scheme = "PanelCookie"`, `OperatorPolicy = "PanelOperatorPolicy"`, `AdminPolicy = "PanelAdminPolicy"`, claim `operator_id`, `operator_name`, `operator_role`, `security_stamp`.
  - Data Protection (`AddDataProtection()`):
    - `PersistKeysToFileSystem(new DirectoryInfo(keysDir))` su `<dati>\keys\` (da `Panel:Auth:KeysDirectory`, default `"keys"`).
    - Su Windows `ProtectKeysWithDpapi(protectToLocalMachine: true)`.
    - Verifica ACL di `<dati>\keys\` all'avvio con la stessa regola di `DataPaths` (D-31: errore fatale codice 3 fuori da `Development` se leggibile da gruppi ampi).
  - Cookie authentication (`AddCookie(PanelAuthentication.Scheme, ...)`):
    - Nome cookie: `__Host-underdome.panel` fuori da `Development`, `underdome.panel` in `Development` (Q39).
    - `Cookie.HttpOnly = true`, `Cookie.SameSite = SameSiteMode.Strict`, `Cookie.Path = "/"`, `Cookie.SecurePolicy = CookieSecurePolicy.Always`, `Cookie.IsEssential = true`.
    - `SlidingExpiration = true`; `ExpireTimeSpan` letto dinamicamente dal valore `Panel.InactivityMinutes` in `Settings` (default seed `15` min) tramite `OnSigningIn` / `OnValidatePrincipal` (o re-issue sul ticket con `LastActivityUtc` + confronto contro `Panel.InactivityMinutes` così una modifica del setting ha effetto immediato senza riavviare il server!).
    - In `OnValidatePrincipal`: verifica in DB che l'operatore esista, sia `IsEnabled == true` e abbia lo stesso `SecurityStamp`; in caso contrario `RejectPrincipal()` + `SignOutAsync()`. **Nota importante**: per evitare che il polling o le connessioni di background estendano all'infinito la sessione senza interazione umana, le richieste con header `X-Underdome-Background: 1` (o ping/heartbeat) non rinnovano la sliding expiration; solo le interazioni reali dell'operatore la rinnovano.
    - Su API (`/api/*`) e hub (`/hubs/panel`), `OnRedirectToLogin` restituisce `401 Unauthorized` (mai redirect `302` verso HTML) e `OnRedirectToAccessDenied` restituisce `403 Forbidden`.

### 5.4 Protezione CSRF (Q40)

- `AddAntiforgery(o => { o.HeaderName = "X-CSRF-TOKEN"; o.Cookie.Name = isDev ? "underdome.csrf" : "__Host-underdome.csrf"; o.Cookie.HttpOnly = true; o.Cookie.SameSite = SameSiteMode.Strict; o.Cookie.SecurePolicy = CookieSecurePolicy.Always; o.Cookie.Path = "/"; })`.
- Endpoint `GET /api/auth/csrf` (anonimo, `Cache-Control: no-store`): chiama `IAntiforgery.GetAndStoreTokens(httpContext)` e restituisce `{ token }`. Anche `POST /api/auth/login` e `GET /api/auth/me` restituiscono un token CSRF fresco per il client.
- Filtro endpoint `PanelCsrfEndpointFilter` applicato a tutto il gruppo `/api` per metodi `POST`, `PUT`, `PATCH`, `DELETE` (escluso `POST /api/auth/login`, che è protetto da `SameSite=Strict` + verifica `Origin`/`Referer` same-origin o assenza di cross-site `Sec-Fetch-Site: cross-site`).

### 5.5 Lockout progressivo e rate limiting login (SC-14, Q43)

- Opzioni `PanelAuthOptions` (`Panel:Auth` in `appsettings.json`, validate all'avvio):
  - `KeysDirectory`: `"keys"`
  - `MinPinLength`: `6`, `MaxPinLength`: `8`
  - `Pbkdf2Iterations`: `600000` (minimo validato `100000`)
  - `MaxFailedAttempts`: `5`
  - `LockoutMinutesSteps`: `[1, 5, 15, 60]` (dopo 5 errori → 1 min; al tentativo successivo ancora errato dopo scadenza o ulteriori blocchi → 5, 15, 60 min; si azzera su login riuscito o sblocco Admin)
  - `LoginRateLimit`: `{ PermitLimit = 10, GlobalPermitLimit = 30, WindowSeconds = 60 }` (estende la catena `AddRateLimiter` già presente in `AgentsServiceCollectionExtensions.cs` con policy dedicata `panel-login`, **senza** rompere il rate limit di `/agent/enroll`).
- Su errore di login (operatore inesistente, disabilitato o PIN errato): risposta uniforme `401 Unauthorized` con messaggio generico `"Credenziali non valide."`; se l'account è bloccato (`LockedUntil > now`), risposta `423 Locked` con `{ retryAfterSeconds }` (e `Retry-After` header) per feedback chiaro all'operatore sul tablet.

### 5.6 Endpoint REST (`/api/auth/*` e `/api/operators`)

Tutti gli endpoint sotto `/api/*` restituiscono `Cache-Control: no-store`.

| Metodo e rotta | Autorizzazione | Comportamento |
| --- | --- | --- |
| `GET /api/auth/operators` | Anonimo (Q45) | Restituisce `[{ id, name }]` degli operatori abilitati ordinati per nome (mai ruoli, hash o stato lockout). |
| `GET /api/auth/csrf` | Anonimo | Restituisce `{ token }` e imposta cookie antiforgery. |
| `POST /api/auth/login` | Anonimo + RateLimit | Body `{ operatorId, pin }`. Verifica lockout, verifica PIN (constant-time), emette cookie di sessione + audit `OperatorLoginSucceeded`, restituisce `{ operator: { id, name, role }, inactivityMinutes, csrfToken }`. |
| `POST /api/auth/logout` | `PanelOperatorPolicy` + CSRF | Invalida il cookie (`SignOutAsync`), audit `OperatorLogout`, `204 No Content`. |
| `GET /api/auth/me` | `PanelOperatorPolicy` | Restituisce `{ operator: { id, name, role }, inactivityMinutes, csrfToken }`. |
| `GET /api/operators` | `PanelAdminPolicy` | Elenco completo `[{ id, name, role, isEnabled, failedAttempts, lockedUntil, createdAt }]`. |
| `POST /api/operators` | `PanelAdminPolicy` + CSRF | Body `{ name, pin, role }`. Valida univocità nome e formato PIN, salva con hash PBKDF2+pepper, audit `OperatorCreated`, `201 Created`. |
| `PUT /api/operators/{id}` | `PanelAdminPolicy` + CSRF | Body `{ name?, role?, isEnabled?, newPin?, unlock? }`. Impedisce di disabilitare o declassare l'**ultimo** `Admin` abilitato (`409 Conflict`). Se cambia `role`, `isEnabled=false` o `newPin`, ruota `SecurityStamp`. Audit `OperatorUpdated` / `OperatorPinChanged` / `OperatorUnlocked`. |

### 5.7 Estensione CLI `AdminCli` (bootstrap primo Admin e sviluppo, Q44)

Aggiungere in `Admin/AdminCli.cs` (e registrare `IPinHasher` / `PinPepperProvider` in `AdminHost.cs`):
- `Underdome.Server.exe admin create-operator --name <nome> --role <Admin|Operator> [--pin-stdin]`
  - Se `--pin-stdin` è presente legge il PIN da `Console.In.ReadLine()` (utile per test e script automatizzati senza passarlo negli argomenti di processo!); altrimenti legge da console interattiva senza echo (`Console.ReadKey(intercept: true)` + conferma).
  - **Mai** accettare `--pin <valore>` sulla riga di comando (i parametri di processo sono visibili nei log/process list!).
  - Controllo elevazione: richiesto fuori da `Development`; in `Development` è consentito senza elevazione (Q44) così sul PC di sviluppo si può fare il bootstrap in un normale terminale.
- `Underdome.Server.exe admin reset-pin --name <nome> [--pin-stdin]`
  - Reimposta il PIN, sblocca eventuale lockout, ruota `SecurityStamp`, scrive audit `OperatorPinChanged` (`via = "cli"`).
- `Underdome.Server.exe admin operators`
  - Elenca gli operatori presenti (nome, ruolo, stato, lockout) senza stampare alcun segreto; utile anche a `scripts/dev.ps1` (piano 028) per verificare se esiste già un `Admin`.

### 5.8 File da creare / modificare

- Creare: `Persistence/Entities/Operator.cs`, `Persistence/Configurations/OperatorConfiguration.cs`, migrazione `AddOperators`.
- Creare: `Panel/Auth/PanelAuthOptions.cs`, `Panel/Auth/PanelAuthOptionsValidator.cs`, `Panel/Auth/PinPepperProvider.cs`, `Panel/Auth/PinHasher.cs`, `Panel/Auth/PanelAuthentication.cs`, `Panel/Auth/PanelCsrfEndpointFilter.cs`, `Panel/Auth/OperatorService.cs`, `Panel/Auth/AuthEndpoints.cs`, `Panel/Auth/OperatorEndpoints.cs`, `Panel/Auth/PanelAuthLog.cs`, `Panel/Auth/PanelAuthServiceCollectionExtensions.cs`.
- Modificare: `UnderdomeDbContext.cs`, `Persistence/Entities/Enums.cs`, `Persistence/AuditActions.cs`, `Admin/AdminCli.cs`, `Admin/AdminHost.cs`, `Agents/AgentsServiceCollectionExtensions.cs` (estendere `AddRateLimiter` per supportare sia `/agent/enroll` sia `/api/auth/login`), `appsettings.json`, `Program.cs` (2 righe: `AddUnderdomePanelAuth` e `MapUnderdomePanelAuth`).

## 6. Criteri di accettazione

1. La migrazione `AddOperators` si applica pulitamente su database nuovo ed esistente M2 senza perdita dati; `Name` è unico case-insensitive. [SV-02, PN-14]
2. Il PIN è salvato solo come hash PBKDF2-SHA256 (600 000 iterazioni di default, sale 16 byte) con pepper DPAPI salvato in `<dati>\keys\pin-pepper.dpapi`; file non decifrabile o ACL aperta fuori da `Development` fermano l'avvio con codice 3. [SC-14, D-30, D-31, Q04]
3. `POST /api/auth/login` con PIN corretto emette cookie `HttpOnly`, `Secure`, `SameSite=Strict` (`__Host-underdome.panel` fuori da Development) e consente l'accesso a `GET /api/auth/me`. [PN-14, SC-14]
4. Dopo `Panel.InactivityMinutes` senza richieste interattive, il cookie scade e le chiamate a `/api/*` rispondono `401` (mai `302`). Le richieste di background con `X-Underdome-Background: 1` non estendono la sessione. [SC-14]
5. Dopo 5 PIN errati consecutivi l'operatore viene bloccato (`423 Locked` con `Retry-After`) con durata crescente; un login valido o lo sblocco da Admin azzera il contatore; oltre `LoginRateLimit` il server risponde `429`. [SC-14]
6. Ogni mutazione `/api/*` senza header `X-CSRF-TOKEN` valido è rifiutata (`400`/`403`). [SC-14]
7. Un `Operator` non può chiamare `/api/operators` (`403 Forbidden`); un `Admin` può creare, modificare, disabilitare, cambiare PIN e sbloccare operatori, ma non può disabilitare o declassare l'ultimo `Admin` attivo (`409`). Cambio PIN o disabilitazione invalidano subito i cookie esistenti (`SecurityStamp`). [PN-14, SC-14]
8. Ogni operazione (login riuscito/fallito, lockout, logout, CRUD operatori, CLI) scrive un `AuditEntry` con `ActorId` dell'operatore; nessun PIN, hash o pepper compare nei log (`FakeLogger`) o in `AuditEntries`. [PN-14, NF-06, regola 5 CLAUDE.md]
9. `admin create-operator`, `admin reset-pin` e `admin operators` funzionano da CLI senza accettare il PIN negli argomenti; il rate limiting di `/agent/enroll` continua a funzionare invariato. [SC-13, PN-14]

## 7. Casi di test

| Criterio | Tipo | Input | Atteso |
| --- | --- | --- | --- |
| 1 | xUnit `OperatorPersistenceTests` | Migrazione su DB vuoto e DB M2; inserimento `Max` e `max` | Schema valido; secondo inserimento rifiutato per unicità. Trait `PN-14` |
| 2 | xUnit `PinHasherTests` + `PanelAuthStartupTests` | PIN `123456`; PIN 4 cifre / non numerico; pepper corrotto; ACL aperta fuori da Development | Hash formato `v1$600000$...`, verifica ok/ko; PIN invalido rifiutato; avvio fermato codice 3. Trait `SC-14`, `D-31` |
| 3 | xUnit `AuthEndpointsTests` (`WebApplicationFactory`) | `POST /api/auth/login` valido → `GET /api/auth/me` | Cookie `HttpOnly`, `Secure`, `SameSite=Strict`, `200 OK` con `{ id, name, role }`. Trait `PN-14`, `SC-14` |
| 4 | xUnit `AuthEndpointsTests` (`FakeTimeProvider`) | Login → avanzamento `Panel.InactivityMinutes + 1` min; richiesta con `X-Underdome-Background: 1` prima della scadenza | `401 Unauthorized` (non `302`); richiesta background non rinnova il cookie. Trait `SC-14` |
| 5 | xUnit `AuthLockoutTests` | 5 PIN errati → 6° tentativo anche corretto; attesa 1 min → altro errore → lockout 5 min; 11 richieste/min da stesso IP | `401` x5, poi `423` con `Retry-After`; poi `429` su rate limit. Trait `SC-14` |
| 6 | xUnit `CsrfTests` | `POST /api/operators` con cookie valido senza `X-CSRF-TOKEN` o con token errato | Rifiutato (`400`/`403`); con token valido da `/api/auth/csrf` → `201`. Trait `SC-14` |
| 7 | xUnit `OperatorEndpointsTests` | Chiamata `Operator` a `/api/operators`; `Admin` che tenta di disabilitare l'unico Admin; cambio PIN su operatore con cookie attivo | `403`, `409`, cookie precedente immediatamente rifiutato (`401`). Trait `PN-14` |
| 8 | xUnit (`FakeLogger` + DB) | Ciclo completo login/fail/create/reset | `AuditEntry` presenti con `ActorId`; nessuna occorrenza del PIN in chiaro né dell'hash nei log o `DetailsJson`. Trait `NF-06`, `SC-14` |
| 9 | xUnit `AdminCliOperatorTests` + `EnrollmentTests` | `admin create-operator --name Max --role Admin --pin-stdin`; `admin reset-pin`; `admin operators`; test regressione `/agent/enroll` | Exit 0, operatore creato, PIN usabile su `/api/auth/login`, rate limit enroll intatto. Trait `PN-14`, `SC-13` |

Casi obbligatori di `billing-rules`: non applicabili.

## 8. Vincoli e rischi

- **Segreti e backup**: `<dati>\keys\` (chiavi Data Protection e `pin-pepper.dpapi`) non va MAI incluso nei backup (`BackupRunner` copia solo DB e `media\`), e deve avere ACL ristretta (D-31).
- **Prestazioni PBKDF2 sul Surface Pro 5**: 600 000 iterazioni SHA-256 sono ~150–300 ms su CPU desktop/Surface; da misurare nel collaudo sul tablet (atteso < 0,5 s).
- **Rate limiter unico**: `AddRateLimiter` in ASP.NET Core si configura una volta; coordinare le partizioni di `/agent/enroll` (piano 010) e `/api/auth/login` senza regredire i test del piano 010.
- Nessun impatto su anticheat (solo lato server).

## 9. Fuori ambito

- Schermata di login e tastierino PIN frontend (piani `022` e `023`).
- Altri endpoint REST del pannello e hub `/hubs/panel` (piani `017`–`020`).
- Autenticazione esterna / OAuth / multi-sala (SV-04, D-01).

## 10. Stato

`implementato, in attesa di ri-verifica qa-engineer e security-reviewer` (2026-12-11). Applicate tutte e 4 le correzioni richieste da `security-reviewer`: (1) `OperatorAuthLock` (striped lock 64 semafori) per serializzare `AuthenticateAsync` per `operatorId` contro race condition su `FailedAttempts`/`LockedUntil`; (2) `appsettings.Development.json` escluso dal publish (`CopyToPublishDirectory="Never"`) e bypass UAC CLI consentito solo con `appsettings.Development.json` presente accanto all'eseguibile; (3) transazione atomica e lock mutazioni in `OperatorService.UpdateAsync` per protezione ultimo `Admin` in concorrenza e atomicità audit; (4) `Origin` vuoto rifiutato (`403`) e `Content-Type` non JSON su `POST /api/auth/login` rifiutato (`415`).

**Verifica `qa-engineer` (2026-12-11): esito verificato.** Criteri 1–9 passati (32 casi QA indipendenti in `tests/Underdome.Server.Tests/Panel/QaPanelAuthTests.cs` + 4 test di regressione post-sicurezza; prova negativa sull'eseguibile Release con `Panel__Auth__Pbkdf2Iterations=50000` → EventId `1002`, `EXIT_CODE=3`).

**Revisione dedicata `security-reviewer` (2026-12-11, Q37): esito approvato.** Confermate risolte tutte e 4 le correzioni senza rilievi residui.

**Stato finale: `chiuso` (2026-12-11).** Restano le verifiche fisiche sul tablet Surface Pro 5 (tempo PBKDF2 600k < 0,5 s, ACL `keys\` con `icacls`, `admin create-operator` interattivo elevato).

## Domande decise

> **Nota (2026-12-14, piano 031, Q57 = B):** il blocco dopo 5 errori di Q43 ora vale per la coppia operatore + IP; l'operatore si blocca per tutti solo dopo 20 errori complessivi (`Panel:Auth:OperatorMaxFailedAttempts`). Il logout revoca la sessione lato server (piano 029, Q54).

Domande trasversali della Milestone M3 (`Q36`–`Q42`) e specifiche di questo piano (`Q43`–`Q45`):

| # | Domanda | Proposta consigliata |
| --- | --- | --- |
| Q36 | **Librerie nuove in M3 (.NET e npm).** Quali dipendenze aggiungere? | Lato .NET **nessun pacchetto NuGet nuovo** (cookie auth, Data Protection, Antiforgery, RateLimiting, SignalR, PBKDF2 sono integrati in ASP.NET Core / .NET 10; validazione immagini PNG/JPEG/WebP con parser puro sui magic byte). Lato npm aggiungere solo **`@microsoft/signalr`** (versione `10.0.x` allineata al server) in `web/panel`. Niente librerie UI, router esterni o set icone di terze parti. |
| Q37 | **Strategia di revisione `security-reviewer` in M3** (come Q02 in M2). | Revisione **dedicata** per **016** (PIN/PBKDF2, cookie, CSRF, lockout, CLI) e **019** (upload media, magic byte, `/agent/catalog`, `/agent/media`); revisione **unica a fine M3** per **017** (hub `/hubs/panel`, comandi/enrollment), **020** (config Admin, serving SPA e CSP) e **023** (client auth/CSRF/SignalR). Gli altri piani rientrano come contesto. |
| Q38 | **Aggiunte di dettaglio a `docs/04-progettazione-tecnica.md` in M3.** I piani M3 aggiungono endpoint di supporto (`/api/auth/operators`, `/api/auth/me`, `/api/auth/csrf`, `/api/sessions/{id}/settle`, `/api/stations/{id}/profile`, `/api/media/{sha256}`, `DELETE /api/wake-schedules/{id}`), la cartella `<dati>\keys\` (Data Protection + pepper DPAPI) e la politica `CSP`. | Approvarle insieme ai piani; la sessione principale aggiorna `docs/04-progettazione-tecnica.md` (§2, §6) alla chiusura dei rispettivi piani. |
| Q39 | **Cookie di sessione in produzione e sviluppo.** Il prefisso `__Host-` richiede `https://` nella barra del browser: in produzione il pannello è servito in HTTPS dal server, mentre in sviluppo Vite gira su `http://localhost:5174` con proxy verso `https://localhost:5443`. | Usare `__Host-underdome.panel` fuori da `Development` e `underdome.panel` in `Development` (sempre `HttpOnly`, `Secure`, `SameSite=Strict`, `Path=/`; Chromium accetta cookie `Secure` su `http://localhost`). Stessa regola per il cookie antiforgery. |
| Q40 | **Protezione CSRF sulle API REST del pannello.** | `SameSite=Strict` sul cookie **più** header `X-CSRF-TOKEN` (ASP.NET Core Antiforgery) obbligatorio su tutte le `POST`/`PUT`/`PATCH`/`DELETE` sotto `/api/*` eccetto `/api/auth/login`. |
| Q41 | **Voci Fase 2 nei mockup (`AGGIORNAMENTI`, `DA APPROVARE`, `Aggiorna giochi`).** I mockup G1/G3 mostrano funzioni di M8 (`MN-08..11`, `PN-11`). | In M3 **nascondere** la tab `AGGIORNAMENTI` e il banner `DA APPROVARE` (nessuna UI finta); nella barra comandi gruppo di `POSTAZIONI` mostrare `Manutenzione libere` (`PN-04`), e nel 4° riquadro KPI mostrare `AVVISI APERTI`. Le voci Fase 2 si attivano in M8. |
| Q42 | **Chiusura di Q35 (hash PIN nel backup su chiavetta non cifrato).** I PIN sono numerici corti e la chiavetta di backup non è cifrata. | Aggiungere un **pepper casuale da 32 byte** salvato cifrato DPAPI in `<dati>\keys\pin-pepper.dpapi` (mai nei backup), combinato con `HMACSHA256` prima di PBKDF2-SHA256 (600 000 iterazioni), più PIN minimo **6 cifre**. Senza il tablet gli hash sulla chiavetta non sono attaccabili offline. |
| Q43 | **Formato del PIN e lockout.** Quante cifre e che tempi di blocco? | Solo cifre, **6–8 cifre**; lockout dopo **5 errori** con passi progressivi **1, 5, 15, 60 minuti** (tutto da configurazione `Panel:Auth`); rate limit login `10/min` per IP e `30/min` globale. |
| Q44 | **Bootstrap del primo operatore Admin (tablet e PC di sviluppo).** | Nessun PIN predefinito in `seed.json` né nel codice. Sul tablet: `Underdome.Server.exe admin create-operator --name "Max" --role Admin` da prompt elevato (input PIN nascosto). In `Development`: `admin create-operator` funziona anche senza elevazione UAC, così `scripts/dev.ps1` (piano 028) può guidare la creazione al primo avvio locale. |
| Q45 | **Selezione operatore nella schermata di login (`GET /api/auth/operators`).** | Endpoint anonimo solo LAN (`Cache-Control: no-store`) che restituisce solo `id` e `name` degli operatori abilitati (mai ruoli, hash o stato lockout), per consentire l'accesso touch a un tocco sul tablet. |
