# 015 – Backup giornaliero del database

## 1. Obiettivo

Ogni giorno, a un orario configurabile, il server copia in modo consistente il database (`VACUUM INTO`) e la cartella `media\` su una destinazione esterna (chiavetta o cartella) e in una copia locale, verifica la copia, tiene almeno 30 giorni di storico e registra l'esito, con un avviso se il backup fallisce o la destinazione manca.

## 2. Requisiti

- Milestone: **M2**, casella "Backup giornaliero (SV-03)".
- **SV-03** (backup giornaliero su chiavetta o cartella esterna, ≥ 30 giorni di storico), **NF-04** (nessuna perdita di sessioni: copia consistente, verificata), **NF-06** (esito nel registro), **NF-09** (orario, destinazione e conservazione da configurazione).

## 3. Lato

**Server** (`src/Underdome.Server/Backup`, test in `tests/Underdome.Server.Tests`).

## 4. Implementatore

**`server-engineer`**. Dipende solo da **009**; può andare in parallelo con 010–014 (registrazione con `AddUnderdomeBackup()`, una riga in `Program.cs`).

## 5. Progettazione

### 5.1 Opzioni (`Backup:*`, validate all'avvio)

| Chiave | Default (`appsettings.json`) | Note |
| --- | --- | --- |
| `Backup:DailyAtLocalTime` | `05:00` | ora di Roma (`Server:TimeZone`, piano 014) (Q33) |
| `Backup:Destination` | `""` | percorso assoluto esterno (es. `E:\UnderdomeBackup`), impostato in `appsettings.Local.json` sul tablet; vuoto → solo copia locale + avviso `BackupDestinationMissing` una volta al giorno |
| `Backup:ExpectedVolumeLabel` | `""` | se valorizzato, la destinazione vale solo se il volume ha questa etichetta (protegge da una lettera di unità finita su un'altra chiavetta, Q34) |
| `Backup:LocalDirectory` | `backups` | già definita nel piano 009, relativa alla cartella dati |
| `Backup:RetentionDays` | `30` | destinazione esterna; minimo accettato 30 (SV-03) |
| `Backup:LocalRetentionDays` | `7` | copia locale |
| `Backup:CatchUpAfterHours` | `24` | all'avvio, se l'ultimo backup riuscito è più vecchio, ne fa uno subito |
| `Backup:StartupDelaySeconds` | `120` | attesa prima del recupero all'avvio |
| `Backup:IncludeMedia` | `true` | |

### 5.2 Componenti

| File | Contenuto |
| --- | --- |
| `Backup/BackupRunner.cs` (`IBackupRunner.RunAsync(BackupTrigger trigger, CancellationToken) → BackupOutcome`) | esegue un backup (5.3); un solo backup alla volta (`SemaphoreSlim` d'istanza) |
| `Backup/BackupScheduler.cs` (`BackgroundService`) | calcola il prossimo orario in ora di Roma con `TimeProvider`; recupero all'avvio (`CatchUpAfterHours`); ora legale come per le sveglie (piano 014: ora inesistente → primo minuto valido, ora doppia → una volta) |
| `Backup/BackupRetention.cs` | rotazione (5.4), pura sulla lista dei file + `TimeProvider` |
| `Backup/IFileSystem.cs` | astrazione minima (esistenza cartella, etichetta del volume, spazio libero, copia, spostamento, cancellazione) per simulare chiavetta assente e disco pieno nei test |

### 5.3 Esecuzione

1. Nome: `underdome-<yyyyMMdd-HHmmss>.db`, orario **locale di Roma** nel nome (leggibile da Max), contenuto in UTC come sempre.
2. `VACUUM INTO @path` su una connessione dedicata (parametro, non concatenazione) verso un file temporaneo `*.tmp` nella **copia locale**. `VACUUM INTO` produce un file consistente anche con il servizio in uso (WAL).
3. Verifica: apertura in sola lettura del file e `PRAGMA integrity_check` = `ok`; conteggio righe di `Sessions` e `SessionEvents` uguale a quello letto nella stessa transazione di lettura prima della copia; SHA-256 del file in `<nome>.db.sha256`.
4. Rinomina atomica `*.tmp` → `*.db` nella copia locale.
5. Destinazione esterna valida (esiste, etichetta corrispondente se richiesta, spazio libero ≥ 2 × dimensione del file): copia in `<Destination>\<nome>.db.tmp`, verifica SHA-256, rinomina in `.db`, copia del `.sha256`.
6. `media\` (se `IncludeMedia` e la cartella esiste): copia **incrementale** in `<Destination>\media\` (i nomi dei file sono SHA-256, quindi un file già presente con lo stesso nome non si ricopia); nessuna cancellazione nella destinazione. Fino a M3 la cartella è vuota o assente.
7. **Non** si copia `certs\` (Q17: i file DPAPI non servono su un'altra macchina).
8. Esito: `AuditEntry` `BackupSucceeded` (nome, dimensione, durata, destinazione sì/no) o `BackupFailed` (fase e messaggio, senza percorsi di segreti); avviso `BackupFailed` o `BackupDestinationMissing` (al più uno per giorno per tipo); log `Information`/`Error`. I file `*.tmp` di un tentativo fallito vengono cancellati.

### 5.4 Rotazione

Dopo un backup riuscito, separatamente per destinazione esterna e copia locale: si cancellano i file `underdome-*.db` (con il loro `.sha256`) **più vecchi di** `RetentionDays`/`LocalRetentionDays`, ricavando la data dal nome, **ma solo se** restano almeno `RetentionDays` backup riusciti più recenti (con la chiavetta assente per una settimana non si perde lo storico). I file che non rispettano lo schema del nome non si toccano mai. Le copie `pre-migration-*` (piano 009) seguono la stessa regola ma con conservazione di 90 giorni (`Backup:PreMigrationRetentionDays`).

### 5.5 Ripristino (procedura manuale nella guida)

Aggiungere a `docs/guides/server-install.md`: fermare il servizio; spostare `db\underdome.db*` in una cartella di riserva; verificare lo SHA-256 del backup scelto; copiarlo come `db\underdome.db`; avviare il servizio (le migrazioni mancanti si applicano da sole, piano 009); controllare `/health` e l'ultimo `AuditEntry`. Dopo un ripristino gli agenti possono avere eventi già confermati che il server non ha più: il piano 013 lo rileva (`sequence-ahead`) e lo segnala.

### 5.6 Collaudo sul tablet (con l'utente)

1. Chiavetta inserita, etichetta impostata (es. `UNDERDOME-BK`), `Backup:Destination` e `Backup:ExpectedVolumeLabel` in `appsettings.Local.json`.
2. Verificare che l'account `NT SERVICE\UnderdomeServer` possa scrivere sulla chiavetta (exFAT/FAT32 non hanno ACL; NTFS va concesso).
3. Impostare temporaneamente `DailyAtLocalTime` a qualche minuto dopo, riavviare il servizio, controllare i file su chiavetta e in `backups\`.
4. Togliere la chiavetta e ripetere: copia locale presente, avviso `BackupDestinationMissing` nel database.
5. Prova di ripristino su una copia (non sul database vero) con la procedura di 5.5.

## 6. Criteri di accettazione

1. All'orario configurato (ora di Roma) parte un backup al giorno; all'avvio, se l'ultimo riuscito ha più di `CatchUpAfterHours`, ne parte uno dopo `StartupDelaySeconds`. [SV-03]
2. Il file di backup è una copia consistente e verificata (`integrity_check` = `ok`, conteggi uguali, SHA-256 corrispondente in locale e sulla destinazione). [SV-03, NF-04]
3. Il backup funziona con il server in uso (scritture concorrenti durante `VACUUM INTO`). [NF-04]
4. Destinazione assente, con etichetta diversa o senza spazio → copia locale comunque, avviso e registro; nessun file `*.tmp` lasciato. [SV-03]
5. Rotazione: restano almeno 30 giorni di storico sulla destinazione; i file più vecchi si cancellano solo se ci sono almeno 30 backup più recenti; i file estranei non si toccano. [SV-03]
6. `media\` copiata in modo incrementale; `certs\` mai copiata. [SV-03, regola 5 CLAUDE.md]
7. Ogni esito è in `AuditEntries`; un fallimento crea un avviso `BackupFailed`. [NF-06]
8. Orario, destinazione, etichetta e conservazione vengono solo dalla configurazione; `RetentionDays < 30` impedisce l'avvio. [NF-09, SV-03]
9. Collaudo sul tablet (utente): passi 1–5 di 5.6. [SV-03]

## 7. Casi di test

| Criterio | Tipo | Input | Atteso |
| --- | --- | --- | --- |
| 1 | xUnit `BackupSchedulerTests` (`FakeTimeProvider`) | ora 04:59:30 Roma → avanzamento a 05:00:05; ultimo backup di 25 h fa all'avvio; ultimo di 2 h fa | un backup; recupero dopo 120 s; nessun recupero. Trait `SV-03` |
| 2 | xUnit `BackupRunnerTests` (`TestDatabase` con sessioni ed eventi) | `RunAsync` con destinazione su cartella temporanea | file `.db` in locale e destinazione; `integrity_check` `ok`; conteggi uguali; SHA-256 uguale al file `.sha256`. Trait `SV-03`, `NF-04` |
| 3 | xUnit | inserimenti continui di `SessionEvents` da un'altra connessione durante `RunAsync` | backup valido; nessuna eccezione di blocco; il database originale resta scrivibile. Trait `NF-04` |
| 4 | xUnit (`IFileSystem` finto) | destinazione inesistente; etichetta `ALTRA`; spazio libero 1 KB; errore a metà copia | copia locale presente; avvisi `BackupDestinationMissing` / `BackupFailed`; nessun `*.tmp` residuo. Trait `SV-03` |
| 5 | xUnit `BackupRetentionTests` | 45 file giornalieri; 45 file ma gli ultimi 20 giorni senza backup (chiavetta assente); file `foto.db` e `underdome-xx.db` | 30 tenuti (15 cancellati); nel secondo caso nessuna cancellazione oltre il necessario per tenerne 30; estranei intatti. Trait `SV-03` |
| 6 | xUnit | `media\` con 3 file, poi 1 in più; cartella `certs\` presente | primo backup 3 file, secondo solo il nuovo; nessun `certs` nella destinazione. Trait `SV-03` |
| 7 | xUnit | esiti dei test 2 e 4 | `AuditEntry` `BackupSucceeded`/`BackupFailed`; avviso `BackupFailed` al più uno al giorno. Trait `NF-06` |
| 8 | xUnit | `RetentionDays = 7`; `DailyAtLocalTime = "25:00"` | avvio rifiutato (codice 3). Trait `NF-09` |
| 9 | Collaudo sul tablet (utente) | passi di 5.6 | file su chiavetta, avviso senza chiavetta, ripristino su copia riuscito; esito annotato nel piano |

Casi obbligatori di `billing-rules`: non applicabili.

## 8. Vincoli e rischi

- **Chiavetta**: la lettera di unità può cambiare; l'etichetta del volume (Q34) evita di scrivere su una chiavetta diversa. Il backup sulla chiavetta non è cifrato (Q35): la chiavetta va tenuta al sicuro come la cassa.
- **Contenuto del database**: nessun segreto in chiaro (token e codici solo come hash; i PIN di M3 come PBKDF2). Gli hash dei PIN su una chiavetta persa sono attaccabili offline: per questo Q35 resta aperta per M3.
- **Spazio**: con 11 postazioni il database resta piccolo (MB); 30 copie sono trascurabili. La copia locale protegge anche quando manca la chiavetta.
- **Account del servizio**: da verificare la scrittura sulla chiavetta (passo 2 di 5.6, Q10).
- Nessun impatto su anticheat.

## 9. Fuori ambito

- Backup dei certificati (Q17) e delle chiavi di Data Protection (M3).
- Ripristino automatico o dal pannello; avviso nel pannello (M3).
- Backup verso rete o cloud (SV-04: solo LAN).

## 10. Stato

`approvato` (2026-12-10). L'utente ha approvato in blocco tutte le proposte delle domande aperte (Q01–Q35), comprese le correzioni alla progettazione Q06 (`AgentRestarted`, D-26), Q28 (`BeginCleanup`, D-27) e Q26 (`Lock`, D-28). Q33: 05:00 ora di Roma confermato dall'utente.

**`implementato, in attesa di qa-engineer`** (2026-12-10, `server-engineer`). Codice in `src/Underdome.Server/Backup/` (`BackupOptionsValidator`, `BackupFileNames`, `BackupSchedule`, `BackupScheduler`, `BackupRunner`, `BackupRetention`, `IFileSystem` + `PhysicalFileSystem`, `BackupOutcome`, `BackupLog` EventId 1150–1158, `AddUnderdomeBackup`) e `src/Underdome.Server/Time/ServerTimeZone.cs` (`Server:TimeZone`); una riga in `Program.cs` (`AddUnderdomeBackup`, dopo `AddUnderdomePersistence`); chiavi `Backup:*` e `Server:TimeZone` in `appsettings.json`, esempio della chiavetta in `appsettings.Local.json.example`. Del piano 009 sono cambiati solo: le proprietà aggiunte a `BackupOptions` (`Persistence/DatabaseOptions.cs`, come previsto dal suo commento) e le costanti `BackupSucceeded`/`BackupFailed` in `AuditActions`. Nessun pacchetto nuovo, `Directory.Packages.props` non toccato. Test in `tests/Underdome.Server.Tests/Backup/` (`BackupScheduleTests`, `BackupSchedulerTests`, `BackupRetentionTests`, `BackupRunnerTests`, `BackupOptionsTests`, `BackupStartupTests`, `BackupHarness` con `FakeFileSystem`) e `Support/TimerTimeProvider.cs`. Guida: passo 12 (chiavetta, collaudo, ripristino) e tabella dei valori in `docs/guides/server-install.md`; §2 "Backup" di `docs/04-progettazione-tecnica.md` aggiornata. `./scripts/ci.ps1`: OK (Domain 654, Agent 2, Server 253, Vitest 13 + 3 + 4, Pester 52; 0 falliti, 0 avvisi). Scostamenti dalla progettazione:
- 5.3 punto 3, conteggi "nella stessa transazione di lettura": non realizzabile, SQLite rifiuta `VACUUM INTO` dentro una transazione (`cannot VACUUM from within a transaction`, verificato). Sulla connessione dedicata si leggono i conteggi di `Sessions` e `SessionEvents` (una sola istruzione) subito prima e subito dopo `VACUUM INTO`; quelli della copia devono stare fra i due (uguali se nessuno scrive). Vale perché le due tabelle non perdono righe. Alternativa scartata: `BEGIN IMMEDIATE` per tutta la copia, che bloccherebbe le scritture degli agenti.
- `Server:TimeZone` (piano 014 non ancora fatto): definito qui in `Time/ServerTimeZone.cs` (`ServerOptions`, `ServerTimeZone` con `ToLocal`/`ToUtc` e la regola dell'ora legale di Q31, validatore all'avvio → codice 3), registrato con `AddUnderdomeServerTimeZone`, che si può chiamare più volte: il 014 lo riusa senza duplicarlo.
- `Backup:MediaDirectory` (`media`, relativo alla cartella dati) aggiunto: nessuna chiave esistente indicava la cartella dei media (NF-09). Se coincide con la cartella dei certificati (`Tls:CertificateDirectory`) o la contiene, i media non si copiano (fase `media`, `BackupFailed`): `certs\` non finisce mai sulla chiavetta (Q17).
- Rotazione: il numero minimo di backup più recenti da tenere è uguale ai giorni della destinazione (30 sulla chiavetta, 7 nella copia locale; con 30 anche in locale la copia locale terrebbe 30 giorni). Copie `pre-migration-*`: regola letterale "90 giorni e almeno 90 copie più recenti", che in pratica non ne cancella quasi mai: **da confermare** con l'utente (alternativa: 90 giorni tenendo sempre almeno l'ultima).
- Esiti: destinazione vuota, cartella mancante o etichetta diversa → `BackupSucceeded` con `copiedToDestination = false` + avviso `BackupDestinationMissing`; spazio insufficiente, errore di copia/verifica sulla destinazione o sui media → `BackupFailed` (con `localCopyCreated = true`) + avviso `BackupFailed`. "Un avviso al giorno" = nessun avviso dello stesso tipo dalla mezzanotte di Roma. Il recupero all'avvio considera solo gli `BackupSucceeded`.
- Aggiunte: all'inizio di ogni backup si cancellano i `underdome-*.db.tmp` lasciati da un tentativo interrotto (crash), in locale e sulla destinazione; la copia sulla destinazione fa `Flush(true)` prima della rinomina; la pianificazione aspetta l'avvio completo dell'host (`ApplicationStarted`) prima di leggere il database, così con un avvio fallito non apre connessioni (problema aperto del pool, piano 008); attese a passi di al più 1 minuto, con l'ora riletta dal `TimeProvider` (cambio d'ora o sospensione del tablet). Connessioni di `VACUUM INTO` e della verifica senza pool, chiuse sempre (`await using`).
- `FakeTimeProvider` del piano: sostituito da `Support/TimerTimeProvider.cs` (stessa funzione, nessun pacchetto in più).

Collaudo sul tablet (criterio 9): _da eseguire_ (guida, passo 12.2).

## Domande decise

| # | Domanda | Decisione (proposta approvata) |
| --- | --- | --- |
| Q33 | **Orario, destinazione e conservazione del backup.** Ci servono anche gli orari di apertura della sala. | Ogni giorno alle **05:00** (ora di Roma, sala chiusa e tablet acceso), più un recupero all'avvio se l'ultimo backup ha più di 24 h. Destinazione: **chiavetta USB dedicata** con etichetta `UNDERDOME-BK`, cartella `\UnderdomeBackup`; più una **copia locale** sempre in `C:\ProgramData\Underdome\Server\backups\` (7 giorni). Conservazione sulla chiavetta **30 giorni**, copie prima delle migrazioni 90 giorni. Se la sala è aperta alle 05:00, indicaci un orario di chiusura. |
| Q34 | **Chiavetta assente o lettera di unità cambiata.** | Destinazione riconosciuta da percorso **ed** etichetta del volume; se manca o non corrisponde: copia locale comunque, avviso `BackupDestinationMissing` (uno al giorno) e nessun file scritto altrove. |
| Q35 | **Cifratura del backup.** | **No** nell'MVP: il database non contiene segreti in chiaro e la chiavetta resta in sala. Da riconsiderare in M3, quando ci saranno gli hash dei PIN (eventuale cifratura con una password che conservi tu, non DPAPI, altrimenti il backup non si ripristina su un altro tablet). |

**Decisione dell'utente (2026-12-10), da applicare:** le copie `pre-migration-*` si cancellano dopo 90 giorni tenendo sempre almeno l'ultima (non più "almeno 90 più recenti"). Aggiornare `BackupRetention` e i test relativi.

**Applicata (2026-12-10):** `BackupRetention.SelectPreMigrationForDeletion` cancella le copie `pre-migration-*` oltre 90 giorni tenendo sempre l'ultima (`PreMigrationMinimumKept = 1`); test aggiornati. `ci.ps1` verde (Server 311).

**Verifica `qa-engineer` (2026-12-10): esito verificato.** Criteri 1–8 passati (criterio 9 da collaudare sul tablet con chiavetta reale, guida §12). Aggiunti 5 test in `tests/Underdome.Server.Tests/Backup/QaBackupTests.cs` (corruzione destinazione, concorrenza `SemaphoreSlim`, confine `pre-migration-*` 90 giorni / `PreMigrationMinimumKept = 1`, `IncludeMedia = false`, `MediaDirectory` che contiene `certs\`); allineata la nota su `pre-migration-*` in `docs/guides/server-install.md`.

**Stato finale: `chiuso` (2026-12-10).** Verificato da `qa-engineer`; non richiede `security-reviewer` (Q02). Collaudo fisico su chiavetta USB sul tablet (criterio 9) da eseguire con l'utente.
