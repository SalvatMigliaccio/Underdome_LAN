# 078 – Agente: controllo mirato dei reindirizzamenti con salto dal pannello (I-3), radici e file dei launcher (M-1, M-2), cancellazione sicura

## 1. Obiettivo

Correggere la pulizia del 071 secondo la revisione di sicurezza di M6: il passo `InspectProfileRedirections` controlla solo le variabili ricavate dal profilo e le cartelle di sistema (non più `Path` né variabili generiche) e si può saltare su richiesta esplicita del gestore (I-3); le radici dei launcher non possono avere antenati collegati né stare in `ProfilesDirectory`/`ProgramData` (M-1); più file di Steam e pulizia di Ubisoft Connect, con test SC-09 anche per EA app e Ubisoft Connect (M-2); finestra TOCTOU della cancellazione ridotta e documentata.

## 2. Requisiti

- Milestone **M6**, caselle 3 e 4 e "Rilievi di sicurezza" (revisione dei piani 069–075: **I-3**, **M-1**, **M-2**, osservazioni qa su `Fonts` e su `SafeTreeDeleter`).
- **SC-06**, **SC-07**, **SC-09**, **SC-10**, **AG-05**, **AG-12**, **CV-02**, **D-22**, **NF-09**, **Q118** (effetto cambiato dalla decisione del 2026-12-30).

## 3. Lato

**Postazione**: `src/Underdome.Agent`, test in `tests/Underdome.Agent.Tests`; guida `docs/guides/pilot-m6-lockdown.md` §6.

## 4. Implementatore

**`windows-agent-engineer`**. Dopo **076** (`RetryCleanupPayload` in `Underdome.Contracts`) e **077** (stessi file: `ClientSidGuard`, `CommandErrorCodes`, `AgentLog`). Il **081** (pannello) invia il payload.

## 5. Progettazione

### 5.1 I-3: valori controllati da `InspectProfileRedirections`

`RegistryUserHiveReader` legge le stesse tre chiavi; cambia la valutazione in `InspectProfileRedirectionsStep`:

| Chiave | Valori controllati | Regola |
| --- | --- | --- |
| `…\Explorer\User Shell Folders` | tutti | percorso (dopo l'espansione di oggi) dentro la cartella del profilo; **nessuna eccezione** |
| `…\Explorer\Shell Folders` | tutti | come sopra; unica eccezione `Fonts` = `%windir%\Fonts`, **solo in questa chiave** (osservazione qa: oggi vale per qualunque chiave) |
| `Environment` | solo l'elenco chiuso `CheckedEnvironmentVariables` (costante di sicurezza, non configurabile) | vedi sotto; **ogni altro nome si ignora** (`Path`, `OneDrive`, variabili dei giochi o degli installatori) |

`CheckedEnvironmentVariables` e regole (confronto dei nomi senza maiuscole):
- `USERPROFILE`, `APPDATA`, `LOCALAPPDATA`, `TEMP`, `TMP`: il valore intero (nessuna divisione per `;`: un `;` = non verificabile = reindirizzato), espanso come oggi, dentro la cartella del profilo.
- `HOMEDRIVE`, `HOMEPATH`: se almeno uno è nell'hive, `HOMEDRIVE` + `HOMEPATH` (dall'hive o, se manca, dal valore ricavato del 070) dentro la cartella del profilo.
- `PUBLIC`: se presente, espanso deve coincidere con `PublicDirectory` ricavato (070); altrimenti reindirizzato.
- `HOMESHARE`: se presente e non vuoto → reindirizzato (cartella di rete).
- `USERNAME`, `USERDOMAIN`, `LOGONSERVER`: non sono percorsi, ignorati.

Nel log restano solo chiave e nome del valore, mai il valore. Hive non caricato → riuscito come oggi.

### 5.2 I-3: salto del controllo su richiesta del gestore

