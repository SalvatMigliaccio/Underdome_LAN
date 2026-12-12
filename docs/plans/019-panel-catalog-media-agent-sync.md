# 019 – Catalogo giochi, gestione media, sync agenti (`/agent/catalog`, `/agent/media`) e `ReportInstalled`

## 1. Obiettivo

Implementare la persistenza e le API del catalogo applicazioni (`CatalogItem`, `CatalogAssignment`, `StationInstalledItem`, `MediaFile`), il caricamento e serving sicuro di copertine e loghi con validazione magic-byte (PNG/JPEG/WebP) e deduplica SHA-256 in `<dati>\media\`, il versionamento del catalogo con notifica `CatalogChanged(version)` agli agenti, gli endpoint per gli agenti `GET /agent/catalog` e `GET /agent/media/{sha256}`, e l'implementazione di `AgentHub.ReportInstalled`.

## 2. Requisiti

- Milestone: **M3 – Pannello MVP**, casella 4 ("Catalogo con finestra 'Aggiungi gioco' e caricamento immagini (PN-10)").
- **PN-10** (aggiungere, modificare, ordinare voci catalogo; assegnarle alle postazioni; caricare copertine e loghi), **FE-09** (catalogo definito sul server per postazione), **FE-10** (stato installato riportato dall'agente), **FE-11** (copertine e loghi caricati dal pannello e distribuiti dal server, nessun download da internet dalle postazioni), **AG-07** / **AG-09** (comando di avvio e matcher eseguibili), **SC-13** (endpoint agenti autenticati con `AgentPolicy`), **NF-06** (audit), **NF-09** (nessuna voce hardcoded nel codice).

## 3. Lato

**Condiviso + Server**: DTO catalogo agente in `src/Underdome.Contracts/Agents/Catalog.cs`; persistenza, storage media, API pannello e API agenti in `src/Underdome.Server`, test in `tests/Underdome.Server.Tests`.

## 4. Implementatore

**`server-engineer`**. Dipende da **016** (auth + CSRF) e **017** (`IPanelNotifier`). Richiede revisione **dedicata** di `security-reviewer` (Q37: upload file binari, validazione magic byte, path safety, endpoint agenti).

## 5. Progettazione

### 5.1 Contratti condivisi (`src/Underdome.Contracts/Agents/Catalog.cs`)

- Enum condivisi:
  - `CatalogItemKind`: `Game`, `Launcher`, `App`
  - `CatalogLauncher`: `None`, `Steam`, `Epic`, `Riot`, `BattleNet`
- DTO per `GET /agent/catalog`:
  - `AgentCatalogResponse(long CatalogVersion, IReadOnlyList<AgentCatalogItem> Items)`
  - `AgentCatalogItem(Guid Id, string Name, CatalogItemKind Kind, CatalogLauncher Launcher, string LaunchCommand, string? LaunchArguments, IReadOnlyList<string> ExecutableMatchers, string Description, string? CoverSha256, string? LogoSha256, string Row, int SortOrder)`
- Costanti percorso in `AgentProtocol`: `CatalogPath = "/agent/catalog"`, `MediaPathPrefix = "/agent/media"`.

### 5.2 Persistenza e migrazione EF Core (`AddCatalogAndMedia`)

Nuove entità in `Persistence/Entities/` e configurazioni in `Persistence/Configurations/CatalogEntities.cs`:

- `MediaFile`: `Id` (`Guid` PK), `Sha256` (`string` 64 hex lowercase, indice unico), `ContentType` (`image/png` | `image/jpeg` | `image/webp`), `RelativePath` (`string`, es. `<sha256>.png`, mai `..` o separatori), `SizeBytes` (`long`), `Width` (`int`), `Height` (`int`), `UploadedAt` (`DateTimeOffset`), `UploadedBy` (`Guid?`).
- `CatalogItem`: `Id` (`Guid` PK), `Name` (max 100), `Kind` (`CatalogItemKind`), `Launcher` (`CatalogLauncher`), `LaunchCommand` (max 512), `LaunchArguments` (nullable, max 512), `ExecutableMatchersJson` (JSON array di stringhe, es. `["FortniteClient-Win64-Shipping.exe"]`), `Description` (max 200), `CoverMediaId` (`Guid?` FK → `MediaFile`), `LogoMediaId` (`Guid?` FK → `MediaFile`), `Row` (`string`, max 32, default derivato da `Kind`: `"games"` per `Game`, `"apps"` per `Launcher`/`App`), `SortOrder` (`int`), `IsEnabled` (`bool`, default `true`), `Version` (`long`, incrementata a ogni modifica).
- `CatalogAssignment`: `CatalogItemId` + `StationId` (PK composta, FK con cascade su `CatalogItem` e `Station`).
- `StationInstalledItem`: `StationId` + `CatalogItemId` (PK composta), `IsInstalled` (`bool`), `CheckedAt` (`DateTimeOffset`).
- Aggiungere i 4 `DbSet` in `UnderdomeDbContext`.
- Aggiungere costanti in `AuditActions`: `CatalogItemCreated`, `CatalogItemUpdated`, `CatalogItemDeleted`, `CatalogOrderUpdated`, `CatalogAssignmentsUpdated`, `MediaUploaded`.

### 5.3 Storage media sicuro (`Catalog/MediaStorageService.cs`, Q49)

Opzioni `CatalogOptions` (`Catalog` in `appsettings.json`, validate all'avvio):
- `MediaDirectory`: `"media"` (coerente con `Backup:MediaDirectory`, risolto via `DataPaths.Resolve`)
- `MaxMediaBytes`: `5_242_880` (5 MB)
- `MaxImageDimensionPx`: `4096`

Validazione pura in `Catalog/ImageInspector.cs` (nessuna libreria nativa esterna, Q36):
- Verifica **magic byte** effettivi dal flusso (ignora estensione e `Content-Type` del client):
  - **PNG**: firma `89 50 4E 47 0D 0A 1A 0A`, lettura `IHDR` per `Width`/`Height` (big-endian bytes 16..23).
  - **JPEG**: firma `FF D8 FF`, scansione sicura dei marker fino a `SOF0`/`SOF1`/`SOF2` per `Width`/`Height` (con limite iterazioni/bounds check contro file malformati).
  - **WebP**: firma `RIFF` + `WEBP`, lettura header `VP8 ` / `VP8L` / `VP8X` per `Width`/`Height`.
- Rifiuta qualsiasi altro tipo (SVG, GIF, BMP, HTML, PDF, file eseguibili → `400 Bad Request`, mai SVG per eliminare rischi XSS).
- Rifiuta file vuoti, file > `MaxMediaBytes` (`413 Payload Too Large`), dimensioni `<= 0` o `> MaxImageDimensionPx` (`400`).
- Calcola `SHA-256` esadecimale lowercase. Se già presente in `MediaFiles` e su disco, restituisce il record esistente (deduplica idempotente).
- Altrimenti scrive su `<mediaDir>\<sha256>.<ext>.tmp` e rinomina atomicamente a `<mediaDir>\<sha256>.<ext>` (estensione scelta **solo** dal formato rilevato: `.png`, `.jpg`, `.webp`).
- In lettura (`GET /api/media/{sha256}` e `GET /agent/media/{sha256}`):
  - Valida rigorosamente `sha256` come 64 caratteri hex `[0-9a-f]{64}` (impossibile path traversal).
  - Verifica esistenza in DB (`MediaFiles`) e apre il percorso risolto verificando che rimanga sotto `mediaDir`.
  - Header di sicurezza obbligatori: `Content-Type` dal DB, `X-Content-Type-Options: nosniff`, `Content-Security-Policy: default-src 'none'`, `Cache-Control: private, max-age=31536000, immutable`, `ETag: "<sha256>"`.

### 5.4 Servizio catalogo (`Catalog/CatalogService.cs`) e propagazione `CatalogChanged`

- Validazione campi `CatalogItem`:
  - `Name`: 1–100 caratteri, nessun carattere di controllo.
  - `LaunchCommand`: 1–512 caratteri, nessun carattere di controllo (`\r`, `\n`, `\0`); ammessi solo percorsi locali o schemi protocollo whitelisted (`steam://`, `com.epicgames.launcher://`, `battlenet://`, `riotclient://`) o percorso `.exe` valido (mai `cmd`, `powershell`, `mshta`, `wscript`, `cscript`, `http://`, `https://`, `javascript:` — protezione difesa in profondità per `AG-07`/`SC-03`).
  - `ExecutableMatchers`: per `Kind == Game` obbligatorio almeno 1 matcher non vuoto (serve per `TR-03` e `AG-09`); max 10 matcher, ciascuno max 260 caratteri, nessun carattere di controllo.
  - `CoverMediaId` / `LogoMediaId`: se valorizzati devono esistere in `MediaFiles`.
