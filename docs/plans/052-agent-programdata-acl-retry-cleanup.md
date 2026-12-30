# 052 – Agente: cartelle protette in `%ProgramData%` (I-2) e "Riprova pulizia" da Pronta

## 1. Obiettivo

Chiudere il rilievo I-2 della revisione M4: la radice `%ProgramData%\Underdome` e la cartella `Cache` nascono e restano con ACL protetta; l'agente, che gira come SYSTEM, non segue mai collegamenti (junction, symlink) creati dal cliente e non riscrive ACL né cancella file fuori dalle sue cartelle. In più l'agente accetta "Riprova pulizia" anche quando localmente è già `Pronta` e ripete davvero la pulizia, così una postazione rimasta `Bloccata` solo sul server si sblocca con una pulizia vera (difesa in profondità del piano 050).

## 2. Requisiti

- Milestone: **M4**, casella 1 (servizio agente), correzioni prima della chiusura.
- **Cartelle**: **SC-01** (il cliente non ottiene azioni da SYSTEM), **SC-07** (nessun file del cliente sopravvive fuori dal profilo), **FE-11** (cache delle immagini leggibile dalla shell), **NF-09**, **D-31** (stesso principio: dati con ACL larga → non si parte).
- **"Riprova pulizia" da Pronta**: **SC-10**, **CV-02**, **D-22**, **AG-03**, **CV-01**.

## 3. Lato

**Postazione**: `src/Underdome.Agent`, `tests/Underdome.Agent.Tests`, `tests/Underdome.Agent.IntegrationTests`.

## 4. Implementatore

**`windows-agent-engineer`**. Dopo il **051** (stesso implementatore, file diversi; nessuna dipendenza tecnica). Indipendente da **050**. Il **053** (script d'installazione) usa la stessa struttura di ACL definita qui (5.1) e va fatto dopo.

## 5. Progettazione

### 5.1 Struttura e ACL delle cartelle (modalità `Wts`)

Radice = cartella padre di `Agent:DataDirectory` (predefinita `%ProgramData%\Underdome`).

| Cartella | Proprietario atteso | ACL (protetta, senza ereditarietà dal padre) |
| --- | --- | --- |
| Radice `…\Underdome` | SYSTEM o Administrators | SYSTEM e Administrators controllo completo (eredità a sottocartelle e file); SID del cliente `ReadAndExecute` **solo su questa cartella** (attraversamento) |
| `…\Underdome\Agent` (`DataDirectory`) | SYSTEM o Administrators | invariata (piano 036): solo SYSTEM e Administrators |
| `…\Underdome\Cache` (`CacheDirectory`) | SYSTEM o Administrators | come la radice: SYSTEM e Administrators completo; cliente `ReadAndExecute` solo su questa cartella |
| `…\Cache\media` | SYSTEM o Administrators | invariata (piano 039, `MediaFolderAcl`): SYSTEM e Administrators completo, cliente `ReadAndExecute` ereditato |

Nessun `Users`, `Authenticated Users`, `Everyone`, `INTERACTIVE`, `CREATOR OWNER` su nessuna delle quattro. Il SID del cliente viene da `IClientAccountResolver` (già esistente); se manca, nessuna voce per il cliente (come oggi per `media`).

**Validazione della configurazione** (`AgentOptionsValidator`, solo `Wts`): `CacheDirectory` deve avere la **stessa cartella padre** di `DataDirectory`; la radice non può essere la radice di un'unità né coincidere con `%ProgramData%`, `%ProgramFiles%` o `%SystemRoot%` → altrimenti codice 3 (EventId 1001 esistente). I valori restano configurabili (NF-09).

### 5.2 Preparazione sicura (`Storage/ProtectedDirectories.cs`)

Nuovo servizio che sostituisce la parte di creazione di `DataDirectories.Prepare` e di `MediaCache.PrepareDirectory` in `Wts`. Usa un'astrazione per i test, estendendo `IAclInspector` (o un nuovo `IFileSystemSecurity`) con:
- `bool IsReparsePoint(string path)` (`new DirectoryInfo(path).Attributes` / `FileInfo`, che legge il collegamento senza seguirlo);
- `SecurityIdentifier? GetOwner(string path)`;
- `bool MatchesExpected(string path, DirectorySecurity expected)` (confronto delle voci esplicite e del flag di protezione);
- `void CreateProtected(string path, DirectorySecurity security)` (`DirectoryInfo.Create(security)`: nasce già ristretta);
- `void ApplyProtected(string path, DirectorySecurity security)`.

Algoritmo, dall'alto verso il basso (radice → `Agent` → `Cache` → `media`), per ogni cartella:
1. **Non esiste** → `CreateProtected` con l'ACL di 5.1 (il padre è già stato verificato). **Mai** `Directory.CreateDirectory` sui padri (oggi `AclInspector.CreateRestricted` riga 36 e `MediaCache.PrepareDirectory` riga 147 creano i padri con l'ACL ereditata: da togliere).
2. **Esiste** → verifiche, in quest'ordine:
   - è un reparse point (junction, symlink, mount point) → **non sicura**;
   - il proprietario non è SYSTEM né Administrators → **non sicura**;
   - altrimenti, se l'ACL non è già quella attesa → `ApplyProtected`. `SetAccessControl` si chiama **solo** su cartelle verificate così: un cliente non può sostituirle con un collegamento, perché sono di SYSTEM/Administrators dentro un padre già protetto.
