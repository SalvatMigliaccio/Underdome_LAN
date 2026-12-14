# 031 – Blocco dei tentativi di login per coppia operatore + indirizzo IP (condizionato a Q57)

> **Piano condizionato (Q57 = B, si esegue).** Si esegue **solo** se l'utente sceglie l'opzione B della domanda **Q57** (in fondo). Con l'opzione A il piano si chiude come `annullato` e la sessione principale aggiunge una decisione in `docs/03-decisioni.md` che documenta il rischio accettato; non serve codice.

## 1. Obiettivo

Impedire che chiunque sia sulla rete della sala possa bloccare a turno gli operatori del pannello sbagliando apposta il PIN: i tentativi falliti si contano e si bloccano prima per **coppia operatore + IP di provenienza**; il blocco **globale** dell'operatore resta come rete di sicurezza contro gli attacchi distribuiti, con una soglia più alta.

## 2. Requisiti

- Milestone: **M3 – Pannello MVP**, rilievo **m2** della revisione finale `security-reviewer` di M2/M3.
- **SC-14** (login con PIN, protezione dai tentativi), **NF-04** (robustezza: il servizio del pannello non deve poter essere negato a Max dalla rete della sala), **PN-14** (ogni operatore con il proprio PIN), **NF-06** (audit dei blocchi), **NF-09** (soglie da configurazione).
- Modifica la semantica di **Q43** (piano 016: "lockout dopo 5 errori" per operatore) → richiede approvazione dell'utente.

## 3. Lato

**Server** (`src/Underdome.Server/Panel/Auth`; test in `tests/Underdome.Server.Tests`).

## 4. Implementatore

**`server-engineer`**. Dopo il piano **029** (stessi file: `OperatorService`, `AuthEndpoints`). Ordine completo nel piano 029, par. 4.

## 5. Progettazione

### 5.1 Opzioni (`Panel:Auth`, `PanelAuthOptions` + validatore)

- `MaxFailedAttempts` (oggi `5`) e `LockoutMinutesSteps` (oggi `[1, 5, 15, 60]`) **cambiano significato**: diventano soglia e passi del blocco **per coppia operatore + IP**. Valori invariati.
- Nuove chiavi per il blocco **globale** dell'operatore (colonne `FailedAttempts`/`LockedUntil` già esistenti):
  - `OperatorMaxFailedAttempts`: `20` (validazione: `> MaxFailedAttempts`);
  - `OperatorLockoutMinutesSteps`: `[5, 15, 60]` (validazione: non vuoto, tutti `>= 1`).
- `SourceTrackerMaxEntries`: `10000` (validazione `>= 100`), limite di memoria del contatore per coppia.
- Tutte in `appsettings.json`, nessun valore predefinito nel codice (NF-09).

### 5.2 Contatore per coppia (`Panel/Auth/LoginSourceTracker.cs`, singleton)

- Chiave: `(Guid OperatorId, string RemoteIp)`; IP normalizzato con `NetworkFormats.NormalizeIp` (IPv4 mappato in IPv6 → IPv4); IP assente → chiave `"unknown"`.
- Stato: `Failures`, `LockStep`, `LockedUntil`, `LastFailureAt`. Metodi: `TryGetLock(key, now) → int? retryAfterSeconds`, `RegisterFailure(key, now, options) → int? lockoutMinutes`, `Reset(key)`, `ResetOperator(operatorId)` (sblocco Admin o `reset-pin`).
- Il contatore di una coppia si azzera dopo 24 ore senza errori (costante interna) o su login riuscito da quella coppia.
- Oltre `SourceTrackerMaxEntries` si scartano le voci non bloccate con `LastFailureAt` più vecchio. Stato **solo in memoria**: un riavvio del server lo azzera (il blocco globale invece resta nel DB).
- Thread-safety: `ConcurrentDictionary` + `lock` sulla voce, come `AgentAlertRateLimiter`.

### 5.3 Flusso in `OperatorService.AuthenticateAsync` (dentro il lock per operatore già esistente)