- Ogni modifica che impatta il catalogo visibile alle postazioni (create, update, soft-delete Q50, reorder, assignments) nella stessa transazione:
  1. applica la modifica;
  2. incrementa `Settings["CatalogVersion"]` (parsato `long + 1`);
  3. scrive `AuditEntry` con `Actor.Operator(operatorId)`.
  4. Dopo il commit: invia `CatalogChanged(newVersion)` a tutti gli agenti online su `AgentHub` (`_agentHub.Clients.All.CatalogChanged(newVersion)`) e `CatalogUpdated(newVersion)` su `/hubs/panel`.
- **Soft-delete (`DELETE /api/catalog/{id}`, Q50)**: imposta `IsEnabled = false`, elimina le `CatalogAssignment` della voce, incrementa `CatalogVersion`, audit `CatalogItemDeleted`.

### 5.5 Endpoint REST pannello e agenti + `AgentHub.ReportInstalled`

**Pannello** (`PanelOperatorPolicy` per lettura, `PanelAdminPolicy` o `PanelOperatorPolicy`? Verifichiamo: `docs/04-progettazione-tecnica.md` §6 dice "Ruolo `Admin` per configurazione, operatori e registrazione delle postazioni", mentre il catalogo può essere modificato da `Admin` — usiamo `PanelAdminPolicy` per le mutazioni catalogo/media e `PanelOperatorPolicy` per la lettura `GET /api/catalog` e `GET /api/media/{sha256}`!):