- `CommandProcessor` (validazione del payload): `RetryCleanup` ammette `null` oppure `RetryCleanupPayload { SkipRedirectionCheck: true }`; `RetryCleanupPayload(false)` → `malformed`.
- `StationCommandHandler`, caso `RetryCleanup` (sia da `Bloccata` sia nel riallineamento da `Pronta`/`Richiesta` del 052): con `SkipRedirectionCheck = true` imposta in `CleanupRunState` un "salto richiesto" **prima** di avviare la pulizia.
- `CleanupRunState.BeginCleanup(now)` sposta il salto richiesto nella pulizia corrente e lo azzera (vale per **una sola** esecuzione); se la pulizia non parte (stato diverso da `Cleaning`) il salto si scarta. Mai salvato nel journal: dopo un riavvio dell'agente la pulizia ripetuta (CV-02) fa il controllo.
- `InspectProfileRedirectionsStep`: la guardia del SID (077) gira comunque; poi, se il salto vale per la pulizia corrente, nessuna lettura dell'hive, `Warning` nuovo `ProfileRedirectionCheckSkipped` (EventId nel blocco della pulizia, con l'id del comando) e passo riuscito. Tutti gli altri passi invariati (logout, eliminazione del profilo, launcher, nuovo accesso).

### 5.3 M-1: radici delle voci `LauncherData`