1. Operatore inesistente o disabilitato → invariato (dummy verify, `401`).
2. Blocco globale attivo (`LockedUntil > now`) → `423` come oggi.
3. **Nuovo**: blocco della coppia attivo → `423` con `Retry-After` della coppia; audit `OperatorLoginFailed` con `reason = "source-locked"`; il PIN **non** viene verificato.
4. Verifica PIN.
5. PIN errato: `RegisterFailure` sulla coppia (eventuale blocco della coppia → audit **nuovo** `OperatorSourceLockedOut` con `{ remoteIp, failures, lockoutMinutes }` + log); inoltre `op.FailedAttempts++` e, se `>= OperatorMaxFailedAttempts`, blocco globale con i passi `OperatorLockoutMinutesSteps` (audit `OperatorLockedOut` come oggi). Risposta `401` uniforme.
6. PIN corretto: `Reset` della coppia, `FailedAttempts = 0`, `LockedUntil = null` (come oggi).
- Sblocco da Admin (`UpdateAsync` con `Unlock`) e `ResetPinByNameAsync`: anche `ResetOperator(operatorId)`.
- `AuditActions`: aggiungere `OperatorSourceLockedOut`.
- Il rate limit `panel-login` (10/min per IP, 30/min globale) resta invariato.

### 5.4 File da creare / modificare

- Creare: `Panel/Auth/LoginSourceTracker.cs`.
- Modificare: `Panel/Auth/PanelAuthOptions.cs`, `Panel/Auth/PanelAuthOptionsValidator.cs`, `Panel/Auth/OperatorService.cs`, `Panel/Auth/PanelAuthLog.cs`, `Panel/Auth/PanelAuthServiceCollectionExtensions.cs`, `Persistence/AuditActions.cs`, `appsettings.json`.
- Test: nuovo `tests/Underdome.Server.Tests/Panel/LoginSourceLockoutTests.cs`; aggiornare `AuthLockoutTests`/`QaPanelAuthTests` dove assumono il blocco globale dopo 5 errori.
- Alla chiusura la sessione principale aggiorna Q43 nel piano 016 (nota) e `docs/04-progettazione-tecnica.md`.

## 6. Criteri di accettazione

1. Dopo 5 PIN errati dallo **stesso IP** per un operatore, quell'IP riceve `423` con `Retry-After` (1 min, poi 5, 15, 60) mentre lo stesso operatore entra normalmente con il PIN giusto da un **altro IP**. [SC-14, NF-04]
2. Durante il blocco della coppia il PIN non viene verificato (anche se corretto → `423`). [SC-14]
3. Con 20 errori totali da IP diversi l'operatore viene bloccato globalmente (`423` da qualunque IP) con passi 5, 15, 60 minuti. [SC-14]
4. Login riuscito azzera il contatore della coppia e quello globale; sblocco Admin e `reset-pin` azzerano tutte le coppie dell'operatore. [SC-14, PN-14]
5. Ogni blocco di coppia produce l'audit `OperatorSourceLockedOut` con IP e durata; nessun PIN nei log o nell'audit. [NF-06, SC-13]
6. Il contatore non supera `SourceTrackerMaxEntries` voci. [NF-04]
7. Configurazione non valida (`OperatorMaxFailedAttempts <= MaxFailedAttempts`, passi vuoti) → avvio fermato con codice 3. [NF-09, D-30]
8. Rate limit di `/api/auth/login` e `/agent/enroll` invariati; suite completa verde. [SC-14, SC-13]

## 7. Casi di test

| Criterio | Tipo | Input | Atteso |
| --- | --- | --- | --- |
| 1 | xUnit `LoginSourceLockoutTests` (`FakeTimeProvider`; IP impostato con un middleware di test su `Connection.RemoteIpAddress`) | 5 errori da `192.168.1.50`; login corretto da `192.168.1.10`; avanzamento 61 s, 1 errore da `.50` | `.50` → `423` `Retry-After: 60`; `.10` → `200`; poi blocco 5 min per `.50`. Trait `SC-14` |
| 2 | xUnit | PIN corretto da `.50` durante il blocco | `423`, `VerifyPin` non chiamato (hasher finto che conta le chiamate). Trait `SC-14` |
| 3 | xUnit | 4 errori ciascuno da 5 IP diversi (20 totali) | Al 20° `FailedAttempts = 20`, `LockedUntil = now + 5 min`; `423` anche da un IP nuovo. Trait `SC-14` |
| 4 | xUnit | Login corretto dopo 3 errori; `UpdateAsync(Unlock)`; `ResetPinByNameAsync` | Contatori azzerati in tutti i casi. Trait `SC-14`, `PN-14` |
| 5 | xUnit (`FakeLogger` + DB) | Blocco di coppia | Audit `OperatorSourceLockedOut` con `remoteIp`, `lockoutMinutes`; nessun PIN. Trait `NF-06` |
| 6 | xUnit unitario `LoginSourceTracker` | `MaxEntries = 100`, 150 coppie con un errore | ≤ 100 voci, nessuna voce bloccata scartata. Trait `NF-04` |
| 7 | xUnit (validazione opzioni) | `OperatorMaxFailedAttempts = 5`; `OperatorLockoutMinutesSteps = []` | Validazione fallita, codice 3. Trait `NF-09` |
| 8 | xUnit (regressione) | Test esistenti rate limit login e enroll | Verdi. |