| Metodo e rotta | Policy | Comportamento |
| --- | --- | --- |
| `GET /api/catalog` | Operator | Elenco voci attive (`IsEnabled == true`) ordinate per `SortOrder`, con `StationIds`, `CoverSha256`, `LogoSha256`, `InstalledCount`. |
| `POST /api/catalog` | Admin + CSRF | Crea voce + assegnazioni iniziali `stationIds`, incrementa `CatalogVersion`. `201 Created`. |
| `PUT /api/catalog/{id}` | Admin + CSRF | Aggiorna campi (e opzionalmente `stationIds`), incrementa `CatalogVersion`. `200 OK`. |
| `DELETE /api/catalog/{id}` | Admin + CSRF | Soft-delete + rimozione assegnazioni + incremento `CatalogVersion`. `204 No Content`. |
| `PUT /api/catalog/order` | Admin + CSRF | Body `{ orderedIds: Guid[] }`. Aggiorna `SortOrder` in una transazione + incrementa `CatalogVersion`. |
| `PUT /api/catalog/{id}/stations` | Admin + CSRF | Body `{ stationIds: Guid[] }`. Sostituisce le assegnazioni della voce + incrementa `CatalogVersion`. |
| `POST /api/media` | Admin + CSRF | `multipart/form-data` con campo `file` (limite dimensione Kestrel/form esplicito). Restituisce `201 Created` con `{ id, sha256, contentType, width, height, url: "/api/media/<sha256>" }`. |
| `GET /api/media/{sha256}` | Operator | Serve il file immagine con header sicuri. |

**Agenti** (`AgentAuthentication.PolicyName` — Bearer token della postazione, **mai** cookie):
- `GET /agent/catalog`: legge `StationId` dai claim del token (SC-13), restituisce `AgentCatalogResponse` con `CatalogVersion` e le sole voci `IsEnabled == true` assegnate a quella postazione (`CatalogAssignments`), ordinate per `SortOrder`.
- `GET /agent/media/{sha256}`: verifica che `sha256` sia valido e referenziato come `CoverMediaId` o `LogoMediaId` da almeno una voce del catalogo assegnata a quella postazione (o presente in `MediaFiles` per voci abilitate), serve il file binario con `Cache-Control: private, immutable` e `X-Content-Type-Options: nosniff`.
- **`AgentHub.ReportInstalled(InstalledItems items)`** (`FE-10`): sostituisce `NotImplemented`; valida max 500 voci, ignora/rifiuta `CatalogItemId` inesistenti, esegue upsert in `StationInstalledItems` per `StationId` (dal claim!) con `CheckedAt = now`, e notifica il pannello se cambia.

