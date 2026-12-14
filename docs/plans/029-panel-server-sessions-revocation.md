# 029 – Sessioni del pannello lato server: revoca al logout, rinnovo solo interattivo, test hub stabile

## 1. Obiettivo

Rendere la sessione del pannello verificabile e revocabile dal server: ogni login crea una sessione registrata nel database, il logout la cancella (un cookie copiato prima del logout non vale più), le richieste dell'hub `/hubs/panel` e quelle di background non prolungano la scadenza per inattività, e il test instabile `PanelHub_LogoutClosesImmediately_AndRoleChangeClosesOnRevalidation` diventa deterministico.

## 2. Requisiti

- Milestone: **M3 – Pannello MVP**, correzioni della revisione finale `security-reviewer` di M2/M3 (rilievi **I1** parte server, **m1**, test instabile segnalato da `qa-engineer`).
- **SC-14** (scadenza per inattività del pannello; logout effettivo), **PN-14** (sessione legata all'operatore, ogni azione registra chi l'ha fatta), **NF-06** (audit del logout), **NF-09** (finestra di inattività sempre da `Settings`), **SC-13** (nessuna credenziale nei log).
- Riferimenti: piano `016` par. 5.3 e criterio 4 (header `X-Underdome-Background: 1`), piano `017` par. 5.1 (rivalidazione connessioni hub).

## 3. Lato

**Server** (`src/Underdome.Server/Persistence`, `src/Underdome.Server/Panel/Auth`, `src/Underdome.Server/Panel/Hubs`; test in `tests/Underdome.Server.Tests`).

## 4. Implementatore

**`server-engineer`**.