Casi obbligatori di `billing-rules`: non applicabili.

## 8. Vincoli e rischi

- **Cambio di IP**: chi controlla più indirizzi (Wi-Fi con IP scelti a mano) può aggirare il blocco per coppia; la rete di sicurezza è il blocco globale a 20 errori più il rate limit globale di 30 tentativi/minuto. Con PIN da 6–8 cifre un attacco completo resta nell'ordine delle settimane.
- **Stato in memoria**: un riavvio del server azzera i blocchi per coppia (non quello globale).
- **NAT/proxy**: in sala il tablet riceve gli IP reali dei dispositivi; in sviluppo (proxy Vite) tutto arriva da `127.0.0.1`, che resta una sola coppia.
- **Soluzione di fondo**: la segmentazione della rete (pannello raggiungibile solo dalla rete dello staff) è infrastruttura rimandata (D-16) e renderebbe questo piano meno importante.
- Nessun impatto su agente, shell o anticheat.

## 9. Fuori ambito

- Rendere non anonimo `GET /api/auth/operators` (Q45 resta: selezione a un tocco sul tablet).
- Filtri di rete o whitelist di IP per il pannello (D-16).
- CAPTCHA o ritardi progressivi per richiesta.

## 10. Stato

`approvato` (2026-12-14). Risposte dell'utente alle domande del piano: Q57 = opzione B (blocco per coppia operatore + IP: 5 errori per dispositivo, 20 complessivi per il blocco globale). Il piano si esegue.

`implementato` (2026-12-14, `server-engineer`). **Decisione dell'utente sul criterio 4 (opzione A, 2026-12-14):** `admin reset-pin` gira in un processo separato (`AdminHost`) e non raggiunge la memoria del server. Per questo `LoginSourceTracker` ricorda l'ultimo `SecurityStamp` visto per operatore (`ObserveSecurityStamp`, chiamato da `OperatorService.AuthenticateAsync` a ogni tentativo, dentro il lock per operatore). Se il timbro letto dal database è cambiato (reset-pin da CLI, cambio PIN o ruolo, disabilitazione), si azzerano subito tutte le coppie operatore + IP di quell'operatore. `ResetOperator` resta per lo sblocco Admin e per `ResetPinByNameAsync` nello stesso processo. Test: `LoginSourceLockoutTests.SecurityStampChangedOutOfProcess_UnlocksSourceImmediately` e `Tracker_ObserveSecurityStamp_ResetsOnlyOnChange`. `AdminCliOperatorTests.CreateOperator_ResetPin_Operators_EndToEndWithHttpLogin`, non modificato, è tornato verde. Build senza warning, suite completa verde.
Fatto: opzioni `OperatorMaxFailedAttempts` (20), `OperatorLockoutMinutesSteps` ([5, 15, 60]), `SourceTrackerMaxEntries` (10000) in `appsettings.json` con validazione; `LoginSourceTracker` (singleton, chiave operatore + IP normalizzato o `unknown`, oblio dopo 24 h, limite di voci senza scartare voci bloccate; se la memoria è piena di voci bloccate la nuova sorgente non viene tracciata e resta il blocco globale); flusso di `AuthenticateAsync` del par. 5.3 (blocco di coppia → `423` senza verificare il PIN, audit `OperatorLoginFailed` con `reason = "source-locked"`; errore → contatore di coppia + globale, audit `OperatorSourceLockedOut` con `remoteIp`, `failures`, `lockoutMinutes` ed EventId 1415/1416); `AuditActions.OperatorSourceLockedOut`. Test aggiornati dove assumevano il blocco globale a 5 errori (`AuthLockoutTests`) e configurazione in memoria completata (`PanelAuthStartupTests`).
File: `src/Underdome.Server/Panel/Auth/LoginSourceTracker.cs` (nuovo), `Panel/Auth/PanelAuthOptions.cs`, `Panel/Auth/PanelAuthOptionsValidator.cs`, `Panel/Auth/OperatorService.cs`, `Panel/Auth/PanelAuthLog.cs`, `Panel/Auth/PanelAuthServiceCollectionExtensions.cs`, `Persistence/AuditActions.cs`, `appsettings.json`; test `tests/Underdome.Server.Tests/Panel/LoginSourceLockoutTests.cs` (nuovo), `AuthLockoutTests.cs`, `PanelAuthStartupTests.cs`.