### 5.6 File da creare / modificare

- Creare: `src/Underdome.Contracts/Agents/Catalog.cs`.
- Creare: `Persistence/Entities/CatalogItem.cs`, `CatalogAssignment.cs`, `StationInstalledItem.cs`, `MediaFile.cs`, `Persistence/Configurations/CatalogEntities.cs`, migrazione `AddCatalogAndMedia`.
- Creare: `Catalog/CatalogOptions.cs`, `Catalog/ImageInspector.cs`, `Catalog/MediaStorageService.cs`, `Catalog/CatalogService.cs`, `Catalog/CatalogEndpoints.cs`, `Catalog/AgentCatalogEndpoints.cs`, `Catalog/CatalogServiceCollectionExtensions.cs`.
- Modificare: `src/Underdome.Contracts/Agents/AgentProtocol.cs`, `UnderdomeDbContext.cs`, `Persistence/AuditActions.cs`, `Agents/AgentHub.cs` (`ReportInstalled`), `appsettings.json`, `Program.cs`.

## 6. Criteri di accettazione

1. Migrazione `AddCatalogAndMedia` applicata correttamente; CRUD catalogo, ordinamento (`PUT /api/catalog/order`) e assegnazioni (`PUT /api/catalog/{id}/stations`) funzionano, scrivono `AuditEntry` e incrementano `CatalogVersion`. [PN-10, NF-06]
2. Ogni modifica al catalogo invia `CatalogChanged(newVersion)` agli agenti online su `/hubs/agent` e `CatalogUpdated` su `/hubs/panel`. [FE-09, PN-10]
3. `POST /api/media` accetta solo PNG, JPEG e WebP validi (verificati via magic byte + dimensioni), deduplica per SHA-256, rifiuta SVG/HTML/exe/file corrotti (`400`) e file > `MaxMediaBytes` (`413`), e salva solo in `<dati>\media\`. [PN-10, FE-11]
4. `GET /api/media/{sha256}` e `GET /agent/media/{sha256}` rifiutano SHA-256 malformati / path traversal (`400`/`404`) e restituiscono `X-Content-Type-Options: nosniff` e `Content-Security-Policy: default-src 'none'`. [FE-11, SC-13]
5. `GET /agent/catalog` e `GET /agent/media/{sha256}` richiedono token Bearer dell'agente (`401` senza token o con cookie pannello) e restituiscono solo le voci assegnate alla postazione autenticata. [FE-09, FE-11, SC-13]
6. `LaunchCommand` rifiuta schemi pericolosi (`javascript:`, `http://`, `cmd`, `powershell`) e `Kind == Game` richiede almeno un `ExecutableMatcher`. [AG-07, AG-09, TR-03]
7. `AgentHub.ReportInstalled` persiste lo stato installato per la sola postazione del claim e lo rende visibile in `GET /api/catalog`. [FE-10, SC-13]
8. `DELETE /api/catalog/{id}` esegue soft-delete, rimuove le assegnazioni e aggiorna `CatalogVersion`. [PN-10]

## 7. Casi di test

| Criterio | Tipo | Input | Atteso |
| --- | --- | --- | --- |
| 1 | xUnit `CatalogApiTests` | Create, Update, Reorder, Assign (solo PC 1–10) | `CatalogVersion` incrementa ad ogni passo; audit con `Admin` operator; `Operator` non-admin riceve `403` sulle mutazioni. Trait `PN-10`, `NF-06` |
| 2 | xUnit `CatalogSyncTests` | Agente connesso + pannello connesso → creazione voce catalogo | Agente riceve `CatalogChanged(1)`, pannello riceve `CatalogUpdated(1)`. Trait `FE-09`, `PN-10` |
| 3 | xUnit `ImageInspectorTests` + `MediaApiTests` | PNG/JPEG/WebP validi; SVG rinominato `.png`; file exe con `Content-Type: image/png`; file 6 MB; upload duplicato stesso PNG | Validi `201` con `Width`/`Height` esatti; SVG/exe `400`; >5MB `413`; duplicato stesso `Id`/`Sha256` senza secondo file su disco. Trait `PN-10`, `FE-11` |
| 4 | xUnit `MediaSecurityTests` | `GET /api/media/../../db/underdome.db`; `GET /agent/media/not-a-sha`; richiesta valida | `400`/`404`; valida include `nosniff` e `CSP: default-src 'none'`. Trait `SC-13`, `FE-11` |
| 5 | xUnit `AgentCatalogApiTests` | Voce assegnata solo a PC 1 → `GET /agent/catalog` con token PC 1 vs PC 2 vs cookie pannello | PC 1 la vede, PC 2 lista vuota, cookie pannello `401`. Trait `FE-09`, `SC-13` |
| 6 | xUnit `CatalogValidationTests` | `LaunchCommand = "powershell.exe -c ..."`, `"https://evil"`, `Kind = Game` senza matcher | `400 Bad Request`. Trait `AG-07`, `TR-03` |
| 7 | xUnit `ReportInstalledTests` | `AgentHub.ReportInstalled` prima di `Hello`; poi dopo `Hello` con 2 voci (`true`/`false`) | Prima `hello-required`; dopo salvato in `StationInstalledItems`. Trait `FE-10` |
| 8 | xUnit `CatalogApiTests` | `DELETE /api/catalog/{id}` | `204`, sparisce da `GET /api/catalog` e `GET /agent/catalog`, record ancora in DB con `IsEnabled=false`. Trait `PN-10` |