3. Esiti di una cartella **non sicura**:
   - radice o `Agent` → `AgentStartupException(InvalidConfiguration)`, codice 3, nuovo EventId `DataDirectoryUnsafe` (primo libero del blocco 10xx, oggi 1013) con percorso e motivo (`reparse-point`/`untrusted-owner`). Coerente con D-31 e con il controllo dell'ACL larga del piano 036;
   - `Cache` o `media` → (Q89, opzione A) l'agente **non tocca** la cartella: niente ACL, niente scaricamenti, niente cancellazioni, niente rilettura; `IMediaCache` passa in stato "non disponibile" (`TryGetFileName` restituisce sempre `null`, la shell mostra le voci senza immagini); log `Error` `CacheDirectoryUnsafe` (nuovo EventId, primo libero dopo `DataDirectoryUnsafe`) e un avviso al pannello `AgentError` con codice `unsafe-cache-directory` (una volta per avvio). La postazione funziona per il resto.
4. Il controllo dell'ACL larga di `Agent`, `agent.db`, `agent.settings.json`, `server-ca.cer` (piano 036) resta com'è, dopo questi passi.

In `CurrentUser` (sviluppo, `%LOCALAPPDATA%`) nessun cambiamento: niente ACL né controlli.

### 5.3 Cache delle immagini (`Catalog/MediaCache.cs`)

- `PrepareDirectory` usa l'esito di 5.2 (cartella pronta o non disponibile); `MediaFolderAcl.Apply` non chiama più `SetAccessControl` su una cartella esistente non verificata (oggi riga 74).
- **`Prune`** (oggi righe 196–222, `Directory.Delete(path, recursive: true)` e `File.Delete`): cancella **solo file regolari** direttamente in `media` (attributi senza `ReparsePoint`, non cartelle). Cartelle, junction e symlink non si cancellano né si attraversano: log `Warning` `MediaEntrySkipped` (nuovo EventId del blocco 15xx, primo libero) con il solo nome dell'elemento, al più una volta per nome per avvio.
- **`Rescan`** (oggi righe 329–348): considera solo file regolari; i file con `ReparsePoint` si saltano senza cancellarli.
- **`DownloadAsync`**: se `<sha>.<ext>` o `<sha>.<ext>.tmp` esistono come reparse point, non si scrive (log `MediaEntrySkipped`); altrimenti come oggi.

### 5.4 "Riprova pulizia" da Pronta (`Commands/StationCommandHandler.cs`)