`testato` (2026-12-14, qa-engineer) – esito: verificato. La soluzione del criterio 4 (opzione A: azzeramento delle coppie quando cambia il `SecurityStamp` letto dal database) è coerente con SC-14/PN-14: `admin reset-pin` da CLI ruota il timbro e il primo tentativo successivo sblocca tutte le coppie; il blocco globale resta nel database. Lo scostamento "memoria piena di voci bloccate → nuova sorgente non tracciata, resta il blocco globale" rispetta il criterio 6 e NF-04.

| Criterio | Test | Esito |
| --- | --- | --- |
| 1 – 5 errori da un IP: `423` con `Retry-After` 60, poi 300; altro IP entra | `LoginSourceLockoutTests.FiveErrorsFromOneIp_LockOnlyThatIp_OtherIpLogsIn_ThenStepsGrow` (anche IPv4 mappato in IPv6) | passato |
| 2 – durante il blocco il PIN non è verificato | `DuringSourceLock_CorrectPinIsNotVerified` (hasher che conta le chiamate, audit `source-locked`) | passato |
| 3 – 20 errori da IP diversi → blocco globale 5/15/60 | `TwentyErrorsFromDifferentIps_LockOperatorGlobally_WithSteps5_15_60` | passato |
| 4 – login riuscito, sblocco Admin, reset-pin azzerano | `Success_AdminUnlock_AndResetPin_ResetCounters`, `SecurityStampChangedOutOfProcess_UnlocksSourceImmediately`, `Tracker_ObserveSecurityStamp_ResetsOnlyOnChange`, `AdminCliOperatorTests.CreateOperator_ResetPin_Operators_EndToEndWithHttpLogin` | passato |
| 5 – audit `OperatorSourceLockedOut` con IP e durata, nessun PIN | `SourceLock_WritesAuditWithIpAndDuration_NeverPin` | passato |
| 6 – al massimo `SourceTrackerMaxEntries` voci | `Tracker_NeverExceedsMaxEntries_AndNeverEvictsLockedEntries`, `Tracker_ForgetsFailuresAfter24HoursWithoutErrors` | passato |
| 7 – configurazione non valida → codice 3 | `InvalidSourceLockoutConfiguration_FailsStartupWithEventId1002` (×3), `Validator_EmptyOperatorSteps_Fails` | passato |
| 8 – rate limit login/enroll invariati, suite verde | test esistenti di rate limit verdi; `ci.ps1` (2026-12-14); `LoginSourceLockoutTests` 10 cicli consecutivi verdi | passato |

Osservazione non bloccante (`server-engineer`): `LoginSourceTracker.SourceEntry.LockStep` (`src/Underdome.Server/Panel/Auth/LoginSourceTracker.cs:91,105,199`) viene scritto ma mai letto (il passo si ricava da `Failures - MaxFailedAttempts`); si può togliere.

Da collaudare a mano (PC di sviluppo, rete locale): 5 PIN errati dal telefono → il telefono riceve "riprova tra 1 minuto", il tablet entra subito con il PIN giusto; `admin reset-pin` sul tablet sblocca il telefono al tentativo successivo.

