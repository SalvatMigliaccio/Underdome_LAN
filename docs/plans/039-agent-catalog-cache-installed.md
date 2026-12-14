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
