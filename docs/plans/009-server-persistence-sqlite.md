# 009 – Persistenza: EF Core + SQLite, migrazioni, seed

## 1. Obiettivo

Dare al server il database locale `underdome.db` (SQLite, WAL) con le tabelle di §2 che servono alla M2, la prima migrazione versionata, l'applicazione delle migrazioni all'avvio con copia di sicurezza, i dati iniziali da file (11 postazioni, tariffe, impostazioni) e le garanzie di sola aggiunta per eventi e registro.

## 2. Requisiti

- Milestone: **M2**, casella "Servizio Windows ASP.NET Core con SQLite e migrazioni (SV-01, SV-02)" (parte database).
- **SV-02** (unica fonte di verità, database locale), **CV-01** e **NF-06** (eventi e registro mai modificati né cancellati), **TR-01**/**D-23** (snapshot nella sessione, tariffe nel tempo), **TR-04** (idempotenza: chiavi e indici), **NF-04** (WAL, durabilità), **NF-09**/**D-01** (postazioni, tariffe e impostazioni come dati, non costanti).

## 3. Lato

**Server** (`src/Underdome.Server/Persistence`, `tests/Underdome.Server.Tests`).

## 4. Implementatore

**`server-engineer`**. Dipende da **005** (`SessionEventType`), **006** (`StationState`, `ActorType`), **007** (`DataPaths`, fabbrica di test). Può procedere in parallelo con 008.

## 5. Progettazione

### 5.1 Pacchetti e strumenti (Q01)

`Microsoft.EntityFrameworkCore.Sqlite` (Server), `Microsoft.EntityFrameworkCore.Design` (Server, `PrivateAssets=all`), strumento locale `dotnet-ef` in `.config/dotnet-tools.json` con la stessa versione. Lock file rigenerati (`dotnet restore --force-evaluate`), restore `--locked-mode` invariato.

### 5.2 Configurazione