- `LauncherDataRules.CheckRoot` (validatore, codice 3, e difesa in profondità nel cleaner): `Root` uguale **o dentro** `ProfilesDirectory` o `ProgramData` → rifiutata (oggi solo l'uguaglianza). `Program Files`, `Program Files (x86)` restano rifiutate solo se uguali (Steam e Ubisoft stanno dentro).
- `LauncherDataCleaner.CleanAsync`: prima degli schemi, ogni antenato di `Root` dalla prima cartella sotto la radice dell'unità fino a `Root` compresa si legge con `SafeTreeDeleter.GetAttributesNoFollow`; un reparse point → voce fallita (`launcher-clean-failed`, nuovo `Warning` `LauncherDataRootLinked` con launcher e profondità, mai percorsi). Antenato mancante → launcher non installato (salto come oggi).

### 5.4 M-2: file dei launcher

`appsettings.json` (NF-09, valori di partenza da confermare sul pilota):

```json
"LauncherData": [
  { "Launcher": "Steam", "Root": "C:\\Program Files (x86)\\Steam",
    "Patterns": [ "config\\loginusers.vdf", "config\\config.vdf", "config\\SteamAppData.vdf", "config\\coplay_*.vdf", "ssfn*", "config\\avatarcache", "userdata", "logs" ] },
  { "Launcher": "Ubisoft Connect", "Root": "C:\\Program Files (x86)\\Ubisoft\\Ubisoft Game Launcher",
    "Patterns": [ "cache\\ownership", "cache\\settings", "cache\\club", "cache\\conversations", "logs" ] }
]
```

- **EA app**: nessuna voce iniziale. I dati di accesso noti stanno nel profilo (`%LOCALAPPDATA%\Electronic Arts\EA Desktop`, `%LOCALAPPDATA%\EADesktop`) e spariscono al passo 4; i dati di EA in `C:\ProgramData` non si possono configurare per via di M-1 (Q131 = A). Il collaudo SC-09 decide se serve altro.
- Ubisoft Connect `savegames` (salvataggi per utente nella cartella d'installazione) **non** è nell'elenco iniziale: cancellarli senza la sincronizzazione nel cloud completata farebbe perdere progressi; si decide dopo il collaudo (§7.2).
- Skill `launcher-integration` non toccata da questo piano (la aggiorna la sessione principale dopo il collaudo).

### 5.5 Cancellazione sicura (`SafeTreeDeleter`, osservazione qa)

Enumerazione per handle (`FILE_FLAG_OPEN_REPARSE_POINT`, `GetFileInformationByHandleEx`, `SetFileInformationByHandle`) **non** adottata: richiede tre import nativi nuovi e le API gestite non aprono cartelle per handle senza seguire i collegamenti. Al suo posto:
- in `DeleteCore`, dopo l'elenco dei figli di una cartella e prima di cancellarli, gli attributi della cartella si rileggono senza seguire il collegamento; se ora è un reparse point o non è più una cartella → `IOException` (il chiamante applica il nuovo tentativo e poi il proprio codice d'errore);
- **rischio residuo documentato** in §8 e nel commento della classe: resta una finestra tra la rilettura e la cancellazione di ciascun figlio. I passi 4 e 5 girano dopo il logout verificato del passo 3 (nessun processo del cliente in esecuzione), quindi nessuno del cliente può scambiare cartelle in quel momento.

### 5.6 File

- **Modificare**: `Cleanup/{InspectProfileRedirectionsStep,CleanupContracts,CleanupRunner,LauncherDataCleaner,SafeTreeDeleter}.cs`, `Commands/{CommandProcessor,StationCommandHandler}.cs`, `Configuration/AgentOptionsValidator.cs`, `Hosting/AgentLog.cs`, `appsettings.json`; test `InspectProfileRedirectionsStepTests`, `CommandProcessorTests`, `StationCommandHandlerTests`, `CleanupRunnerTests`, `LauncherDataCleanerTests`, `SafeTreeDeleterTests`, `LauncherCleanupScenarioTests`, `AgentOptionsTests`.
- Guida §6: §6.2 SC-09 anche per EA app e Ubisoft Connect; §6.3 caso "Riprova senza controllo cartelle" e caso `Path` dell'utente verso `D:\`.

## 6. Criteri di accettazione

1. `Path`, `OneDrive` e ogni variabile fuori da `CheckedEnvironmentVariables` in `HKCU\Environment`, anche verso `D:\` o UNC, non fanno fallire il passo. [SC-06, Q118]
2. Le variabili dell'elenco e le cartelle di `User Shell Folders`/`Shell Folders` fuori dal profilo → `profile-redirected`, senza cancellare nulla fuori dal profilo. [SC-06]
3. L'eccezione `Fonts` vale solo in `Shell Folders`; in `User Shell Folders` `Fonts` fuori dal profilo → `profile-redirected`. [SC-06]
4. Un `RetryCleanup` con `SkipRedirectionCheck = true` salta il controllo per una sola pulizia, con `Warning` nel log; guardia del SID e passi 3–6 invariati; dopo un riavvio a metà la pulizia ripetuta controlla di nuovo; `RetryCleanupPayload(false)` → `malformed`. [D-22, SC-10, CV-02]
5. `Root` dentro `ProfilesDirectory` o `ProgramData` → codice 3; un antenato di `Root` che è un collegamento → `launcher-clean-failed` senza cancellare nulla. [SC-07, NF-09]
6. Steam: cancellati anche `config\SteamAppData.vdf`, `config\coplay_*.vdf`, `logs`; Ubisoft Connect: schemi di §5.4; test SC-09 anche per EA app e Ubisoft Connect. [SC-09]
7. Una cartella che diventa collegamento tra l'elenco e la cancellazione dei figli fa fallire l'operazione senza toccare la destinazione. [SC-07]
8. Nessun import nativo nuovo; nessun valore del registro nei log. [AG-12]

## 7. Casi di test

### 7.1 Automatici (interfacce finte, file solo in cartelle temporanee)

| Criterio | Tipo | Input | Atteso |
| --- | --- | --- | --- |
| 1 | xUnit `InspectProfileRedirectionsStepTests` (teoria) | `Environment\Path=D:\Games\bin;C:\Users\c\AppData\Local\Microsoft\WindowsApps`; `Environment\OneDrive=D:\x`; `Environment\GAME_HOME=\\srv\g` | riuscito ×3. Trait `SC-06` |
| 2 | stessa | `Environment\TEMP=D:\t`; `APPDATA=%USERPROFILE%\AppData\Roaming`; `TMP=C:\Users\c\AppData\Local\Temp;D:\x`; `HOMEPATH=\Games` (senza `HOMEDRIVE`); `PUBLIC=D:\Pub`; `HOMESHARE=\\srv\h`; `User Shell Folders\Personal=D:\Doc` | `profile-redirected`; riuscito; `profile-redirected` ×5. Trait `SC-06` |
| 3 | stessa | `Shell Folders\Fonts=C:\Windows\Fonts`; `User Shell Folders\Fonts=C:\Windows\Fonts` | riuscito; `profile-redirected`. Trait `SC-06` |
| 4 | xUnit `CommandProcessorTests` | `RetryCleanup` con `null`; con `RetryCleanupPayload(true)`; con `RetryCleanupPayload(false)` | valido; valido; `malformed`. Trait `AG-03` |
| 4 | xUnit `CleanupRunnerTests` + `InspectProfileRedirectionsStepTests` | salto richiesto + hive con `TEMP=D:\t`; seconda pulizia senza nuovo comando; salto richiesto con stato non `Cleaning`; salto con guardia che rifiuta | riuscito senza lettura dell'hive e `Warning`; `profile-redirected`; salto scartato; `client-account-rejected` (guardia prima del salto). Trait `D-22` |
| 4 | xUnit (journal reale) | salto richiesto, riavvio simulato dopo il passo 3 | pulizia ripetuta con controllo attivo. Trait `CV-02` |
| 5 | xUnit `AgentOptionsTests`, `LauncherDataCleanerTests` | `Root=C:\ProgramData\EA Desktop`; `Root=C:\Users\Public\x`; radice temporanea con un antenato giunzione verso una cartella esterna | codice 3 ×2; `launcher-clean-failed`, cartella esterna intatta. Trait `SC-07` |
| 6 | xUnit `LauncherCleanupScenarioTests` (teoria, un caso per launcher) | **Steam** con i nuovi file; **Ubisoft Connect** cartella d'installazione finta (`cache\ownership\x`, `cache\settings\y`, `savegames\1\s.sav`, `games\g.exe`) più profilo con `AppData\Local\Ubisoft Game Launcher`; **EA app** profilo con `AppData\Local\Electronic Arts\EA Desktop` e `AppData\Local\EADesktop`; casi di Epic, Riot, Battle.net, Discord invariati | nessun file di accesso rimasto; `savegames` e `games` intatti; libreria intatta. Trait `SC-09` |
| 7 | xUnit `SafeTreeDeleterTests` (punto di prova interno tra elenco e cancellazione) | cartella sostituita da una giunzione verso una cartella esterna dopo l'elenco | `IOException`, cartella esterna intatta. Trait `SC-07` |
| 8 | xUnit `ArchitectureTests`, logger finto | elenco import; log del passo 2 | invariato; nessun valore del registro nei messaggi. Trait `AG-12` |

Casi `billing-rules`: non applicabili.

### 7.2 Collaudo sul PC pilota (con il 072 installato, prima di AppLocker in Enforce; guida §6)

1. Da cliente: `setx PATH "%PATH%;D:\Giochi\bin"` → fine sessione → `Pronta` (prima del 078 restava Bloccata).
2. Da cliente: `setx TEMP D:\tmp` → fine sessione → `Bloccata` con `profile-redirected`; nel pannello (081) "Riprova senza controllo cartelle" con conferma → `Pronta`; nel log `ProfileRedirectionCheckSkipped`; `D:\tmp` ancora presente (atteso: il gestore lo verifica e lo cancella a mano).
3. SC-09 per **EA app** e **Ubisoft Connect** come per gli altri launcher (071 §7.2): accesso con "ricordami", fine sessione, nessun account collegato alla sessione dopo; ricerca dei file del launcher fuori dal profilo (in particolare `C:\ProgramData\EA Desktop`, `C:\ProgramData\Electronic Arts`, cartella d'installazione di Ubisoft Connect): annotare i file rimasti e se contengono dati di accesso; per Ubisoft, se `savegames` va pulito.
4. Steam: dopo la fine sessione `config\SteamAppData.vdf` e `config\coplay_*.vdf` assenti, Steam parte senza account.

## 8. Vincoli e rischi

- **Effetto di Q118 cambiato**: le variabili generiche e `Path` puntate fuori dal profilo non bloccano più la postazione; i file che il cliente vi scrive non si cancellano (come prima, ma ora senza avviso). Accettato dall'utente ("controllo mirato + uscita").
- **Salto dal pannello**: lascia sul disco i file del cliente fuori dal profilo (SC-06); limitato a `profile-redirected` dal server (076), con conferma (081) e audit.
- **TOCTOU residuo** in `SafeTreeDeleter` (§5.5): accettato perché il cliente è già disconnesso; da rivalutare se in futuro la pulizia girasse con la sessione aperta.
- **Percorsi dei launcher** (Ubisoft, Steam) da confermare sul pilota; il cambio non richiede codice.
- **Anticheat**: nessun impatto (solo registro in lettura e file dopo il logout).
- Revisione **`security-reviewer`**: sì.

## 9. Fuori ambito

- Contratto e server (076), pannello (081), lockdown (079, 080).
- Dati di EA app in `ProgramData` (Q131), salvataggi di Ubisoft Connect.
- Corsa tra accesso automatico e passi 3–4 (Q132).

## 10. Domande aperte

| # | Domanda | Proposta consigliata | Alternative |
| --- | --- | --- | --- |
| Q131 | **I dati di EA app fuori dal profilo stanno in `C:\ProgramData` (EA Desktop, licenze), ma M-1 vieta radici `LauncherData` dentro `ProgramData`.** | **(A) Tenere il divieto (come deciso per M-1)**: per EA app nessuna voce fuori dal profilo; il collaudo SC-09 (§7.2 punto 3) verifica se in `ProgramData` restano dati di accesso; se sì, nuovo piano. | **(B) Ammettere radici dentro `ProgramData` solo se protette** (proprietario SYSTEM, Administrators o TrustedInstaller, nessun diritto di scrittura per Users, Authenticated Users, Everyone o il cliente; controllo all'avvio della pulizia): pulisce anche EA, ma allenta M-1. |
| Q132 | **Nuovo rischio emerso dalla lettura del codice del 071 (non della revisione): con `ForceAutoLogon` Winlogon fa un nuovo accesso del cliente subito dopo il logout del passo 3, quindi il passo 3 potrebbe non vedere mai "nessuna sessione" (`logoff-failed`) o il passo 4 trovare il profilo di nuovo in uso (`profile-delete-failed`).** | **(A) Verificarlo per primo sul pilota** (071 §7.2 punto 2, guida §6.1: tempi tra logout, nuovo accesso ed eliminazione nel log 1610–1633); se si presenta, un piano dedicato (per esempio l'agente che sospende l'accesso automatico tra i passi 3 e 5). Nessuna modifica in questo piano. | **(B) Correggere subito** con un piano agente + lockdown che sospende `AutoAdminLogon` durante i passi 3–5 e lo riattiva prima del passo 6: va prima capito come far ripartire l'accesso automatico dalla schermata di accesso già mostrata. |

Il piano è scritto con Q131 = A e Q132 = A: nessuna delle due blocca l'implementazione.

## 11. Stato

`testato` (2026-12-30, `qa-engineer`). Verifica qa: criteri 1–8 coperti dai test esistenti più RetryCleanupSkipTests.WithSkip_SameCommandRedelivered_IdempotentNoSecondSkip (comando con salto riconsegnato: esito dal journal, nessun secondo salto). Scenari SC-09 dai dati in TestData/launcher-scenarios.json (nessuna stringa nel codice dei test). EA app, Ubisoft Connect, Q132 da collaudare sul PC pilota (guida §6).

Prima: `implementato` (2026-12-30, `windows-agent-engineer`). Prima: `approvato` (2026-12-30, decisioni dell'utente sotto).

Nota di implementazione:
- **5.1** `InspectProfileRedirectionsStep`: costanti delle tre chiavi (usate anche da `RegistryUserHiveReader`), `CheckedEnvironmentVariables` (elenco chiuso), valore intero per `USERPROFILE`/`APPDATA`/`LOCALAPPDATA`/`TEMP`/`TMP` (un `;` = reindirizzato; valore vuoto = non verificabile = reindirizzato), `HOMEDRIVE`+`HOMEPATH` insieme (nome nel log `HOMEDRIVE+HOMEPATH` se entrambi presenti), `PUBLIC` uguale alla cartella pubblica ricavata (assente = reindirizzato), `HOMESHARE` non vuoto = reindirizzato; `Fonts` solo in `Shell Folders`. `User Shell Folders`/`Shell Folders` come prima (elementi separati da `;`, valori che non sono percorsi ignorati); una chiave sconosciuta si tratta come `User Shell Folders`.
- **5.2** `CleanupRunState`: `RequestRedirectionCheckSkip(commandId)`, `BeginCleanup` sposta il salto nella pulizia corrente, `DiscardRedirectionCheckSkip` nel `finally` di `CleanupRunner.RunAsync` (salto scartato se la pulizia non parte e azzerato a fine pulizia). `StationCommandHandler` imposta il salto nel lavoro dopo la risposta, subito prima di avviare la pulizia (da Bloccata e nel riallineamento del 052); comando rifiutato = nessun salto. `CommandPayloads`: `RetryCleanup` → `null` o `RetryCleanupPayload { SkipRedirectionCheck: true }`. EventId **1635** `ProfileRedirectionCheckSkipped` (Warning, id del comando).
- **5.3** `LauncherDataRules.IsInsideProtectedRoot` (ProgramData, ProfilesDirectory) usato dal validatore e dal cleaner (difesa in profondità: `LauncherDataInvalid` con motivo `root-protected`); il cleaner riceve `SystemFolders`. Catena degli antenati letta senza seguire i collegamenti; EventId **1636** `LauncherDataRootLinked` (launcher e profondità).
- **5.4** `appsettings.json` come da piano; commento di `appsettings.Local.json.example` aggiornato.
- **5.5** `SafeTreeDeleter`: rilettura degli attributi dopo l'elenco dei figli (`IOException`), rischio residuo nel commento della classe; overload interno con un punto di prova per i test (parametro, nessuno stato statico).
- Nessun codice d'errore nuovo (nessun impatto su `PanelReasonCodesTests`); nessun import nativo nuovo.
- **Scostamento nei test**: durante la build l'antivirus del PC di sviluppo (Microsoft Defender) ha messo in quarantena l'assembly `Underdome.Agent.Tests.dll` quando conteneva come stringhe l'elenco completo dei file di accesso dei launcher (Steam, Ubisoft, EA, Discord). I file degli scenari SC-09 sono stati spostati in `tests/Underdome.Agent.Tests/Cleanup/TestData/launcher-scenarios.json` (copiato nell'output) e `AgentOptionsTests` verifica le voci di `appsettings.json` senza ripetere gli schemi (li verifica lo scenario, che usa le voci reali di `appsettings.json` con la radice spostata nella cartella temporanea). L'assembly dell'agente non contiene questi nomi (stanno in `appsettings.json`). Da tenere presente sul PC pilota: se l'antivirus segnalasse `appsettings.json` o l'agente, va annotato.
- Guida §6: passo 2 e 5 aggiornati, EventId 1634–1636, §6.1 punto 0 (verifica Q132 per prima), §6.2 EA app e Ubisoft Connect, §6.3 casi f (`Path` verso `D:\`) e g ("Riprova senza controllo cartelle").

## Decisioni dell'utente (2026-12-30)

- I-3 ("controllo mirato + uscita"): controllare solo le variabili ricavate dal profilo (USERPROFILE, APPDATA, LOCALAPPDATA, TEMP, TMP, HOMEPATH…) e le cartelle di sistema (`Shell Folders`/`User Shell Folders`), ignorando `Path` e le variabili generiche; il gestore può fare "Riprova pulizia" saltando il controllo, con conferma esplicita. Eccezione `Fonts` ristretta alle sole `Shell Folders`.
- M-1: controllare ogni antenato di `Root` come reparse point e rifiutare `Root` dentro `ProfilesDirectory` o `ProgramData`.
- M-2: altri file di Steam (`config\SteamAppData.vdf`, `config\coplay_*.vdf`, `logs`) e pulizia di EA app e Ubisoft Connect, con test SC-09 anche per loro.
- Osservazione qa su `SafeTreeDeleter`: enumerazione per handle se fattibile con API ammesse, altrimenti residuo documentato (scelto il secondo, §5.5).
- Correggere subito, in M6.

Q131 = A e Q132 = A confermate dall'utente (2026-12-30): divieto su ProgramData mantenuto (verifica nel collaudo SC-09); rientro immediato con ForceAutoLogon da verificare per primo sul pilota, piano dedicato se succede.

## Rilavoro dopo la revisione delle correzioni (decisione dell'utente, 2026-12-30)

- m4: `CleanLauncherDataStep` verifica prima di cancellare che non ci siano sessioni del cliente (`ClientSessions.Find(...)` vuoto), altrimenti `launcher-clean-failed`.
- Rimandati: m3 (altri gruppi privilegiati vietati per SID), m6 (avviso per uscite ripetute della shell, mutex occupabile).
- m4 implementato (2026-12-30): `CleanLauncherDataStep` chiama `ClientSessions.Find(...)` prima di cancellare; con sessioni del cliente presenti fallisce con `launcher-clean-failed` e log 1637 `LauncherDataClientSessionPresent` (solo il numero di sessioni). In `CurrentUser` invariato (passo saltato). Test in `LauncherDataCleanerTests` (`Step_ClientSessionPresent_*`, `Step_NoClientSession_CleansAsBefore`, `Step_CurrentUserMode_*`).

Revisione di sicurezza di m1/m2/m4 (2026-12-30): approvata. Riserve minori annotate, nessun codice ora: (1) con ForceAutoLogon il cliente potrebbe rientrare tra il controllo delle sessioni e la cancellazione dei file dei launcher: coperto dalla verifica Q132 sul pilota e dal piano dedicato se succede; (2) `ClientSessions.Find` ignora una sessione con utente `null` (errore WTS transitorio): da trattare come "non verificabile" in un piano futuro.

- ricontrollo QA m1/m2/m4: verificato (2026-12-30, `qa-engineer`; CI locale `scripts/ci.ps1` verde).

**Stato finale: `chiuso` (2026-12-30).** M6 chiusa nello sviluppo: QA "verificato", revisione di sicurezza approvata (con riserve annotate). Collaudo sul PC pilota: `docs/guides/pilot-m6-lockdown.md`.