Oggi `RetryCleanup` è ammesso solo con stato locale `Blocked`; da `Ready` restituisce `Rejected/not-allowed-in-state`, e la postazione resta `Bloccata` sul server se lì il riallineamento non è avvenuto (piano 050, Q85).

Nuova regola: il server emette `RetryCleanup` **solo** quando la postazione è `Bloccata` (`CommandService.IsStateAllowedForIssue`), quindi ricevere il comando dimostra che per il server la postazione è `Bloccata`. L'agente lo tratta così:

| Stato locale | Condizioni | Effetto |
| --- | --- | --- |
| `Blocked` | — | come oggi: `RetryCleanup` → `Cleaning`, pulizia dopo la risposta |
| `Ready` o `AccessRequested` | nessuna sessione locale aperta (`OpenSessionId` nullo) e `CleanupPending = 0` | **allineamento** come la famiglia A del piano 038: `ILocalStateStore.AlignAsync(StationTrigger.RetryCleanup, ActorType.Operator, expected: Cleaning, update: AccessRequestStatus = None, outcome: Succeeded)` nella stessa transazione; log `Warning` `RetryCleanupRealigned` (nuovo EventId del blocco 16xx, primo libero) con lo stato di partenza; poi la pulizia **vera** dopo la risposta (`StartCleanup`), con `CleanupStarted` e `CleanupSucceeded`/`CleanupFailed` come sempre |
| altri stati (`SessionOpen`, `InGame`, `Closing`, `Cleaning`, `Maintenance`, `Booting`, `Off`) | — | come oggi: `Rejected/not-allowed-in-state` |

Il server riceve `Succeeded` → `Bloccata → Pulizia` (piano 011), poi gli eventi della pulizia → `Pronta` oppure `Bloccata` (SC-10). Nessuno sblocco senza una pulizia eseguita: con `PartialCleanupAcknowledged = false` la pulizia ripetuta termina in `CleanupFailed("cleanup-incomplete")` e la postazione resta `Bloccata` (Q69).

Nessuna modifica alla macchina a stati di `Underdome.Domain`: l'allineamento forzato usa il meccanismo esistente di `AlignAsync` (stato atteso imposto con avviso quando la macchina locale rifiuta il trigger).

### 5.5 File da creare e modificare

- **Creare**: `src/Underdome.Agent/Storage/ProtectedDirectories.cs`; test `tests/Underdome.Agent.Tests/Storage/ProtectedDirectoriesTests.cs`, estensioni di `Catalog/MediaCacheTests.cs`, `Commands/CommandProcessorTests.cs` (o `StationCommandHandlerTests.cs`).
- **Modificare**: `Storage/{AclInspector,DataDirectories}.cs`, `Catalog/MediaCache.cs`, `Configuration/AgentOptionsValidator.cs`, `Commands/StationCommandHandler.cs`, `Hosting/{AgentLog,AgentHostBuilder}.cs`.
- Dopo la chiusura la sessione principale aggiorna `docs/04-progettazione-tecnica.md` §3 ("journal … ACL solo SYSTEM e Administrators": aggiungere radice e `Cache` protette, nessun reparse point seguito) e il piano 038 (nota su `RetryCleanup` da `Pronta`).

## 6. Criteri di accettazione