`Storage:DatabaseFile` = `db\\underdome.db` (relativo a `Storage:DataDirectory`), `Storage:SeedFile` = `seed.json` (relativo alla cartella dell'eseguibile), `Backup:LocalDirectory` = `backups` (relativo a `Storage:DataDirectory`; definita qui per la copia prima delle migrazioni, riusata dal piano 015). Stringa di connessione costruita da `DataPaths` (`Data Source=<percorso>;Foreign Keys=True;Pooling=True`), mai scritta nel codice né in `ConnectionStrings`.

### 5.3 Modello (tabelle M2)

Entità in `Persistence/Entities/` (classi di persistenza del server, non tipi del dominio). `UnderdomeDbContext` in `Persistence/UnderdomeDbContext.cs`, configurazioni `IEntityTypeConfiguration<T>` in `Persistence/Configurations/`.

| Tabella | Colonne (da §2, aggiunte in **grassetto**) | Indici e vincoli |
| --- | --- | --- |
| `Settings` | `Key` PK, `Value`, `UpdatedAt`, `UpdatedBy?` | — |
| `StationProfiles` | `Id`, `Name`, `OverlayCombo`, `ExcludedInputDevicesJson` | `Name` unico |
| `Stations` | `Id`, `Number`, `DisplayName`, `ProfileId`, `MacAddress?`, `LastIp?`, `AgentTokenHash?`, `TokenIssuedAt?`, **`EnrollmentCodeHash?`**, **`EnrollmentCodeExpiresAt?`**, **`LastAgentSequence`** (default 0), `IsEnabled`, `CurrentState`, `StateVersion` (token di concorrenza), `LastSeenAt?`, `AgentVersion?` | `Number` unico; `AgentTokenHash` unico (filtrato non nullo); `EnrollmentCodeHash` unico (filtrato) |
| `StationRates` | `Id`, `StationId`, `CentsPerHour`, `EffectiveFrom`, `CreatedBy?` | (`StationId`, `EffectiveFrom`) unico |
| `WakeSchedules` | `Id`, `StationIdsJson`, `LocalTime` (`TimeOnly` come testo `HH:mm`), `DaysOfWeek` (flag intero), `IsEnabled`, `ThenMaintenance`, **`LastFiredAt?`** | — |
| `StationStateEvents` | `Id`, `StationId`, `FromState`, `ToState`, `Trigger`, `OccurredAt`, `ActorType`, `ActorId?`, `Reason?` | (`StationId`, `OccurredAt`) |
| `AccessRequests` | `Id`, `StationId`, `RequestedAt`, `ExpiresAt`, `Status`, `HandledBy?`, `HandledAt?`, `SessionId?` | unico (`StationId`) filtrato `Status = 'Pending'` (una sola richiesta in attesa per postazione); (`Status`, `ExpiresAt`) |
| `Commands` | `Id`, `StationId`, `Type`, `PayloadJson?`, `IssuedAt`, `ExpiresAt`, `IssuedBy?`, `Status`, `CompletedAt?`, `ErrorCode?` | (`StationId`, `Status`); (`Status`, `ExpiresAt`) |
| `Alerts` | `Id`, `StationId?`, `SessionId?`, `Type`, `CreatedAt`, `AcknowledgedBy?`, `AcknowledgedAt?`, `DetailsJson?` | (`AcknowledgedAt`, `CreatedAt`) |
| `Sessions` | `Id`, `StationId`, `OpenedAt`, `OpenedVia`, `OpenedBy?`, `RateCentsPerHourSnapshot`, `MinimumMinutesSnapshot`, `Status`, `ClosedAt?`, `AmountCents?`, `PaymentStatus`, `PaidAt?`, `PaidBy?` | unico (`StationId`) filtrato `Status = 'Open'` (una sola sessione aperta per postazione) |
| `SessionEvents` | `Id` PK (generato da chi crea l'evento), `SessionId`, `StationId`, `Type`, `OccurredAt`, `Source`, `AgentSequence?`, `ActorId?`, `PayloadJson?`, `RecordedAt` | unico (`StationId`, `AgentSequence`) filtrato non nullo; (`SessionId`, `OccurredAt`) |
| `AuditEntries` | `Id`, `OccurredAt`, `ActorType`, `ActorId?`, `Action`, `TargetType?`, `TargetId?`, `DetailsJson?` | (`OccurredAt`) |

Rimandate a M3: `Operator`, `CatalogItem`, `CatalogAssignment`, `StationInstalledItem`, `MediaFile` (con le loro migrazioni). Le colonne `*By`/`ActorId` sono `Guid?` senza chiave esterna verso `Operator` (si aggiunge in M3 se serve).

Enum (`Status`, `Type`, `ActorType`, `CurrentState`, …) salvati come **testo** (`HasConversion<string>()`): leggibili nel file e stabili se si aggiungono valori. Tipi dei comandi, degli avvisi e degli stati di comando/richiesta/sessione: enum in `Persistence/Entities/Enums.cs` con i valori di §2 più i tipi di avviso `StationOffline`, `WakeFailed`, `CleanupFailed`, `StaffCall`, `SessionGap`, `SessionHourly`, `ClockSkew`, `EventAfterClose`, `BackupFailed`, `BackupDestinationMissing`, `CertificateExpiring`, `AgentError` (Q03).

**Orari**: convenzione globale (`ConfigureConventions`) che salva ogni `DateTimeOffset` come `long` = tick UTC; un valore con offset ≠ 0 viene convertito in UTC prima del salvataggio. Così ordinamenti e confronti funzionano in SQL (SQLite non sa ordinare `DateTimeOffset` come testo con offset).

**Identificatori**: `Guid.CreateVersion7()` per tutte le chiavi generate dal server.

**`PayloadJson`/`DetailsJson`**: serializzati con `System.Text.Json` e opzioni condivise (`Persistence/JsonDefaults.cs`); mai PIN, token, codici o credenziali (§2).

### 5.4 Sola aggiunta (CV-01, NF-06)

- **Intercettore** `Persistence/AppendOnlyInterceptor.cs` (`SaveChangesInterceptor`): se in `ChangeTracker` c'è un `SessionEvent`, `StationStateEvent` o `AuditEntry` in stato `Modified` o `Deleted`, lancia `InvalidOperationException` prima del salvataggio.
- **Trigger SQLite** nella migrazione iniziale (`migrationBuilder.Sql`): `BEFORE UPDATE` e `BEFORE DELETE` su `SessionEvents`, `StationStateEvents`, `AuditEntries` con `SELECT RAISE(ABORT, 'append-only')`. Proteggono anche da SQL scritto a mano.

### 5.5 Avvio del database

`Persistence/DatabaseInitializer.cs`, chiamato da `Program.cs` dopo `Build()` e dopo `DataPaths.EnsureCreated()`, prima di `RunAsync` (`await app.InitializeUnderdomeDatabaseAsync()`):

1. crea la cartella del database;
2. se il file esiste e ci sono migrazioni in sospeso: copia di sicurezza con `VACUUM INTO` (parametro, non stringa concatenata) in `<Backup:LocalDirectory>\pre-migration-<UltimaMigrazioneApplicata>-<yyyyMMddHHmmss>.db` (Q19);
3. `Database.MigrateAsync()` — **mai** `EnsureCreated`;
4. `PRAGMA journal_mode=WAL;` (persistente nel file) e, per ogni connessione, `PRAGMA synchronous=FULL;` tramite un `DbConnectionInterceptor` (durabilità del conto anche con mancanza di corrente, NF-04);
5. seed (5.6) se la tabella `Stations` è vuota;
6. qualunque errore → eccezione → `HostRunner` registra `Critical` ed esce con codice 3: il server **non parte** con un database non aggiornato.

### 5.6 Dati iniziali da file (Q20)

`src/Underdome.Server/seed.json` (versionato, copiato nell'output; nessun segreto), letto da `Persistence/Seed/SeedLoader.cs` e validato (almeno una postazione, numeri unici, ogni postazione con profilo esistente e tariffa ≥ 0, chiavi obbligatorie presenti):

```json
{
  "profiles": [
    { "name": "Normale",    "overlayCombo": "Select+Start", "excludedInputDevices": [] },
    { "name": "Simulatore", "overlayCombo": "Select+Start", "excludedInputDevices": [] }
  ],
  "stations": [
    { "number": 1,  "displayName": "Postazione 1",  "profile": "Normale",    "centsPerHour": 300 },
    "… da 2 a 10 uguali …",
    { "number": 11, "displayName": "Postazione 11", "profile": "Simulatore", "centsPerHour": 400 }
  ],
  "settings": {
    "Billing.MinimumMinutes": "30",
    "AccessRequest.TimeoutSeconds": "300",
    "Panel.InactivityMinutes": "15",
    "Alerts.SessionHourly": "true",
    "Wake.TimeoutSeconds": "180",
    "CatalogVersion": "0"
  }
}
```

Le postazioni partono in `CurrentState = Off`, `IsEnabled = true`, `StateVersion = 0`; le tariffe con `EffectiveFrom` = ora del seed. Il seed scrive un `AuditEntry` `SeedApplied` (`ActorType = System`). Il seed **non** si riapplica se esiste almeno una postazione: dopo il primo avvio la configurazione si cambia dal pannello (M3).

### 5.7 Accesso alle impostazioni

`Persistence/SettingsStore.cs` (`ISettingsStore`): `Task<int> GetIntAsync(string key)`, `GetBoolAsync`, `GetStringAsync`; chiave mancante o valore non convertibile → `InvalidOperationException` con il nome della chiave (nessun default nel codice, NF-09). Nomi delle chiavi come costanti in `Persistence/SettingKeys.cs` (nomi, non valori).

### 5.8 Avvisi e registro

`Persistence/AlertWriter.cs` (`IAlertWriter.RaiseAsync(type, stationId?, sessionId?, details)`) e `Persistence/AuditWriter.cs` (`IAuditWriter.WriteAsync(actor, action, targetType?, targetId?, details?)`), usati dai piani successivi. `CertificateExpiryMonitor` (piano 008) da qui crea anche l'avviso `CertificateExpiring`.

### 5.9 Supporto ai test

`UnderdomeServerFactory` (piano 007) usa il database nella propria cartella temporanea; `tests/Underdome.Server.Tests/Support/TestDatabase.cs` crea un `UnderdomeDbContext` su file temporaneo con migrazioni applicate, per i test dei servizi senza host. Niente provider in memoria di EF (non rispetta vincoli e trigger).

## 6. Criteri di accettazione

1. La migrazione iniziale crea tutte le tabelle di 5.3; il modello non ha modifiche in sospeso (`Database.HasPendingModelChanges()` = false). [SV-02]
2. All'avvio su cartella vuota il database viene creato con le migrazioni (mai `EnsureCreated`), in modalità WAL. [SV-02, NF-04]
3. Il seed crea 11 postazioni (1–10 `Normale` a 300 c/h, 11 `Simulatore` a 400 c/h), 2 profili e le impostazioni di 5.6, una volta sola. [NF-09, D-01, D-06]
4. Numero di postazioni, tariffe e minimo non compaiono come costanti nel codice C#. [NF-09]
5. Modifica o cancellazione di `SessionEvents`, `StationStateEvents`, `AuditEntries` fallisce sia tramite EF sia con SQL diretto. [CV-01, NF-06]
6. Due sessioni aperte o due richieste in attesa sulla stessa postazione sono rifiutate dal database; due `SessionEvent` con lo stesso `Id` o con la stessa (`StationId`, `AgentSequence`) anche. [TR-04, TR-02]
7. I `DateTimeOffset` tornano uguali (in UTC) e si ordinano correttamente in SQL. [TR-04]
8. Con migrazioni in sospeso su un database esistente si crea prima la copia `pre-migration-…`; una migrazione che fallisce impedisce l'avvio (codice 3). [SV-02, NF-04]
9. `ISettingsStore` con chiave mancante lancia un'eccezione che nomina la chiave. [NF-09]
10. Nessuna stringa di connessione o percorso nel codice. [NF-09]

## 7. Casi di test

| Criterio | Tipo | Input | Atteso |
| --- | --- | --- | --- |
| 1 | xUnit `MigrationTests` | `TestDatabase` | tabelle presenti (`sqlite_master`); `HasPendingModelChanges()` false. Trait `SV-02` |
| 2 | xUnit | `UnderdomeServerFactory` su cartella vuota; `PRAGMA journal_mode` | file creato; `wal`; `__EFMigrationsHistory` con la migrazione iniziale. Trait `SV-02`, `NF-04` |
| 3 | xUnit `SeedTests` | avvio, poi secondo avvio sulla stessa cartella | 11 postazioni, tariffe come attese, impostazioni presenti; al secondo avvio nessun duplicato, un solo `SeedApplied`. Trait `NF-09`, `D-06` |
| 3 bis | xUnit | `seed.json` non valido (numeri ripetuti; profilo inesistente; nessuna postazione) | avvio rifiutato con messaggio che indica l'errore. Trait `NF-09` |
| 4 | Ispezione (qa) | `Grep` di `300`, `400`, `= 11`, `30` nei `.cs` di `src/Underdome.Server` | nessuna costante di configurazione |
| 5 | xUnit `AppendOnlyTests` | modifica di un `SessionEvent` via EF; `UPDATE SessionEvents …` e `DELETE FROM AuditEntries` via `ExecuteSqlRawAsync` | `InvalidOperationException`; `SqliteException` con `append-only`. Trait `CV-01`, `NF-06` |
| 6 | xUnit `ConstraintTests` | due `Sessions` `Open` sulla stessa postazione; due `AccessRequests` `Pending`; `SessionEvent` con `Id` ripetuto; stessa (`StationId`, `AgentSequence`) | `DbUpdateException`. Trait `TR-04` |
| 7 | xUnit | salvataggio di orari con offset `+01:00` e UTC, query `OrderBy(OccurredAt)` | valori uguali in UTC, ordine corretto. Trait `TR-04` |
| 8 | xUnit | database creato con la migrazione iniziale e una seconda migrazione di test applicata tramite `IMigrator` in un contesto di test; file corrotto (byte casuali) | copia `pre-migration-*` presente; con file corrotto avvio rifiutato. Trait `SV-02` |
| 9 | xUnit | `GetIntAsync("Nope")` | eccezione con `Nope`. Trait `NF-09` |
| 10 | Ispezione (qa) | `Grep "Data Source"` nei `.cs` | solo in `DataPaths`/costruzione da configurazione |

Casi obbligatori di `billing-rules`: non applicabili qui (lo snapshot si prova nel piano 012).

## 8. Vincoli e rischi

- **Durabilità**: `synchronous=FULL` costa qualche millisecondo per transazione: trascurabile con 11 postazioni.
- **SQLite e concorrenza**: un solo scrittore alla volta; i servizi usano transazioni brevi. La CLI di amministrazione (piano 010) scrive sullo stesso file mentre il servizio gira: WAL lo consente.
- **Trigger "solo aggiunta"**: NF-06 chiede di conservare almeno 12 mesi; un'eventuale pulizia futura richiederà una migrazione che li rimuova consapevolmente.
- **Seed versionato**: contiene solo dati di configurazione pubblici (numeri, tariffe), nessun segreto.
- Nessun impatto su anticheat.

## 9. Fuori ambito

- Tabelle di catalogo, operatori, media (M3) e di Fase 2.
- Servizi che usano le tabelle (010–015), backup giornaliero (015).
- Modifica di tariffe e impostazioni dal pannello (M3).

## 10. Stato

`approvato` (2026-12-10). L'utente ha approvato in blocco tutte le proposte delle domande aperte (Q01–Q35), comprese le correzioni alla progettazione Q06 (`AgentRestarted`, D-26), Q28 (`BeginCleanup`, D-27) e Q26 (`Lock`, D-28).

**`implementato, in attesa di qa-engineer`** (2026-12-10, `server-engineer`). Codice in `src/Underdome.Server/Persistence/` (migrazione `20261210103250_InitialCreate` con i trigger "append-only"), `src/Underdome.Server/seed.json`, una riga in `Program.cs` (`AddUnderdomePersistence`); test in `tests/Underdome.Server.Tests/Persistence/` e `Support/TestDatabase.cs`, `TestData.cs`, `FixedTimeProvider.cs`. Pacchetti (Q01): `Microsoft.EntityFrameworkCore.Sqlite` e `.Design` 10.0.16, strumento locale `dotnet-ef` 10.0.16 in `.config/dotnet-tools.json`; lock file rigenerati. Scostamenti dalla progettazione:
- 5.5: l'inizializzazione non è chiamata da `Program.cs` (`InitializeUnderdomeDatabaseAsync`) ma da `DatabaseInitializer` (`IHostedLifecycleService.StartingAsync`), registrato dopo `DataDirectoryInitializer` del piano 007: gira dopo la validazione delle opzioni e la creazione della cartella dati, prima che Kestrel apra la porta, e i suoi errori passano da `HostRunner`.
- 5.5 punto 6: `HostRunner` (007) restituisce 3 solo per `OptionsValidationException` e 1 per ogni altra eccezione. Per avere il codice 3 senza modificare il 007, `DatabaseInitializer` registra l'errore (`Error`, `EventId 1020 DatabaseInitializationFailed`, con l'eccezione) e rilancia una `OptionsValidationException` con messaggio "SV-02: database non inizializzato …"; `HostRunner` scrive il `Critical 1002` ed esce con 3. Alternativa più pulita da decidere: `HostRunner` che rispetta un codice impostato in `HostExitState` anche per le eccezioni (modifica al 007).
- 5.2: chiavi lette da classi nuove (`DatabaseOptions` sulla sezione `Storage`, `BackupOptions` sulla sezione `Backup`) invece di estendere `StorageOptions`; la stringa di connessione è costruita da `DatabaseLocation.BuildConnectionString` (`SqliteConnectionStringBuilder`, nessun letterale) e non da `DataPaths`, per non toccare il 007.
- 5.9: `UnderdomeServerFactory` non è cambiata: `DatabaseInitializer` svuota il pool delle connessioni SQLite in `StoppedAsync` e quando l'avvio fallisce, così la cartella temporanea si cancella.
- 7, criterio 8: la "seconda migrazione di test" è sostituita da due casi equivalenti: database esistente senza migrazioni applicate (copia `pre-migration-none-…` con i dati di prima, poi migrazione) e database migrato con la cronologia svuotata (la migrazione fallisce, avvio rifiutato con 1002/codice 3, copia presente). Più un file corrotto (fabbrica e `HostRunner` diretto: codice 3).
- `CommandType` è definito in `Persistence/Entities/Enums.cs` come chiede 5.3; il piano 010 lo definisce anche in `Contracts`: essendo salvato come testo, 010 può sostituirlo con quello dei contratti senza migrazioni di dati.
- `Migrations/.editorconfig` con `generated_code = true`: le migrazioni generate non rispettano gli analizzatori (CA1861, IDE0161) che con `TreatWarningsAsErrors` romperebbero la build.

**`testato`** (2026-12-10, `qa-engineer`). Esito: **verificato** per tutti i criteri 1–10 (nessuno da collaudare sul tablet in questo piano, salvo la durata reale di WAL/`synchronous=FULL` con mancanza di corrente, che resta nei collaudi di NF-04).
- Migrazione `InitialCreate` confrontata con §2 e 5.3: 12 tabelle con le colonne aggiunte (`EnrollmentCodeHash`, `EnrollmentCodeExpiresAt`, `LastAgentSequence` default 0, `LastFiredAt`), indici unici filtrati `IX_Sessions_StationId_Open` (`"Status" = 'Open'`), `IX_AccessRequests_StationId_Pending` (`"Status" = 'Pending'`), `IX_SessionEvents_StationId_AgentSequence` (non nullo), `AgentTokenHash`/`EnrollmentCodeHash` filtrati, `Number`, `Name`, (`StationId`,`EffectiveFrom`) unici; 6 trigger `append-only` su `SessionEvents`, `StationStateEvents`, `AuditEntries`. Nessun `HasData`/`InsertData`.
- Ispezioni: criterio 4, nessuna costante `300`, `400`, `30`, `11`, `15`, `180` nei `.cs` del server fuori dalle migrazioni (valori solo in `seed.json`); criterio 10, nessun `Data Source`/`ConnectionStrings`/`EnsureCreated()` nel codice; la stringa nasce solo da `DatabaseLocation.BuildConnectionString` (`SqliteConnectionStringBuilder`).
- Test aggiunti da qa (15, `tests/Underdome.Server.Tests/Persistence/QaPersistenceTests.cs`): cancellazione EF di `SessionEvent` e modifica EF di `AuditEntry`; `ExecuteUpdate`/`ExecuteDelete` in blocco sulle tre tabelle (saltano l'intercettore, li fermano i trigger); forma SQL degli indici unici filtrati (5) e non filtrati (3); stessa `AgentSequence` e sessioni aperte su postazioni diverse accettate; `HostRunner` con migrazione fallita → codice 3 con log 1020 + 1002 e copia `pre-migration-none-*`; seed non valido non lascia dati parziali e il seed valido successivo si applica una volta.
- Prove negative con ripristino verificato SHA-256: `throw;` al posto della `OptionsValidationException` in `DatabaseInitializer` → 10 test rossi (codice 1 invece di 3); trigger `BEFORE UPDATE` neutralizzati → 4 test rossi. File ripristinati identici.
- Suite: `./scripts/test.ps1` verde prima dei test qa (Domain 654, Agent 2, Server 118, web 13+3+4, Pester 52, 0 falliti, 0 saltati). Dopo, le esecuzioni complete sono bloccate dal piano 008 in corso (prima errori CA1873 in `Tls/ServerCertificateProvider.cs`, poi 9 test di `Hosting`/`HealthEndpoint` rossi per `Tls:SubjectAlternativeNames`): nessun test di `Persistence` fallito. Da rieseguire a 008 chiuso.
- Stabilità: test del server eseguiti 10 volte di fila, 133/133 a ogni giro; `%TEMP%\underdome-tests` vuota alla fine; nessuna cartella in `%LOCALAPPDATA%\Underdome` o `C:\ProgramData\Underdome`.
- Scostamenti: tutti coerenti con il piano e verificati dai test. Lo scostamento 2 funziona (corrotto e migrazione fallita → 3), ma usa `OptionsValidationException` per un errore che non è di configurazione e il log 1002 dice "configurazione non valida": la scelta fra questo e `HostExitState` resta all'utente. Lo scostamento 5 (criterio 8 senza seconda migrazione di test) copre lo stesso comportamento; la copia di un database già migrato con nome `pre-migration-<InitialCreate>-…` si potrà provare con la prima migrazione reale successiva.

## Domande decise

| # | Domanda | Decisione (proposta approvata) |
| --- | --- | --- |
| Q19 | **Migrazioni all'avvio.** Automatiche o con un comando separato? | **Automatiche all'avvio del servizio**, precedute da una copia `VACUUM INTO` del database se ci sono migrazioni da applicare; se una migrazione fallisce il servizio non parte (e la copia permette di tornare indietro). Così l'aggiornamento sul tablet resta "sostituisci la cartella e riavvia". Alternativa: comando `Underdome.Server.exe admin migrate` da lanciare a mano. |
| Q20 | **Dati iniziali e valori predefiniti.** Come mettere nel database 11 postazioni, tariffe e impostazioni senza scriverle nel codice? E quali valori iniziali? | File **`seed.json`** versionato, applicato solo a database vuoto (contenuto in 5.6), invece di `HasData` nelle migrazioni (che metterebbe i numeri nel codice C#). Valori: quelli di §2 e D-06; per `Panel.InactivityMinutes` (serve in M3) proponiamo **15 minuti**. Nomi visualizzati "Postazione 1"…"Postazione 11". |

**Stato: `testato` (2026-12-10).** Verificato da `qa-engineer` (Esito: verificato). Aperto: scelta dell'utente sul codice di uscita 3 per gli errori di inizializzazione (scostamento 2); pool SQLite non liberato se l'avvio fallisce dopo il database (segnalato dal piano 008). Revisione unica di `security-reviewer` a fine M2.

**Correzioni applicate (2026-12-10, `server-engineer`), in attesa di `qa-engineer`.**
- Scostamento 2 (D-30): `DatabaseInitializer` non rilancia più `OptionsValidationException`. In caso di errore registra `Critical 1020 DatabaseInitializationFailed` (con l'eccezione), svuota il pool, imposta il codice 3 in `HostExitState` e lancia `StartupAbortedException` ("SV-02: database non inizializzato (Tipo)"); `HostRunner` aggiunge `Error 1004`. Niente 1002. Anche un `seed.json` non valido passa da qui (1020; il dettaglio è nell'eccezione registrata).
- Pool SQLite: `DatabaseInitializer` implementa `IDisposable` e svuota il pool quando `HostRunner` libera l'host, anche se l'avvio è fallito dopo di lui (porta occupata, certificati): nessun file del database resta aperto. Test `Persistence/PoolReleaseTests` (porta occupata con Kestrel vero dopo l'inizializzazione: codice 2, file apribile in modo esclusivo, cartella cancellata); senza la correzione il test fallisce con `IOException` (provato).
- Test aggiornati: `SeedTests`, `PreMigrationBackupTests`, `QaPersistenceTests` si aspettano 1020 (`Critical`) e 1004 invece di 1002.

**Ri-verifica `qa-engineer` sulle correzioni (2026-12-10): esito verificato.** Verificati D-30 (`1020` + `1004` senza `1002`) e rilascio pool SQLite sia su porta occupata (`PoolReleaseTests`) sia su `StartupAbortedException` (`QaCorrectionsTests.HostRunner_StartupAbortedAfterDatabaseInit_ReleasesDatabasePoolAndReturnsCode3`). **Stato: `testato`** (resta la revisione unica di `security-reviewer` a fine M2 per Q02).

**Revisione finale `security-reviewer` M2 (2026-12-11, Q02): esito approvato.** Verificati WAL + `synchronous=FULL`, trigger/interceptor `append-only`, migrazione incrementale `20261211093544_AddEnrollmentEpochAndAlertId` (`Stations.EnrollmentEpoch`, `SessionEvents.EnrollmentEpoch` nell'indice `IX_SessionEvents_StationId_AgentSequence`, `Alerts.AgentAlertId` con indice `IX_Alerts_StationId_AgentAlertId`) e upgrade con backup `VACUUM INTO` verificato da `qa-engineer` (`QaMigrationUpgradeTests`).

**Stato finale: `chiuso` (2026-12-11).** Verificato da `qa-engineer` e approvato da `security-reviewer`.