`implementato` – rilavorazione 2026-12-14 (`server-engineer`, osservazioni di security-reviewer e qa-engineer):
- IPv6 → prefisso /64 come sorgente (SC-14, NF-04): `LoginSourceKey.Create` usa `LoginSourceKey.NormalizeSource` (IPv4 e IPv4 mappati restano IPv4; IPv6 → `xxxx:xxxx:xxxx:xxxx::/64`, scope id scartato; assente → `unknown`). `AuthEndpoints` invariato: passa ancora l'IP normalizzato con `NetworkFormats.NormalizeIp`, la riduzione a /64 avviene nella chiave.
- `EvictOldestUnlocked`: ricontrolla `LockedUntil` sotto `lock(entry)` prima di rimuovere e usa `TryRemove(KeyValuePair)` per togliere solo la voce attesa; se un candidato nel frattempo è stato bloccato passa al successivo (NF-04).
- `OperatorService.AuthenticateAsync`: la chiave di sorgente si ricava prima del ramo "operatore inesistente o disabilitato"; audit e log di tutti i percorsi di errore (operatore inesistente/disabilitato, blocco globale, PIN errato, blocco di coppia) usano `sourceKey.RemoteIp` (NF-06). Il login riuscito registra ancora l'IP completo. PIN mai nei log.
- `SourceEntry.LockStep` rimosso: era scritto ma mai letto (il passo si ricava da `Failures - MaxFailedAttempts`), quindi il par. 5.2 va letto senza quel campo.
- Test nuovi in `LoginSourceLockoutTests`: `SourceKey_Ipv6UsesSlash64Prefix_Ipv4AndMappedStayIpv4` (×7), `Ipv6RotatingAddressesInSameSlash64_ShareOneSourceLock_OtherPrefixLogsIn`, `UnknownOperatorAndGenericFailure_AuditAndLogUseNormalizedSource_NeverPin`, `Tracker_Eviction_SkipsEntriesLockedAfterExpiry_AndKeepsLimit`. La corsa fra scarto e blocco concorrente non ha un test deterministico (servirebbe un punto di aggancio nel codice di produzione).

`testato` – rilavorazione 2026-12-14 (qa-engineer) – esito: verificato. Controllati i 4 punti (chiave /64, scarto con ricontrollo sotto lock e `TryRemove(KeyValuePair)`, sorgente normalizzata in audit e log senza PIN, rimozione di `LockStep`). Test aggiunti in `LoginSourceLockoutTests`: `SourceKey_LinkLocalScopeIdAndTextVariants_NormalizeToSamePrefix` (×8: link-local con scope id, maiuscole, forma estesa, `::1`, IPv4 mappato, spazi), `SourceKey_LinkLocalWithDifferentScopeIdsAndHosts_IsOneSource_OtherOperatorIsNot`, `Tracker_SourceSteps_1_5_15_60_ThenStay60_AndRestartAfter24HoursWithoutErrors` (regressione dopo la rimozione di `LockStep`), `SourceLockSteps_OverHttp_RetryAfter_60_300_900_3600_ForIpv6Source`. `LoginSourceLockoutTests` ripetuta 10 volte: 34/34 ogni volta. `ci.ps1` verde: .NET 1712 passati / 0 falliti / 0 saltati, Vitest 277 / 0 / 0, Pester 124 / 0 / 0, 0 avvisi. La corsa scarto/blocco concorrente resta coperta solo da revisione del codice. Resta da collaudare a mano quanto indicato sopra.

**Stato finale: `chiuso` (2026-12-14).** Verificato da `qa-engineer` (anche dopo la rilavorazione: IPv6 /64) e approvato da `security-reviewer` (2026-12-14). Collaudo blocco dal telefono (anche IPv6) da eseguire con l'utente.

## Domande decise

| # | Domanda | Proposta consigliata | Alternative |
| --- | --- | --- | --- |
| Q57 | **Blocco degli operatori sfruttabile dalla rete (rilievo m2).** La schermata di login mostra a chiunque sia sulla rete della sala l'elenco degli operatori (Q45), e dopo 5 PIN sbagliati l'operatore viene bloccato per tutti. Un cliente col telefono sul Wi-Fi della sala potrebbe quindi bloccare Max per 1, 5, 15, poi 60 minuti alla volta, senza conoscere alcun PIN. Come procedere? | **B – Contare gli errori per coppia operatore + IP** (questo piano): dopo 5 errori si blocca solo il dispositivo che sbaglia; l'operatore viene bloccato per tutti solo dopo 20 errori complessivi da più dispositivi. Motivo: finché la rete della sala non è separata (D-16, rimandata) non sappiamo se i telefoni dei clienti raggiungono il tablet, e un blocco di Max durante l'apertura ferma la sala; il costo è un piano piccolo, solo lato server. | **A – Accettare il rischio e documentarlo** in `docs/03-decisioni.md` (nuova decisione): nessun codice; Max sblocca gli operatori dal pannello (serve un secondo Admin collegato) o con `admin reset-pin` sul tablet. Ragionevole se i clienti **non** sono sulla stessa rete del tablet. **C – Togliere l'elenco anonimo degli operatori** (login con nome digitato): non risolve (i nomi si indovinano) e peggiora l'uso touch; sconsigliata. |