Ordine tra i piani di questa serie (correzioni revisione M2/M3):
1. **029** (questo piano, `server-engineer`) – nessuna dipendenza.
2. **030** (`server-engineer`) – indipendente da 029 ma stesso implementatore, quindi dopo 029.
3. **032** (`frontend-engineer`) – dopo 029 (la verifica end-to-end di I1 richiede che l'hub non rinnovi più la sessione); può procedere in parallelo a 030.
4. **031** (`server-engineer`) – solo se l'utente sceglie l'opzione B della domanda **Q57**; dopo 029 (stessi file di autenticazione).
5. **033** (`lockdown-engineer`) – dopo la chiusura del piano 028 (correzioni QA in corso su `scripts/dev.ps1`) e dopo 030 (opzione `--code-env` del FakeAgent).

## 5. Progettazione

### 5.1 Nuova entità `PanelSession` e migrazione

File `Persistence/Entities/PanelSession.cs` e `Persistence/Configurations/PanelSessionConfiguration.cs`:

| Colonna | Tipo C# | Vincoli / Note |
| --- | --- | --- |
| `Id` | `Guid` | PK, `Guid.CreateVersion7(now)`; finisce nel cookie come claim `panel_session_id` |
| `OperatorId` | `Guid` | FK → `Operators.Id`, `OnDelete(Cascade)`, indice |
| `CreatedAt` | `DateTimeOffset` | UTC ticks (stessa conversione delle altre entità) |
| `LastSeenAt` | `DateTimeOffset` | UTC ticks; ultima richiesta **interattiva** vista dal server; indice |

- `DbSet<PanelSession> PanelSessions => Set<PanelSession>();` in `UnderdomeDbContext`.
- Migrazione EF Core versionata **`AddPanelSessions`** (si applica su DB M3 esistente senza perdita dati; tabella vuota).
- L'id di sessione **non è una credenziale** (il cookie è cifrato e firmato con Data Protection): può comparire nei log strutturati e nell'audit; il valore del cookie mai.

### 5.2 Login

- `PanelAuthentication`: nuova costante `SessionIdClaim = "panel_session_id"`; `CreatePrincipal(Operator op, Guid sessionId)` aggiunge il claim (firma attuale sostituita, aggiornare i chiamanti).
- `OperatorService.AuthenticateAsync`, ramo `Succeeded`: prima della scrittura dell'audit `OperatorLoginSucceeded` aggiunge `PanelSession { Id, OperatorId, CreatedAt = now, LastSeenAt = now }` allo stesso `DbContext`, così sessione e audit sono salvati insieme; nello stesso passaggio cancella le sessioni **scadute** dello stesso operatore (`LastSeenAt <= now - finestra`). `LoginAttemptResult` riceve il nuovo campo `Guid? SessionId`.
- `AuthEndpoints.LoginAsync` passa `result.SessionId` a `CreatePrincipal`.

### 5.3 Validazione a ogni richiesta (`PanelAuthentication.ValidatePrincipalAsync`)

Ordine dei controlli (ognuno con `RejectAsync` e motivo nel log `SessionInvalidated`):
1. claim `operator_id` mancante → `claim-missing` (invariato);
2. claim `security_stamp` mancante → `stamp-missing` (invariato);
3. claim `panel_session_id` mancante o non parsabile → **`session-missing`** (i cookie emessi prima di questo piano vengono rifiutati: l'operatore rifà il login una volta);
4. inattività dal cookie (`LastActivityUtc`) → `inactivity-expired` (invariato);
5. **una sola query** che unisce sessione e operatore: `PanelSessions.Where(s => s.Id == sid && s.OperatorId == operatorId)` con `IsEnabled` e `SecurityStamp` dell'operatore. Nessuna riga → **`session-revoked`**; poi `operator-disabled`, `security-stamp-changed` come oggi;
6. inattività lato server: `now - LastSeenAt >= finestra` → `inactivity-expired` (il server non si fida solo del cookie).

Richiesta **non interattiva** (nessun rinnovo del cookie, nessun aggiornamento di `LastSeenAt`):
- header `X-Underdome-Background: 1` (invariato);
- `GET /api/media/*` (invariato);
- **nuovo**: qualunque richiesta il cui percorso inizi con `PanelHub.HubPath` (`/hubs/panel`, quindi anche `/hubs/panel/negotiate`, l'upgrade WebSocket e i trasporti SSE/long polling). Nei browser l'upgrade WebSocket non può portare header personalizzati: per questo la regola è sul percorso e non sull'header.

Richiesta **interattiva**: rinnovo del cookie come oggi (`IssuedUtc`, `ExpiresUtc`, `LastActivityUtc`, `ShouldRenew = true`) **più** `ExecuteUpdateAsync` su `PanelSessions` (`Id == sid && LastSeenAt < now` → `LastSeenAt = now`). Si rimuove la chiamata a `IPanelConnectionRegistry.RecordActivity`.

### 5.4 Logout

- `OperatorService.RecordLogoutAsync(Guid operatorId, Guid sessionId, CancellationToken)`: `ExecuteDeleteAsync` della riga `PanelSessions` (`Id == sessionId && OperatorId == operatorId`) e audit `OperatorLogout` con dettagli `{ sessionId }`.
- `AuthEndpoints.LogoutAsync`: legge `operator_id` e `panel_session_id` dal principal, chiama `RecordLogoutAsync`, poi `SignOutAsync`, poi `IPanelConnectionRegistry.CloseSession(sessionId)` (chiude **solo** le connessioni hub di quel dispositivo, non quelle dello stesso operatore sul telefono).
- Rotazione di `SecurityStamp` (`OperatorService.UpdateAsync` con cambio ruolo/PIN/disabilitazione, `ResetPinByNameAsync`): nella stessa transazione cancella tutte le righe `PanelSessions` dell'operatore (coerenza; il controllo dello stamp resta).

Questa progettazione corrisponde alla **proposta consigliata della domanda Q54**; se l'utente sceglie l'alternativa (rotazione di `SecurityStamp` al logout) i par. 5.1–5.3 si riducono a: `RecordLogoutAsync` ruota lo stamp e chiama `CloseOperator`, nessuna tabella nuova.

### 5.5 Registro connessioni e rivalidazione hub

`Panel/Hubs/PanelConnectionRevalidator.cs`:
- `PanelConnection` riceve il campo `Guid SessionId`.
- `IPanelConnectionRegistry`: **rimuovere** `RecordActivity` e `GetLastActivity` (e il dizionario `_lastActivity`); **aggiungere** `int CloseSession(Guid sessionId)`, che chiude le connessioni con quel `SessionId` e memorizza l'id in un dizionario `_closedSessions` (`Guid → DateTimeOffset`) per **5 minuti** (costante interna; potatura a ogni chiamata di `Register`/`CloseSession`). `Register` chiama `Context.Abort()` e **non registra** una connessione la cui sessione è in `_closedSessions` (chiude la corsa "connessione completata subito dopo il logout"). `CloseOperator` resta.
- `PanelHub.OnConnectedAsync`: legge `panel_session_id`; se manca, `Context.Abort()` e ritorna.
- `PanelConnectionRevalidator.RevalidateAsync`:
  1. **sempre**, anche senza connessioni aperte: `ExecuteDeleteAsync` delle `PanelSessions` con `LastSeenAt <= now - finestra` (pulizia);
  2. per le connessioni aperte carica operatori **e** sessioni (`Where(s => sessionIds.Contains(s.Id))`); motivi di chiusura: `operator-not-found`, `operator-disabled`, `security-stamp-changed`, **`session-revoked`** (riga assente), **`inactivity-expired`** (`now - LastSeenAt >= finestra`, al posto dell'attività in memoria per operatore).
- Effetto su I1: la connessione e la riconnessione all'hub non contano più come attività (prima `Register` aggiornava l'ultima attività con `ConnectedAt`).

### 5.6 Test instabile `QaPanelStationsHubTests.PanelHub_LogoutClosesImmediately_AndRoleChangeClosesOnRevalidation`

**Causa individuata** (da confermare dall'implementatore con un ciclo di esecuzioni): `HubConnection.StartAsync` nel client termina quando arriva la risposta di handshake, che il server invia **prima** di eseguire `PanelHub.OnConnectedAsync` (dove avviene `Register`). Il test chiama `RevalidateAsync` subito dopo `ConnectAsync`: se `Register` non è ancora avvenuto lo snapshot è vuoto e il risultato è `0` invece di `1`. Lo stesso intervallo può far fallire di rado anche il passo 1 (logout prima della registrazione della connessione). Con questo piano esiste anche il caso opposto: se `OnDisconnectedAsync` di `panel1` non ha ancora rimosso la connessione, la sua sessione cancellata la farebbe contare (`2`).

**Correzione nel test** (il codice di prodotto è coperto dal par. 5.5):
- nuovo helper `PanelAuthTestHost.WaitForPanelConnectionsAsync(UnderdomeServerFactory factory, Func<IReadOnlyList<PanelConnection>, bool> predicate, TimeSpan? timeout = null)` (polling ogni 25 ms sullo snapshot di `IPanelConnectionRegistry`, timeout predefinito 5 s, `TimeoutException` con lo stato osservato);
- nel test: dopo `ConnectAsync(panel1)` attendere una connessione di `op1`; dopo `ConnectAsync(panel2)` attendere **esattamente** una connessione registrata, di `op2`, prima di `UpdateAsync` + `RevalidateAsync`;
- cercare con `Grep` gli altri test che chiamano `RevalidateAsync`, il logout o `CloseOperator` subito dopo `FakePanelClient.ConnectAsync` e applicare lo stesso helper.

### 5.7 File da creare / modificare

- Creare: `Persistence/Entities/PanelSession.cs`, `Persistence/Configurations/PanelSessionConfiguration.cs`, migrazione `AddPanelSessions`.
- Modificare: `Persistence/UnderdomeDbContext.cs`, `Panel/Auth/PanelAuthentication.cs`, `Panel/Auth/OperatorService.cs`, `Panel/Auth/AuthEndpoints.cs`, `Panel/Auth/PanelAuthLog.cs` (nuovi motivi), `Panel/Hubs/PanelConnectionRevalidator.cs`, `Panel/Hubs/PanelHub.cs`, `Panel/Hubs/PanelLog.cs` se servono nuovi messaggi.
- Test: `tests/Underdome.Server.Tests/Panel/PanelAuthTestHost.cs` (helper), `QaPanelStationsHubTests.cs`, nuovi test in `tests/Underdome.Server.Tests/Panel/PanelSessionTests.cs`; aggiornare i test esistenti che usano `RecordActivity`/`GetLastActivity`.
- Alla chiusura la sessione principale aggiorna `docs/04-progettazione-tecnica.md` (tabella `PanelSessions`, regola dei percorsi non interattivi).

## 6. Criteri di accettazione

1. La migrazione `AddPanelSessions` si applica su database nuovo e su database M3 esistente senza perdita dati. [SV-02, SC-14]
2. Il login riuscito crea una riga `PanelSessions` e un cookie con claim `panel_session_id`; un cookie senza quel claim riceve `401` su `/api/*`. [SC-14, PN-14]
3. Dopo `POST /api/auth/logout`, una copia del cookie salvata **prima** del logout riceve `401` su `GET /api/auth/me` e non può aprire `/hubs/panel`; la riga di sessione è cancellata e l'audit `OperatorLogout` riporta il `sessionId`. [SC-14, NF-06]
4. Il logout su un dispositivo non chiude la sessione né le connessioni hub dello stesso operatore su un altro dispositivo. [SC-14, PN-14]
5. Richieste a `/hubs/panel/negotiate`, l'upgrade WebSocket di `/hubs/panel` e richieste con `X-Underdome-Background: 1` non rinnovano il cookie (nessun `Set-Cookie`) e non aggiornano `LastSeenAt`; dopo `Panel.InactivityMinutes` senza richieste interattive, anche con connessione hub aperta e richieste di background ogni minuto, `/api/*` risponde `401` e il revalidator chiude la connessione hub con motivo `inactivity-expired`. [SC-14]
6. Una richiesta interattiva aggiorna `LastSeenAt` e rinnova il cookie come prima (nessuna regressione dei test del piano 016). [SC-14]
7. Il revalidator cancella le righe `PanelSessions` scadute anche senza connessioni aperte; una connessione la cui sessione non esiste più viene chiusa con motivo `session-revoked`. [SC-14]
8. Una connessione hub che completa `OnConnectedAsync` dopo il logout della sua sessione viene chiusa subito (`_closedSessions`). [SC-14]
9. Cambio ruolo, cambio PIN, disabilitazione o `reset-pin` cancellano tutte le sessioni dell'operatore. [SC-14, PN-14]
10. `PanelHub_LogoutClosesImmediately_AndRoleChangeClosesOnRevalidation` passa in **50 esecuzioni consecutive** e l'intera suite è verde. [SC-14]
11. Né il valore del cookie né PIN o hash compaiono nei log (`FakeLogger`) o in `AuditEntries`. [SC-13, NF-06]

## 7. Casi di test

| Criterio | Tipo | Input | Atteso |
| --- | --- | --- | --- |
| 1 | xUnit `PanelSessionTests` (migrazione) | DB vuoto; DB con schema M3 e operatori | Schema valido, operatori intatti. Trait `SC-14` |
| 2 | xUnit `PanelSessionTests` (`WebApplicationFactory`) | Login valido; cookie costruito con il vecchio principal (senza claim sessione) tramite `IDataProtectionProvider` del test host | Riga creata, claim presente; vecchio cookie → `401`. Trait `SC-14`, `PN-14` |
| 3 | xUnit | Login → copia header `Cookie` → logout → `GET /api/auth/me` e connessione hub con la copia | `401`; connessione hub rifiutata; riga assente; audit con `sessionId`. Trait `SC-14`, `NF-06` |
| 4 | xUnit | Stesso operatore con due login (client A e B), entrambi connessi all'hub; logout di A | A chiuso; B ancora `200` su `/api/auth/me` e connessione B aperta. Trait `SC-14` |
| 5 | xUnit (`TimerTimeProvider`/`FakeTimeProvider`) | Login, hub aperto; ogni minuto `GET /api/stations` con `X-Underdome-Background: 1` e una negoziazione `/hubs/panel/negotiate`; avanzamento a `InactivityMinutes` | Nessun `Set-Cookie` sulle richieste non interattive; `LastSeenAt` invariato; poi `401` e `RevalidateAsync` chiude con `inactivity-expired`. Trait `SC-14` |
| 6 | xUnit | Richiesta interattiva a metà finestra, poi avanzamento oltre la finestra originale ma entro la nuova | `200`, `Set-Cookie` presente, `LastSeenAt` = ora della richiesta. Regressione `AuthEndpointsTests` criterio 4 del piano 016. Trait `SC-14` |
| 7 | xUnit `PanelConnectionRevalidatorTests` | Righe scadute senza connessioni; connessione registrata con sessione cancellata | Righe cancellate; chiusura con `session-revoked`. Trait `SC-14` |
| 8 | xUnit (unitario su `PanelConnectionRegistry`) | `CloseSession(s)` poi `Register` di una connessione con sessione `s` (contesto finto) | `Abort` chiamato, connessione non presente nello snapshot. Trait `SC-14` |
| 9 | xUnit | `UpdateAsync` con nuovo ruolo / `NewPin` / `IsEnabled=false`; `ResetPinByNameAsync` | Nessuna riga `PanelSessions` per l'operatore. Trait `SC-14` |
| 10 | xUnit + ciclo | `for ($i=0; $i -lt 50; $i++) { dotnet test --filter "FullyQualifiedName~PanelHub_LogoutClosesImmediately" --no-build }` | 50/50 verdi; poi `./scripts/test.ps1` verde. |
| 11 | xUnit (`FakeLogger` + DB) | Ciclo login/logout/hub | Nessuna occorrenza del valore del cookie né del PIN nei log o in `DetailsJson`. Trait `SC-13` |

Casi obbligatori di `billing-rules`: non applicabili.

## 8. Vincoli e rischi

- **Una scrittura SQLite per ogni richiesta interattiva** (`LastSeenAt`): traffico del pannello basso e guidato da una persona; accettabile. Le richieste non interattive non scrivono.
- **Login da rifare dopo l'aggiornamento**: i cookie emessi prima di questo piano non hanno il claim di sessione e vengono rifiutati una volta.
- **Riduzione di `Panel.InactivityMinutes`**: la pulizia usa la finestra corrente, quindi abbassarla chiude subito le sessioni più vecchie (comportamento voluto).
- **Corsa logout/connessione**: coperta da `_closedSessions` (5 min); oltre quel tempo resta la rivalidazione ogni 30 s.
- **Backup**: la tabella `PanelSessions` finisce nel backup del DB; non contiene segreti (il cookie è protetto con chiavi in `<dati>\keys\`, escluse dai backup).
- Nessun impatto su agente, shell o anticheat (solo server).

## 9. Fuori ambito

- Header di background e keep-alive lato client (piano **032**).
- Lockout per coppia operatore+IP (piano **031**, solo se approvato).
- CSP, audit dei `CommandResult` estranei, FakeAgent (piano **030**).
- Durata massima assoluta della sessione indipendente dall'attività (non richiesta dalla specifica).

## 10. Stato

`approvato` (2026-12-14). Risposte dell'utente alle domande del piano: Q54 = proposta consigliata (sessione registrata nel database e cancellata al logout).

`implementato` (2026-12-14, `server-engineer`). Tabella `PanelSessions` con migrazione `20261214182517_AddPanelSessions`; claim `panel_session_id`; validazione con una sola query sessione+operatore e scadenza autoritativa su `LastSeenAt`; richieste non interattive = header di background, `GET /api/media/*` e qualunque percorso sotto `/hubs/panel`; logout che cancella solo la propria sessione e chiude solo le connessioni di quel dispositivo (`CloseSession` + `_closedSessions` per 5 min); rotazione del timbro (ruolo, PIN, disabilitazione, `reset-pin`) che cancella tutte le sessioni dell'operatore; revalidator con pulizia delle sessioni scadute a ogni giro e motivi `session-revoked`/`inactivity-expired`. Test instabile reso deterministico con `WaitForPanelConnectionsAsync` (applicato anche a `PanelHubRealtimeTests.PanelConnectionRevalidator_ClosesHubConnectionWhenOperatorDisabledOrLoggedOut`): **50/50** esecuzioni consecutive verdi; suite completa verde, build senza warning.
Note di implementazione: `IPanelConnectionRegistry.Register` restituisce `bool` (`false` se la sessione era stata chiusa); il revalidator legge lo stato delle sessioni delle connessioni aperte **prima** della pulizia, così una connessione la cui sessione è appena scaduta si chiude con `inactivity-expired` e non con `session-revoked` (criterio 5). I test che contavano 5 migrazioni (`OperatorPersistenceTests`, `PreMigrationBackupTests`) ora ne contano 6.
File: `src/Underdome.Server/Persistence/Entities/PanelSession.cs`, `Persistence/Configurations/PanelSessionConfiguration.cs`, `Persistence/Migrations/20261214182517_AddPanelSessions*.cs`, `Persistence/Migrations/UnderdomeDbContextModelSnapshot.cs`, `Persistence/UnderdomeDbContext.cs`, `Panel/Auth/PanelAuthentication.cs`, `Panel/Auth/OperatorService.cs`, `Panel/Auth/AuthEndpoints.cs`, `Panel/Auth/PanelAuthLog.cs`, `Panel/Hubs/PanelConnectionRevalidator.cs`, `Panel/Hubs/PanelHub.cs`; test `tests/Underdome.Server.Tests/Panel/PanelSessionTests.cs` (nuovo), `PanelAuthTestHost.cs`, `QaPanelStationsHubTests.cs`, `PanelHubRealtimeTests.cs`, `QaPanelAuthTests.cs`, `OperatorPersistenceTests.cs`, `Persistence/PreMigrationBackupTests.cs`. Da aggiornare alla chiusura: `docs/04-progettazione-tecnica.md` (tabella `PanelSessions`, regola dei percorsi non interattivi).

`testato` (2026-12-14, qa-engineer) – esito: verificato. Scostamenti dell'implementatore (`Register` che restituisce `bool`; lettura dello stato delle sessioni prima della pulizia, così una sessione appena scaduta chiude con `inactivity-expired`; conteggio migrazioni 6) coerenti con SC-14 e con il criterio 5.

| Criterio | Test | Esito |
| --- | --- | --- |
| 1 – migrazione su DB nuovo e M3 | `PanelSessionTests.Migration_OnEmptyDatabase_…`, `Migration_FromM3Schema_AddsPanelSessionsWithoutDataLoss` | passato |
| 2 – riga + claim; cookie senza claim → 401 | `Login_CreatesSessionRowAndClaim_CookieWithoutSessionClaimGets401` | passato |
| 3 – cookie copiato prima del logout: 401 e hub rifiutato; riga cancellata; audit con `sessionId` | `Logout_RevokesCopiedCookie_ForApiAndHub_DeletesRowAndAuditsSessionId` | passato |
| 4 – logout di un dispositivo non tocca l'altro | `Logout_OnOneDevice_KeepsOtherDeviceSessionAndHubConnection` | passato |
| 5 – negotiate, upgrade WebSocket e background non rinnovano; scadenza con hub aperto | `NonInteractiveRequests_DoNotRenew_AndSessionExpiresWithOpenHub`; **nuovi** `QaPanelSessionHardeningTests.HubWebSocketUpgrade_AfterTimeAdvance_DoesNotUpdateLastSeenAt_AndSessionStillExpires` e `IsNonInteractiveRequest_FollowsPlan029Rules` (12 casi: `/hubs/panelx` e `/hubs/agent` restano interattivi, header diverso da `1` non vale, `POST /api/media` interattivo) | passato |
| 6 – richiesta interattiva aggiorna `LastSeenAt` e rinnova | `InteractiveRequest_UpdatesLastSeenAndRenewsCookie` + regressione `AuthEndpointsTests` | passato |
| 7 – pulizia senza connessioni; `session-revoked` | `Revalidator_DeletesExpiredRowsWithoutConnections_AndClosesRevokedSession` | passato |
| 8 – connessione completata dopo il logout chiusa | `Registry_RegisterAfterCloseSession_AbortsAndDoesNotRegister`, `Registry_CloseSession_ClosesOnlyThatSession` | passato |
| 9 – ruolo, PIN, disabilitazione, reset-pin cancellano le sessioni | `RoleChange_PinChange_Disable_AndResetPin_DeleteAllOperatorSessions` | passato |
| 10 – test hub stabile | `PanelHub_LogoutClosesImmediately_AndRoleChangeClosesOnRevalidation`: **50/50** esecuzioni consecutive (qa, 2026-12-14); `QaPanelStationsHubTests` + `PanelSessionTests` + `LoginSourceLockoutTests` + `QaPanelSessionHardeningTests` 10 cicli × 50 test: 500/500 | passato |
| 11 – niente cookie, PIN, CSRF in log e audit | `LoginHubLogout_NeverLogsCookieValueOrPin` | passato |

Da collaudare a mano (PC di sviluppo, poi tablet): login sul tablet e sul telefono con lo stesso operatore, "Blocca" sul tablet → il telefono resta collegato e in tempo reale; dopo `Panel.InactivityMinutes` senza tocchi, con FakeAgent che genera eventi, il pannello torna al login.

**Stato finale: `chiuso` (2026-12-14).** Verificato da `qa-engineer` e approvato da `security-reviewer` (2026-12-14). Collaudo inattività con `Panel.InactivityMinutes = 2` da eseguire con l'utente.

## Domande decise

| # | Domanda | Proposta consigliata | Alternative |
| --- | --- | --- | --- |
| Q54 | **Come invalidare la sessione al logout (rilievo m1).** Oggi il logout cancella solo il cookie nel browser: chi ne ha copiato il valore prima del logout può usarlo fino alla scadenza per inattività. | **Sessione registrata nel database e cancellata al logout** (par. 5.1–5.5): chiude solo il dispositivo che fa logout, sopravvive ai riavvii del server, rende autoritativa la scadenza per inattività e risolve anche la parte server di I1. Max può restare collegato sul telefono (D-24) mentre il tablet si blocca. | (a) **Ruotare il `SecurityStamp` al logout**: poche righe, ma il blocco (anche quello automatico per inattività sul tablet) disconnette l'operatore da **tutti** i dispositivi. (b) **Accettare il rischio** e documentarlo nelle decisioni: il cookie è `HttpOnly`, `Secure`, `SameSite=Strict`, quindi copiarlo richiede accesso al dispositivo. |