1. In `Wts`, con radice assente, l'agente crea radice, `Agent`, `Cache` e `media` con le ACL di 5.1, senza alcun istante con l'ACL ereditata da `%ProgramData%`; nessuna voce per `Users`, `Authenticated Users`, `Everyone`, `INTERACTIVE`, `CREATOR OWNER`. [SC-01, SC-07]
2. Radice o `Agent` che sono reparse point, o con proprietario diverso da SYSTEM/Administrators → codice 3 con EventId `DataDirectoryUnsafe`, nessuna scrittura, nessun cambio di ACL. [SC-01, D-31]
3. `Cache` o `media` reparse point o con proprietario non fidato → nessun `SetAccessControl`, nessuna cancellazione, nessuno scaricamento; immagini non disponibili, log `CacheDirectoryUnsafe`, avviso `unsafe-cache-directory` al pannello; il resto dell'agente funziona. [SC-01, FE-11] (secondo Q89)
4. Su cartelle esistenti e sicure l'ACL si riapplica solo se diversa da quella attesa. [SC-01]
5. `Prune` e `Rescan` non cancellano né seguono reparse point e non cancellano cartelle; un file regolare non referenziato viene ancora cancellato; i file regolari validi vengono ancora trovati. [SC-01, FE-11]
6. Configurazione `Wts` con `CacheDirectory` fuori dalla radice di `DataDirectory`, o radice uguale a una cartella di sistema o alla radice di un'unità → codice 3. [NF-09]
7. In `CurrentUser` nessun controllo e nessuna ACL, come oggi. [Q70]
8. `RetryCleanup` con stato locale `Ready` o `AccessRequested`, senza sessione e senza pulizia in corso → `Succeeded`, stato `Cleaning` salvato insieme all'esito, avviso nel log, poi pulizia vera con i suoi eventi. Con stato `SessionOpen`, `InGame`, `Closing`, `Cleaning`, `Maintenance` → `Rejected/not-allowed-in-state`. [D-22, SC-10, AG-03]
9. Flusso completo (server in memoria): server `Bloccata`, agente `Pronta`; "Riprova pulizia" → server `Pulizia` → `Pronta` con consenso alla pulizia parziale, `Bloccata` senza consenso. [SC-10, CV-02, CV-01]

## 7. Casi di test

### Automatici (PC di sviluppo, senza toccare `%ProgramData%`: cartelle temporanee e astrazioni finte)

