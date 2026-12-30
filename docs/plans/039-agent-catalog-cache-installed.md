# 039 – Agente: catalogo in cache, immagini locali e rilevamento dei giochi installati

## 1. Obiettivo

Far scaricare all'agente il catalogo assegnato alla postazione e le relative immagini, tenerli in cache locale (così la postazione funziona anche col tablet spento), capire quali voci sono installate e segnalarlo al server, e preparare per la shell l'elenco delle voci visibili, senza comandi di avvio.

## 2. Requisiti

- Milestone: **M4**, casella 3 (premessa all'avvio delle voci).
- **FE-09** (catalogo dal server, in cache), **FE-10** (voci non installate nascoste, stato "installato" dall'agente), **FE-11** (immagini distribuite dal server, nessun download da internet), **AG-04** (giochi installati segnalati), **AG-07** (la shell non vede mai comandi né percorsi), **SC-13** (solo endpoint autenticati, contenuti verificati), **NF-09**.

## 3. Lato

**Postazione**: `src/Underdome.Agent`, test in `tests/Underdome.Agent.Tests` e `tests/Underdome.Agent.IntegrationTests`.

## 4. Implementatore

**`windows-agent-engineer`**. Dipende da **037** (client HTTP autenticato, evento `CatalogOutdated`) e **034** (`ExecutableMatcher`, `ShellCatalogItem`).

## 5. Progettazione

### 5.1 Sincronizzazione (`Catalog/CatalogSync.cs`)

- Si avvia: dopo ogni `Hello` con `CatalogVersion` diversa da quella in cache, a ogni `CatalogChanged(version)`, e all'avvio se la cache è vuota. Una sola sincronizzazione alla volta; richieste ravvicinate si fondono.
- `GET /agent/catalog` (`AgentHttpClient` del 037). Validazione difensiva della risposta: al massimo `Agent:Catalog:MaxItems` (500) voci; campi entro i limiti del server (piano 019); `LaunchCommand` ricontrollato con le stesse regole di forma (URI del launcher consentito o percorso `X:\…\*.exe`) tramite un validatore locale `Catalog/LaunchCommandShape.cs` (difesa in profondità per AG-07); voce non valida → scartata con avviso `AgentError` `invalid-catalog-item`.
- Matcher: `ExecutableMatcher.TryParse`; quelli non validi si ignorano, con un avviso `invalid-matcher` per voce e versione (una volta sola). Una voce `Game` senza matcher validi resta visibile ma **non può far partire il tempo**: avviso `game-without-matcher`.
- Salvataggio atomico nel journal (schema v2, migrazione automatica da v1): tabella `CatalogItems(Id PK, Json, Row, SortOrder)` + `Meta.CatalogVersion`, sostituite in una transazione.
- Evento `.NET` `CatalogUpdated` (per la pipe 041 e il monitor dei processi 044).

### 5.2 Immagini (`Catalog/MediaCache.cs`)

- Cartella `<Agent:CacheDirectory>\media\`. In `Wts`: ACL senza ereditarietà, `SYSTEM` e `Administrators` controllo completo, **SID del cliente sola lettura** (la shell le mostra, FE-11). SID dal nome `Agent:ClientUserName` (`Identity/ClientAccountResolver.cs`, `NTAccount.Translate`); utente inesistente → avviso `client-user-missing`, cartella senza la voce del cliente (le immagini non compariranno, nessun blocco).
- Per ogni `CoverSha256`/`LogoSha256` assente: `GET /agent/media/{sha256}` solo se `sha256` è `^[0-9a-f]{64}$`; dimensione massima `Agent:Media:MaxBytes` (5 242 880); SHA-256 dei byte ricevuti **uguale** a quello richiesto, altrimenti scartata con avviso `media-hash-mismatch`; tipo dai magic byte (PNG, JPEG, WebP, come il piano 019) → estensione `.png`/`.jpg`/`.webp`; scrittura `.tmp` + rinomina.
- Dopo una sincronizzazione riuscita: cancella i file della cartella non più referenziati. Nessun altro file ammesso nella cartella (nomi diversi da `<sha256>.<ext>` → cancellati).

### 5.3 Voci installate (`Catalog/InstalledDetector.cs`, Q66)

Regole, in ordine, per ogni voce:
1. `LaunchCommand` è un percorso `X:\…\*.exe` → installata se il file esiste.
2. Altrimenti (URI di un launcher) → installata se esiste almeno un matcher `FullPath` (file) o `Folder` (cartella).
3. Se la voce ha solo matcher `FileName` → installata se lo schema dell'URI (`steam`, `com.epicgames.launcher`, `battlenet`, `riotclient`) ha un gestore registrato in `HKLM\SOFTWARE\Classes\<schema>\shell\open\command` (cioè il launcher è installato); registrata come "non verificabile" (`Debug`).

Solo API gestite: `File.Exists`, `Directory.Exists`, `Microsoft.Win32.Registry` (vista a 64 bit di `HKLM`). Nessun accesso ai processi né alle cartelle utente. Astrazioni `IFileProbe` e `IProtocolHandlerRegistry` per i test.

Quando: dopo ogni sincronizzazione, all'avvio e ogni `Agent:Installed:ScanIntervalMinutes` (10). `ReportInstalled(InstalledItems)` quando l'elenco cambia e dopo ogni `Hello`. Risultato salvato nel journal (`CatalogItems.IsInstalled`, `CheckedAt`) per funzionare offline.

### 5.4 Catalogo per la shell (`Catalog/ShellCatalogBuilder.cs`)

`IReadOnlyList<ShellCatalogItem> Build()`: solo voci installate, ordinate per `Row` (prima `games`, poi le altre in ordine alfabetico) e `SortOrder`; `CoverFileName`/`LogoFileName` solo se il file è presente nella cache. Mai `LaunchCommand`, argomenti o matcher (il tipo del 034 non li ha).

## 6. Criteri di accettazione

1. Alla prima connessione e a ogni `CatalogChanged` l'agente scarica il catalogo e lo salva; al riavvio senza server il catalogo in cache è disponibile. [FE-09]
2. Le immagini sono scaricate solo dal server, verificate per hash, tipo e dimensione, salvate come `<sha256>.<ext>`; quelle non più usate vengono rimosse. [FE-11, SC-13]
3. Voci con dati non validi o matcher non validi sono scartate o ridotte con un avviso, senza fermare la sincronizzazione. [AG-07, AG-09]
4. Lo stato installato segue le regole di 5.3 ed è inviato al server quando cambia e dopo ogni `Hello`. [FE-10, AG-04]
5. L'elenco per la shell contiene solo voci installate, ordinate, senza comandi né percorsi. [FE-10, AG-07]
6. La cartella delle immagini è leggibile dall'utente cliente e scrivibile solo da SYSTEM e amministratori (in `Wts`). [SC-01, FE-11]
7. Percorsi, limiti e intervalli da configurazione. [NF-09]

## 7. Casi di test

### Automatici (PC di sviluppo)

| Criterio | Tipo | Input | Atteso |
| --- | --- | --- | --- |
| 1 | xUnit integrazione `CatalogSyncTests` | catalogo con 2 voci assegnate alla postazione; creazione di una terza dal servizio catalogo del server | prima 2 voci, poi `CatalogChanged` → 3 voci nel journal; riapertura del journal senza server → 3 voci. Trait `FE-09` |
| 2 | xUnit `MediaCacheTests` (`HttpMessageHandler` finto) | PNG valido; risposta con byte diversi dall'hash; risposta di 6 MB; SVG; `sha256` `../x` | salvato `<sha>.png`; scartato + avviso `media-hash-mismatch`; scartato; scartato; nessuna richiesta inviata. Trait `FE-11`, `SC-13` |
| 2 | xUnit | sincronizzazione che rimuove una voce con copertina | file della copertina cancellato |
| 3 | xUnit | voce con `LaunchCommand = "cmd.exe /c"` (risposta finta); voce `Game` con matcher `*.exe` | prima scartata + avviso `invalid-catalog-item`; seconda visibile, avvisi `invalid-matcher` e `game-without-matcher` una volta sola su due sincronizzazioni. Trait `AG-07`, `AG-09` |
| 4 | xUnit `InstalledDetectorTests` `[Theory]` (`IFileProbe`, `IProtocolHandlerRegistry` finti) | exe esistente/assente; URI con matcher `FullPath` esistente; URI con `Folder` assente; URI con solo `FileName` e gestore `steam` registrato/assente | installata / no / sì / no / sì / no. Trait `FE-10` |
| 4 | xUnit integrazione | rilevamento che cambia una voce; nuovo `Hello` | `StationInstalledItems` aggiornato sul server; `ReportInstalled` inviato due volte. Trait `AG-04` |
| 5 | xUnit `ShellCatalogBuilderTests` | 4 voci (2 installate, righe diverse, copertina presente/assente) | 2 voci nell'ordine atteso, `CoverFileName` solo dove il file c'è; JSON senza `launchCommand`. Trait `AG-07` |
| 6 | xUnit (cartella temporanea, SID di prova `S-1-5-32-545` al posto del cliente) | creazione della cartella in modalità `Wts` simulata | ACL: SYSTEM e Administrators completo, SID di prova solo lettura, ereditarietà disattivata. Trait `SC-01` |
| 7 | Ispezione (qa) | `Grep "5242880\|500\|10" src/Underdome.Agent/Catalog` | i limiti vengono da `AgentOptions` |

### Collaudo sul PC pilota (con l'utente)

1. Catalogo con Fortnite (Epic, matcher `FortniteClient-Win64-Shipping.exe` e cartella d'installazione reale), League of Legends, Warzone, Rocket League, Steam, Discord: il pannello mostra come installate solo le voci presenti sul pilota (FE-10).
2. Tablet spento, riavvio della postazione: il catalogo e le copertine restano disponibili (FE-09).
3. Annotare per ogni gioco il percorso reale dell'eseguibile e del launcher (serve ai matcher, skill `launcher-integration`).

## 8. Vincoli e rischi

- **Verifica incompleta per i giochi dei launcher**: con soli nomi di file non si sa se il gioco è installato, solo se lo è il launcher. Per questo la proposta Q66 chiede a Max di inserire per ogni gioco anche la cartella d'installazione.
- **Gestori nel registro utente**: si legge solo `HKLM`; un launcher registrato solo per utente non risulta installato. Da verificare sul pilota.
- **Spazio su disco**: immagini fino a 5 MB per voce; con 50 voci al più ~500 MB nel caso peggiore. Accettabile; i file inutili vengono rimossi.
- Anticheat: nessun accesso ai processi.
- Revisione `security-reviewer`: sì (download, percorsi, ACL).

## 9. Fuori ambito

- Avvio delle voci e riconoscimento dei processi (044).
- Giochi scaricati dai clienti da approvare (Fase 2, PN-11, DL-02).

## 10. Domande decise

| # | Domanda | Proposta consigliata | Alternative |
| --- | --- | --- | --- |
| Q66 | **Come capire se un gioco è installato (FE-10).** Il catalogo ha un comando di avvio (spesso un link del launcher, es. `com.epicgames.launcher://…`) e i matcher dell'eseguibile, ma non un campo "dove è installato". Con un link e un solo nome di file l'agente può sapere che il launcher c'è, non che il gioco c'è. | Installata se: il comando di avvio è un `.exe` che esiste; oppure un matcher è un percorso o una cartella che esiste; altrimenti, se ci sono solo nomi di file, basta che il launcher sia installato (verifica parziale, segnalata nel log). Nella finestra "Aggiungi gioco" Max inserisce per ogni gioco anche la cartella d'installazione come matcher (es. `D:\Games\Fortnite\`), così la verifica è completa. | (B) Nuovo campo del catalogo "Percorso per verificare l'installazione" (modifica di server, pannello e contratti già chiusi in M3). (C) Considerare installate tutte le voci assegnate alla postazione (FE-10 non rispettato). |

## 11. Stato

`approvato` (2026-12-15). L'utente ha approvato in blocco tutte le proposte consigliate delle domande aperte Q61–Q77.

`implementato` (2026-12-15, `windows-agent-engineer`). `dotnet build Underdome.sln -c Debug`: 0 avvisi, 0 errori; `dotnet test Underdome.sln`: Domain 731, Agent 158 (38 nuovi del 039), Agent.IntegrationTests 14 (2 nuovi), Server 1260, tutti verdi (vedi nota su `ShellSupervisorProcessTests`).

Dove sono i criteri di accettazione:
1. FE-09 – `Catalog/CatalogSync.cs` (servizio in background: avvio con cache vuota, `ServerDataStore.CatalogOutdated` da `Hello` con versione diversa e da `CatalogChanged`; richieste fuse in un canale da 1), `Catalog/CatalogStore.cs` (copia in memoria, evento `CatalogUpdated`), journal v2 `CatalogItems` + `Meta.CatalogVersion` in una transazione (`Storage/AgentJournal.ReplaceCatalogAsync`). Test: `CatalogSyncTests` (unitari e d'integrazione con riapertura del journal senza server), `CatalogJournalTests` (migrazione da v1).
2. FE-11, SC-13 – `Catalog/MediaCache.cs`: solo `sha256` `^[0-9a-f]{64}$` (altrimenti nessuna richiesta), `Agent:Media:MaxBytes` controllato su `Content-Length` e durante la lettura, SHA-256 uguale (altrimenti avviso `media-hash-mismatch`), magic byte PNG/JPEG/WebP, `.tmp` + rinomina; `Prune` cancella i file non referenziati e quelli con nome diverso da `<sha256>.<ext>`. Test: `MediaCacheTests`.
3. AG-07, AG-09 – `CatalogItemValidator` in `Catalog/CatalogSync.cs` e `Catalog/LaunchCommandShape.cs` (stesse regole del piano 019): voce non valida scartata con `invalid-catalog-item`, matcher non validi tolti con `invalid-matcher`, `Game` senza matcher validi visibile con `game-without-matcher`; avvisi una sola volta per voce, codice e versione. Test: `CatalogSyncTests.InvalidCommandAndInvalidMatcher_…`, `LaunchCommandShapeTests`.
4. FE-10, AG-04 – `Catalog/InstalledDetector.cs` (regole 5.3 in ordine, `IFileProbe`, `IProtocolHandlerRegistry` su `HKLM` vista a 64 bit) e `Catalog/InstalledScanner.cs` (avvio, dopo ogni sincronizzazione, ogni `Agent:Installed:ScanIntervalMinutes`; `ReportInstalled` quando cambia, dopo ogni `Hello` e, se era offline, al primo controllo col server collegato); stato salvato in `CatalogItems.IsInstalled`/`CheckedAt`. `IServerLink.ReportInstalledAsync` aggiunto. Test: `InstalledDetectorTests`, `InstalledScannerTests`, integrazione `CatalogSyncTests.InstalledChangeAndNewHello_…`.
5. FE-10, AG-07 – `Catalog/ShellCatalogBuilder.cs` (solo installate, `games` prima, poi righe in ordine alfabetico, `SortOrder`, nome; immagini solo se il file c'è). Test: `ShellCatalogBuilderTests`.
6. SC-01, FE-11 – `MediaFolderAcl` in `Catalog/MediaCache.cs` (in `Wts`: ACL protetta, SYSTEM e Administrators controllo completo, SID del cliente `ReadAndExecute`), SID da `Identity/ClientAccountResolver.cs` (`NTAccount.Translate`); utente assente → avviso `client-user-missing`, cartella senza la voce del cliente. Test: `MediaFolderAclTests` (SID di prova `S-1-5-32-545`).
7. NF-09 – `Agent:Catalog:MaxItems` (500), `Agent:Media:MaxBytes` (5242880), `Agent:Installed:ScanIntervalMinutes` (10) in `AgentOptions`, validati e in `appsettings.json`; in `src/Underdome.Agent/Catalog` nessun limite scritto nel codice tranne quelli di forma allineati al server (lunghezze di nome/descrizione/riga, 10 matcher, 512 caratteri del comando).

Note e scostamenti:
- **Avviso in più `invalid-catalog`**: risposta non leggibile, oltre `MaxItems` voci o oltre 16 KiB per voce ammessa → catalogo intero rifiutato, resta quello in cache (il piano diceva solo "al massimo 500 voci").
- **Hash immagine non valido nella voce** (non minuscolo o non di 64 cifre) → voce scartata come `invalid-catalog-item`.
- **Regola 3 di 5.3** applicata anche alle voci con URI e nessun matcher (es. un launcher): conta il gestore registrato dello schema.
- **Comando nei log**: mai; gli avvisi riportano solo id della voce e motivo tecnico.
- `IAgentHttpClient` estratto da `AgentHttpClient` per i test con server finto.
- `ShellSupervisorProcessTests` (piano 040, cronometro reale 3 s) e' fallito una volta su tre nella suite completa, eseguita in parallelo con i test del server; da solo e nelle altre esecuzioni e' verde. Non dipende dal 039.

File toccati:
- Creati: `src/Underdome.Agent/Catalog/{LaunchCommandShape,CatalogStore,CatalogSync,MediaCache,InstalledDetector,InstalledScanner,ShellCatalogBuilder}.cs`, `src/Underdome.Agent/Identity/ClientAccountResolver.cs`; test: `tests/Underdome.Agent.Tests/Support/CatalogFakes.cs`, `tests/Underdome.Agent.Tests/Catalog/CatalogTests.cs`, `tests/Underdome.Agent.IntegrationTests/CatalogSyncTests.cs`.
- Modificati: `src/Underdome.Agent/Configuration/{AgentOptions,AgentOptionsValidator}.cs` (sezioni `Catalog`, `Media`, `Installed`; anche `Pipe` per il 041), `appsettings.json`, `Storage/{JournalSchema,IAgentJournal,AgentJournal,DataDirectories}.cs`, `Connection/{AgentHttpClient,IServerLink,ServerLink}.cs`, `Hosting/{AgentHostBuilder,AgentLog}.cs`; test: `Support/{LinkFakes,AgentTestSupport}.cs`, `tests/Underdome.Agent.IntegrationTests/Support/AgentHarness.cs`.

`testato` (2026-12-18, `qa-engineer`). Verifica indipendente dal piano: criteri 1 `CatalogSyncTests` (unitari e d'integrazione con riapertura del journal senza server), 2 `MediaCacheTests`, 3 `CatalogSyncTests.InvalidCommandAndInvalidMatcher_…`, 4 `InstalledDetectorTests` (anche radice di unità, D-34), `InstalledScannerTests` e `CatalogSyncTests.InstalledChangeAndNewHello_…`, 5 `ShellCatalogBuilderTests`, 6 `MediaFolderAclTests`, 7 ispezione di `src/Underdome.Agent/Catalog` (limiti da `AgentOptions`; restano solo le regole di forma allineate al server).

- Nessun rilevamento automatico dei giochi (D-33): l'agente valuta solo le voci del catalogo. Scostamenti (avviso `invalid-catalog`, regola 3 anche per voci con URI senza matcher) coerenti.
- Suite: `./scripts/ci.ps1` verde (build Release 0 avvisi; xUnit 2 450 passati, 0 falliti, 1 saltato [`PublishedStation_HasOnlyAllowedNativeBinaries_AndNoDrivers`, senza `artifacts/station`]: Domain 740, Agent 303, Agent.IntegrationTests 19, Shell 126, Server 1 262; Vitest 400 [design-system 90, client-ui 65, panel 245]; Pester 202, 0 falliti; PSScriptAnalyzer pulito); `dotnet test Underdome.sln` ripetuto 5 volte di fila: 5 su 5 verdi, ognuna con 2 450 passati, 0 falliti, 1 saltato.
- Da collaudare sul PC pilota: guida `docs/guides/pilot-m4-agent-shell.md` §12 (esiti in `docs/06-collaudo-pilota.md`): voce 4 e il passo 3 del piano (percorsi reali di eseguibili e launcher).

**Stato finale: `chiuso` (2026-12-29).** M4 chiusa: QA verificato, revisione di sicurezza approvata con riserve (rilievi rimandati a M6 in `docs/02-piano-di-lavoro.md`), prova generale tablet + PC di Max riuscita (`docs/06-collaudo-pilota.md`).

## Rilavoro dopo revisione M5

2026-12-29, `windows-agent-engineer`. Test instabile segnalato dal QA: `CatalogSyncTests.InstalledChangeAndNewHello_ServerUpdated_ReportedTwice` falliva circa 1 volta su 7 su `Assert.Equal(before + 1, scanner.ReportCount)`, perché una scansione di avvio o di `Hello` ancora in coda poteva mandare un `ReportInstalled` dopo la lettura di `before`.
- `src/Underdome.Agent/Catalog/InstalledScanner.cs`: le richieste al ciclo del servizio passano da `Request(reason)`, che conta quelle accodate e non finite; il ciclo chiama `RequestDone()` dopo ogni scansione. `internal Task WaitForIdleAsync(CancellationToken)` completa quando il conto è zero. Il comportamento del servizio non cambia: stesse richieste, stesso ordine, stessi invii.
- `tests/Underdome.Agent.IntegrationTests/CatalogSyncTests.cs`: `await scanner.WaitForIdleAsync(...)` prima di leggere `before`.

`testato` (2026-12-29, `qa-engineer`, ricontrollo del rilavoro). `CatalogSyncTests` eseguito 20 volte di fila (Debug, `--no-build`): 20 su 20 verdi, 2 passati e 0 falliti a ogni giro. `WaitForIdleAsync` conta solo le richieste accettate dal canale e si azzera dopo ogni scansione, anche fallita (`finally`). `./scripts/ci.ps1` verde: build Release 0 avvisi; xUnit 2 755 (2 754 passati, 0 falliti, 1 saltato `PublishedStation_HasOnlyAllowedNativeBinaries_AndNoDrivers`); Vitest 662 (design-system 101, client-ui 316, panel 245); Pester 259; PSScriptAnalyzer pulito.

**Rilavoro M5 chiuso (2026-12-29):** QA verificato, revisione di sicurezza approvata. Il piano resta `chiuso`.