Casi obbligatori di `billing-rules`: non applicabili.

## 8. Vincoli e rischi

- **Upload di file**: mai fidarsi di `IFormFile.FileName` o `Content-Type`. Il nome su disco è esclusivamente `<sha256>.<ext>` derivato dai magic byte.
- **No SVG**: SVG può contenere script eseguibili nel browser; vietarlo elimina una classe intera di XSS.
- **Coerenza con backup (piano 015)**: `Catalog:MediaDirectory` deve coincidere con `Backup:MediaDirectory` (`"media"`), così il backup incrementale già implementato nel piano 015 inizia automaticamente a salvare copertine e loghi.
- Nessun impatto su anticheat.

## 9. Fuori ambito

- Giochi scaricati dai clienti "Da approvare" (`PN-11`, `DL-02`, Fase 2 / M8).
- UI frontend della scheda `CATALOGO` e modale "Aggiungi gioco" (piano `026`).
- Cache locale sul PC postazione (M4/M5).

## 10. Stato

`implementato, correzioni security-reviewer applicate (in attesa di ri-verifica)` (2026-12-12). Applicate tutte e 5 le correzioni di sicurezza (hardening `LaunchCommand` percorsi Windows/ADS/argomenti inline/eseguibili vietati, hardening URI protocollo + divieto `LaunchArguments` su URI, anti-sovrapposizione `Catalog:MediaDirectory` all'avvio, filtro assegnazioni su `ReportInstalled`/`InstalledCount`, controllo `IHDR` 33 byte/`chunkLength == 13` e `ReparsePoint`).

**Verifica `qa-engineer` (2026-12-12): esito verificato.** Tutti i criteri 1–8 passati (7 casi QA indipendenti in `QaCatalogMediaTests.cs`, 66/66 test Catalog/Media/ImageInspector verdi, migrazione `AddCatalogAndMedia` verificata con backup `VACUUM INTO`, prova negativa Release `Catalog__MaxMediaBytes=0` → EventId `1002`, `EXIT_CODE=3`).

**Revisione dedicata `security-reviewer` (2026-12-12, Q37): esito approvato.** Tutte e 5 le correzioni confermate senza rilievi residui.

**Stato finale: `chiuso` (2026-12-12).** Verificato da `qa-engineer` e approvato da `security-reviewer`.

## Domande decise

Domande trasversali (`Q36`–`Q42`) nel piano `016`. Specifiche di questo piano:

| # | Domanda | Proposta consigliata |
| --- | --- | --- |
| Q49 | **Tipi e limiti delle immagini del catalogo (`PN-10`, `FE-11`).** | Solo **PNG**, **JPEG** e **WebP** verificati via magic byte (niente SVG), massimo **5 MB** (`Catalog:MaxMediaBytes`) e **4096×4096 px** (parser header puro senza librerie native), salvati in `<dati>\media\<sha256>.<ext>` con deduplica SHA-256. |
| Q50 | **Eliminazione voce catalogo (`DELETE /api/catalog/{id}`).** | **Soft-delete** (`IsEnabled = false` + rimozione `CatalogAssignments` + incremento `CatalogVersion`), per non rompere riferimenti storici in `SessionEvents`. |