| Criterio | Tipo | Input | Atteso |
| --- | --- | --- | --- |
| 1 | xUnit `ProtectedDirectoriesTests` (`IFileSystemSecurity` finto che registra le chiamate) | radice assente | sequenza: `CreateProtected(radice)`, `CreateProtected(Agent)`, `CreateProtected(Cache)`, `CreateProtected(media)`; nessun `Directory.CreateDirectory` sui padri; ACL attese di 5.1. Trait `SC-01` |
| 1 | xUnit (cartella temporanea reale, ACL vere) | `CreateProtected` su una cartella temporanea | `GetAccessControl`: protetta, solo SYSTEM, Administrators e il SID di prova; nessun gruppo ampio. Trait `SC-07` |
| 2 | xUnit (teoria, finto) | radice reparse point; radice con proprietario `S-1-5-21-…-1001`; `Agent` reparse point | `AgentStartupException` codice 3, log `DataDirectoryUnsafe` con motivo; nessuna `ApplyProtected`/`CreateProtected` dopo la verifica fallita. Trait `SC-01`, `D-31` |
| 2 | xUnit (cartella temporanea reale) | junction creata dal test in una cartella temporanea con `cmd /c mklink /J` (non richiede privilegi; se il comando non è disponibile il test si salta con motivo) | `IsReparsePoint` vero sulla junction, falso sulla cartella normale; `GetOwner` della cartella temporanea uguale all'utente del test. Trait `SC-01` |
| 3 | xUnit (finto) | `media` reparse point; `Cache` con proprietario non fidato | nessuna `ApplyProtected` su `Cache`/`media`; `IMediaCache` non disponibile; `TryGetFileName` sempre `null`; `DownloadMissingAsync` senza richieste HTTP; avviso `unsafe-cache-directory` una volta. Trait `FE-11` |
| 4 | xUnit (finto) | cartelle esistenti sicure con ACL già attesa; poi con ACL diversa | nessuna `ApplyProtected` nel primo caso; una nel secondo. Trait `SC-01` |
| 5 | xUnit `MediaCacheTests` (cartella temporanea) | in `media`: file valido referenziato, file valido non referenziato, sottocartella `x` con un file dentro, file di nome sbagliato; elemento segnalato come reparse point dal finto | cancellati solo il file non referenziato e quello di nome sbagliato; sottocartella e reparse point intatti con `MediaEntrySkipped`; `Rescan` trova il solo file valido. Trait `SC-01` |
| 6 | xUnit `AgentOptionsTests` (teoria) | `Wts` con `CacheDirectory = D:\Altro\Cache`; `DataDirectory = C:\Agent` (radice = `C:\`); radice = `%ProgramData%` | codice 3. Trait `NF-09` |
| 7 | xUnit | `CurrentUser` | nessuna chiamata al finto delle ACL. Trait `Q70` |
| 8 | xUnit `CommandProcessorTests` (journal reale) | `RetryCleanup` con stato `Ready`; con `AccessRequested`; con `Ready` e `CleanupPending = 1`; con `SessionOpen`; con `Cleaning` | `Succeeded` + `Cleaning` + `RetryCleanupRealigned` + pulizia avviata (×2); `Rejected/not-allowed-in-state` (×3). Esito e stato nella stessa transazione (rilettura del journal dopo un errore simulato tra le due scritture: entrambi presenti o entrambi assenti). Trait `D-22`, `AG-03` |
| 9 | xUnit integrazione `ClientFlowTests` (server in memoria) | server `Blocked`, journal dell'agente `Ready` (stato divergente costruito dal test); il gestore emette `RetryCleanup`; consenso `true`, poi lo stesso con consenso `false` | server `Blocked → Cleaning → Ready`; senza consenso `Blocked → Cleaning → Blocked` con avviso `CleanupFailed`. Trait `SC-10`, `CV-02` |

Casi obbligatori di `billing-rules`: non applicabili.

### Collaudo sul PC pilota (con l'utente, dopo `security-reviewer`)

1. Prima dell'installazione: se esiste, rimuovere `C:\ProgramData\Underdome` (il pilota non ha ancora dati utili). Installazione (piani 046 e 053), avvio del servizio.
2. `icacls C:\ProgramData\Underdome`, `…\Cache`, `…\Cache\media`, `…\Agent`: ACL di 5.1, voci protette (nessuna `(I)` ereditata da `ProgramData`).
3. Da utente cliente: `echo x > C:\ProgramData\Underdome\x.txt` e `mkdir C:\ProgramData\Underdome\Cache\media2` → accesso negato.
4. La shell mostra le copertine del catalogo (lettura di `media` con l'attraversamento della radice e di `Cache`).
5. Prova del rifiuto: a servizio fermo, da amministratore, rinominare `Cache\media` e creare al suo posto una junction (`mklink /J`) verso una cartella di prova vuota; avviare il servizio → avviso `unsafe-cache-directory` sul pannello, nessuna modifica all'ACL della cartella di prova (`icacls` prima e dopo uguali), immagini assenti nella shell. Ripristinare.
6. "Riprova pulizia" da `Pronta`: sezione "Riprova pulizia (piani 050, 052, 056)" di `docs/guides/pilot-m4-agent-shell.md`, con l'agente aggiornato (il collaudo del 050 con il cavo staccato prima di premere era sbagliato, piano 056 §5.5).

## 8. Vincoli e rischi

- **Attraversamento delle cartelle**: la shell (utente cliente) legge `media` attraverso radice e `Cache`. Si dà al cliente `ReadAndExecute` solo su queste due cartelle (non ereditato), che permette di elencarne il contenuto ma non di scrivere. Se il collaudo mostrasse che basta il privilegio "Ignora controllo incrociato" (assegnato di norma a tutti), la voce si potrà togliere in un piano successivo.
- **TOCTOU**: `SetAccessControl` segue i reparse point; la protezione sta nel verificare prima tipo e proprietario e nel fatto che un utente standard non può sostituire una cartella di SYSTEM dentro un padre protetto. Sulle installazioni già esistenti dove la radice è stata creata con l'ACL ereditata (nessuna, oggi: il pilota non è installato) eventuali file lasciati dal cliente restano; la guida pilota chiede di cancellare la radice prima dell'installazione.
- **Propagazione dell'ACL**: riapplicare l'ACL della radice propaga le voci ereditabili ai figli che ereditano; `Agent`, `Cache` e `media` sono protette e non cambiano. Per questo l'ACL si riapplica solo se diversa.
- **Codice 3 e riavvii**: radice o `Agent` non sicure fermano l'agente (come oggi l'ACL larga, D-31) e il servizio riparte in ciclo con il ripristino del piano 046: è un caso di manomissione che richiede l'amministratore. `Cache`/`media` non fermano l'agente (Q89).
- **Privilegi (SC-01)**: solo API .NET standard di ACL e attributi dei file, nessun P/Invoke nuovo.
- **Anticheat**: nessun impatto.
- **"Riprova pulizia" da Pronta**: ripete una pulizia già riuscita; la pulizia è idempotente (piano 038), costa qualche secondo. Non si allarga ad altri stati.
- **Segreti**: nei log solo percorsi delle cartelle dell'agente e nomi di file della cache, mai contenuti.
- Revisione **`security-reviewer`**: sì (ACL, operazioni da SYSTEM sul file system, stati della postazione).

## 9. Fuori ambito

- Ambiente dei processi e shell (piano 051).
- Lato server della correlazione di "Riprova pulizia" (piano 050).
- Creazione della radice da parte dello script d'installazione (piano 053).
- Pulizia di contenuti estranei trovati nella radice su installazioni vecchie.

## 10. Domande decise

| # | Domanda | Proposta consigliata | Alternative |
| --- | --- | --- | --- |
| Q89 | **Cosa fa l'agente se la cartella `Cache` o `media` è stata manomessa** (collegamento verso un'altra cartella o creata dal cliente)? | **(A) Non la tocca e continua senza immagini**: nessuna ACL, nessuna cancellazione, nessuno scaricamento; errore nel registro e avviso "cartella della cache non sicura" sul pannello. La postazione resta usabile (le copertine mancano). Per la radice e per `Agent`, che contengono token e journal, l'agente invece non parte (codice 3), come già succede con un'ACL troppo larga. | **(B) Codice 3 anche per `Cache`/`media`**: più rigido, ma la postazione resta senza agente e senza shell finché un amministratore non interviene, per una cartella che contiene solo immagini. **(C)** L'agente cancella il collegamento (solo il collegamento, non la destinazione) e ricrea la cartella: si ripara da solo, ma è proprio il tipo di operazione da SYSTEM su oggetti del cliente che il revisore chiede di evitare. |

## 11. Stato

`approvato` (2026-12-18). Risposte dell'utente: Q89 = A (tutte le opzioni consigliate, approvate in blocco).

`implementato` (2026-12-18, `windows-agent-engineer`). Note di implementazione:

| Criterio | Dove |
| --- | --- |
| 1, 4 | `src/Underdome.Agent/Storage/ProtectedDirectories.cs`: `IFileSystemSecurity` + `WindowsFileSystemSecurity` (attributi da `FileInfo.Attributes`, che non segue i collegamenti; `DirectoryInfo.Create(security)`; `SetAccessControl` solo dopo le verifiche), `ProtectedDirectories.PrepareDataDirectories` (radice, `Agent`) e `PrepareCacheDirectories` (`Cache`, `media`), ACL `TraversableAcl`/`AgentAcl`/`MediaFolderAcl.Build`; `Storage/DataDirectories.cs` (Wts: niente più `Directory.CreateDirectory` sui padri né su `Cache`); `Storage/AclInspector.cs` (tolto `CreateRestricted`) |
| 2 | `ProtectedDirectories` → `AgentStartupException` codice 3, `AgentLog.DataDirectoryUnsafe` (1013) con motivo `reparse-point`/`untrusted-owner`/`not-a-directory` |
| 3 | `Catalog/MediaCache.cs`: `PrepareDirectory` usa `PrepareCacheDirectories`; se falso `IsAvailable = false`, `TryGetFileName` → `null`, nessuno scaricamento né `Prune`; avviso `unsafe-cache-directory` una volta per avvio; `AgentLog.CacheDirectoryUnsafe` (1014). `MediaFolderAcl.Apply` tolto (resta `Build`) |
| 5 | `MediaCache.Prune` (solo file regolari, mai `Directory.Delete`), `Rescan` (salta i reparse point), `DownloadAsync` (non scrive se `<sha>.<ext>` o `.tmp` sono reparse point); `AgentLog.MediaEntrySkipped` (1817), una volta per nome per avvio |
| 6 | `Configuration/AgentOptionsValidator.CheckDataRoot` (solo Wts) |
| 7 | `CurrentUser`: `DataDirectories` crea le cartelle senza ACL, `MediaCache` come prima |
| 8 | `Commands/StationCommandHandler.cs` (`RetryCleanup` da `Ready`/`AccessRequested` senza sessione né `CleanupPending` → `AlignAsync(..., Cleaning, AccessRequestStatus = None, esito)` + `AgentLog.RetryCleanupRealigned` (1609) + `StartCleanup` dopo la risposta) |
| 9 | `tests/Underdome.Agent.IntegrationTests/RetryCleanupRealignFlowTests.cs` |

Registrazioni: `IFileSystemSecurity`, `IClientAccountResolver` (spostato da runtime a core, serve anche a `enroll`) e `ProtectedDirectories` in `AgentHostBuilder.AddAgentCore`.

Scelte e scostamenti:
- Le cartelle di un gruppo (radice+`Agent`, `Cache`+`media`) si **verificano tutte prima** di qualunque creazione o ACL: se `media` è un collegamento non si tocca neanche `Cache`; se `Agent` non è sicura non si riapplica l'ACL della radice (più restrittivo del par. 5.2, coerente con il criterio 3).
- `Agent` esistente con ACL diversa da quella attesa **e** aperta a gruppi ampi → codice 3 `DataDirectoryAclTooBroad` (1003) senza riparare, come nel piano 036; se diversa ma non larga si riapplica.
- Motivo aggiuntivo `not-a-directory` (un file al posto della cartella).
- EventId di `MediaEntrySkipped`: **1817** (blocco 181x degli eventi della cache delle immagini), non 15xx come scritto nel par. 5.3, dove il 15xx è il blocco dei comandi.
- Validatore: la radice non può essere `ProgramData`, `Program Files` o `Windows` (cartelle note del sistema, non variabili d'ambiente) né la radice di un'unità; `Cache` nella stessa radice.

Test aggiunti: `tests/Underdome.Agent.Tests/Storage/ProtectedDirectoriesTests.cs`, `Catalog/MediaCacheProtectionTests.cs`, `Configuration/AgentOptionsDataRootTests.cs`, `Commands/RetryCleanupRealignTests.cs`, `tests/Underdome.Agent.IntegrationTests/RetryCleanupRealignFlowTests.cs`; supporto: `FakeFileSystemSecurity` (`Support/AgentTestSupport.cs`), `Kit(faults:)`, `CommandKit.StationLogger`. Test esistenti adattati: `CommandProcessorTests` (il caso `RetryCleanup` da `Ready` ora è `SessionOpen`), `AgentOptionsTests`/`EnrollCommandTests` (registrano il file system finto in Wts), `MediaFolderAclTests` (usa `CreateProtected`).

`testato` (2026-12-18, `qa-engineer`): tutti i criteri automatici verificati; test esistenti e il nuovo `tests/Underdome.Agent.Tests/Storage/QaDataRootAclCoherenceTests.cs` (stesse voci SDDL dello script, cartella con l'ACL dello script già attesa per l'agente, junction reale con destinazione sparita come radice → codice 3 senza ricreare la destinazione). `ci.ps1` verde e 3 ripetizioni di `dotnet test -c Release` verdi. Criteri da collaudare sul PC pilota: voci 11–16 di `docs/06-collaudo-pilota.md`.

**Stato finale: `chiuso` (2026-12-29).** M4 chiusa: QA verificato, revisione di sicurezza approvata con riserve (rilievi rimandati a M6 in `docs/02-piano-di-lavoro.md`), prova generale tablet + PC di Max riuscita (`docs/06-collaudo-pilota.md`).
