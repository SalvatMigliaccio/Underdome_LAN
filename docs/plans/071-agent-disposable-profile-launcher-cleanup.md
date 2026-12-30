# 071 – Agente: profilo del cliente usa-e-getta e pulizia mirata dei launcher

## 1. Obiettivo

Completare il percorso di pulizia del 038 con i passi di M6: logout del cliente, eliminazione del suo profilo Windows, pulizia dei file dei launcher fuori dal profilo, attesa di un nuovo accesso con profilo nuovo. Con l'elenco completo dei passi la pulizia può riuscire senza il consenso `PartialCleanupAcknowledged` (Q69); un passo fallito porta, come oggi, a `Bloccata` con avviso (SC-10).

## 2. Requisiti

- Milestone **M6**, caselle 3 (profilo usa-e-getta e pulizia mirata, test per Steam, Epic, Riot, Battle.net, Discord) e 4 (non torna Pronta se la pulizia fallisce).
- **AG-05**, **SC-06**, **SC-07**, **SC-09**, **SC-10**, **CV-02**, **AG-04**, **AG-12**, **D-19**, **D-21**, **D-22**, **D-26**, **NF-09**, **Q69**; N-2 (pulizia calcolata dalla cartella del profilo).

## 3. Lato

**Postazione**: `src/Underdome.Agent`, test in `tests/Underdome.Agent.Tests` e `tests/Underdome.Agent.IntegrationTests`; guida `docs/guides/pilot-m6-lockdown.md` §6.

## 4. Implementatore

**`windows-agent-engineer`**. Dipende da **070** (`IClientProfileLocator`). Il collaudo sul pilota richiede il **072** (accesso automatico con `ForceAutoLogon`).

## 5. Progettazione

### 5.1 Cosa esiste già (038, 045, 050, 052, 056)

`CleanupRunner` con passi a nome, tempo massimo, `CleanupPending` nel journal, ripetizione dopo un riavvio (CV-02), `CleanupFailed(codice)` → `Bloccata` + avviso (SC-10), "Riprova pulizia" da Bloccata/Pronta/Richiesta (D-22, 052), riallineamento sul server (050, 056). Il pannello mostra `Bloccata` e un avviso generico (il motivo arriva con il 075). Manca: i passi veri e la regola di completezza.

### 5.2 Passi nuovi (`CleanupStepNames`, Q116 = A)

Ordine canonico (il validatore rifiuta un ordine diverso, codice 3):

| # | Nome | Cosa fa | Codici di errore |
| --- | --- | --- | --- |
| 1 | `CloseClientApplications` | esistente (045) | `apps-still-running` |
| 2 | `InspectProfileRedirections` | con la sessione ancora aperta, legge in `HKU\<SID>` le chiavi `…\Explorer\User Shell Folders`, `…\Explorer\Shell Folders` e `Environment`; ogni valore che è un percorso (dopo l'espansione con le variabili ricavate del 070) deve stare dentro la cartella del profilo. Hive non caricato (nessuna sessione) → passo riuscito con `Information`. Non cancella mai nulla fuori dal profilo | `profile-redirected` (Q118 = A) |
| 3 | `LogoffClientSession` | tutte le sessioni dell'utente cliente (anche disconnesse, `WTSEnumerateSessionsW` + nome utente) → `WTSLogoffSession(…, wait: true)`; poi attende che non ne resti nessuna (controllo ogni 500 ms). Nessuna sessione → riuscito | `logoff-failed` |
| 4 | `DeleteClientProfile` | profilo dal localizzatore (070) **prima**; `DeleteProfileW(sid)` con nuovi tentativi ogni 2 s su `ERROR_SHARING_VIOLATION`/`ERROR_ACCESS_DENIED`/`ERROR_BUSY` fino al tempo massimo; poi verifica: nessuna `ProfileList\<SID>` né `<SID>.bak`, cartella catturata assente. Cartella rimasta → cancellazione gestita ricorsiva che rimuove i reparse point come collegamenti senza seguirli, solo dentro la cartella catturata; se resta qualcosa → errore. Nessun profilo → riuscito | `profile-delete-failed`, `profile-remnants` |
| 5 | `CleanLauncherData` | voci di `Agent:Cleanup:LauncherData` (§5.4) | `launcher-clean-failed` |
| 6 | `AwaitFreshClientSession` | attende una sessione del cliente (accesso automatico) con profilo valido, non temporaneo e con cartella creata dopo l'inizio del passo 4 (tolleranza 5 s) | `fresh-session-timeout`, `temporary-profile` (Q117 = A) |

**Guardie del SID** (passi 2–4 e 6): SID = `IClientAccountResolver` (nome configurato); rifiutato (errore `profile-delete-failed` e `Error` nel log) se è un SID noto (`S-1-5-18/19/20`), non è un account locale della macchina (`S-1-5-21-<dominio della macchina>-RID`), ha RID 500 o RID < 1000. La cancellazione non esce mai da `ProfilesDirectory` (regole del 070).

**Modalità `CurrentUser`** (sviluppo): i passi 2–6 si saltano con `Information` `CleanupStepSkippedDevMode` e il percorso **non** conta come completo, quindi in sviluppo vale ancora il consenso (Q69). Nessun passo tocca mai il profilo dello sviluppatore.

**Tempi massimi per passo**: nuova sezione `Agent:Cleanup:StepTimeouts` (nome → secondi, 1..900) che prevale su `StepTimeoutSeconds`; predefiniti in `appsettings.json`: `LogoffClientSession` 60, `DeleteClientProfile` 120, `AwaitFreshClientSession` 300.

### 5.3 Regola di completezza (sostituisce il solo Q69)

`CleanupStepNames.CompleteSet` = i sei passi. Se `Agent:Cleanup:Steps` li contiene tutti (in `Wts`), la pulizia riuscita porta a `Pronta` senza consenso; il consenso eventualmente presente si ignora con `Information`. Altrimenti resta la regola del 038 (`cleanup-incomplete` senza consenso). `appsettings.json` versionato elenca i sei passi; il PC di sviluppo continua a usare `appsettings.Local.json` con `CloseClientApplications` e il consenso.

### 5.4 Pulizia dei launcher fuori dal profilo (`Cleanup/LauncherDataCleaner.cs`)

Configurazione (NF-09):

```json
"LauncherData": [
  { "Launcher": "Steam", "Root": "C:\\Program Files (x86)\\Steam",
    "Patterns": [ "config\\loginusers.vdf", "config\\config.vdf", "ssfn*", "config\\avatarcache", "userdata" ] }
]
```

- `Root` assoluto e locale; se non esiste (launcher non installato) la voce si salta con `Information`. `Patterns` relativi, senza `..`, caratteri jolly `*`/`?` solo nell'ultimo segmento; file e cartelle (cartelle cancellate ricorsivamente, reparse point rimossi come collegamenti, mai seguiti).
- Validatore (`Wts`, codice 3): `Root` non radice di un'unità, non dentro `Windows`, non uguale a `ProgramData`, `Program Files`, `Program Files (x86)`, `ProfilesDirectory` o alla radice dei dati dell'agente; nessuno schema vuoto o `*` da solo.
- Errore di cancellazione → un nuovo tentativo dopo 1 s → `launcher-clean-failed`; nel log nome del launcher e schema, mai nomi di file trovati.
- Epic, Riot, Battle.net e Discord non hanno voci iniziali: i loro dati di accesso stanno nel profilo (skill `launcher-integration`) e spariscono con il passo 4. Se il collaudo SC-09 trova file fuori dal profilo, si aggiunge una voce in configurazione, senza codice. L'elenco iniziale di Steam è un punto di partenza da confermare sul pilota (§7.2).

### 5.5 Avvio e "Riprova pulizia"

Nessuna modifica alla macchina a stati: all'accensione (D-21) la pulizia fa logout della sessione dell'accesso automatico, elimina il profilo e attende il nuovo accesso (l'avvio diventa più lungo: annotato). "Riprova pulizia" (D-22) ripete tutti i passi; ognuno è idempotente (nessuna sessione, nessun profilo → riuscito).

### 5.6 Avviso doppio di pulizia fallita (Q119 = A)

Oggi `CleanupRunner.FailAsync` manda l'evento `CleanupFailed` (che sul server crea già un avviso con `errorCode`) **e** `ReportAlert(CleanupFailed)` (secondo avviso). Prima di cambiare, un test d'integrazione (server in memoria) conferma i due avvisi; se confermati, l'agente non manda più `ReportAlert` per la pulizia fallita. `CleanupMessages` resta solo per il log. Se il test mostra un solo avviso, nessuna modifica e lo si annota.

### 5.7 Import nativi e file

- `NativeApiAllowlist`: `wtsapi32!WTSLogoffSession`, `wtsapi32!WTSEnumerateSessionsW`, `userenv!DeleteProfileW`. Registro con API gestite.
- **Creare**: `Cleanup/{InspectProfileRedirectionsStep,LogoffClientSessionStep,DeleteClientProfileStep,CleanLauncherDataStep,AwaitFreshClientSessionStep,LauncherDataCleaner,ClientSidGuard}.cs`, `Interop/` (estensioni di `WtsApi32`, `UserEnv`), test.
- **Modificare**: `Cleanup/{CleanupContracts,CleanupRunner}.cs`, `Commands/CommandErrorCodes.cs`, `Configuration/{AgentOptions,AgentOptionsValidator}.cs`, `Hosting/{AgentHostBuilder,AgentLog}.cs`, `appsettings.json`, `appsettings.Local.json.example`.
- Dopo la chiusura la sessione principale aggiorna `04` §3 (passi della pulizia) e spunta le caselle 3 e 4 di M6 dopo il collaudo.

## 6. Criteri di accettazione

1. Con i sei passi in ordine e tutti riusciti la postazione torna `Pronta` senza consenso; con un passo mancante resta la regola del 038; ordine diverso → codice 3. [AG-05, SC-10, Q69]
2. Il logout chiude tutte le sessioni del cliente, anche disconnesse; il profilo viene eliminato e verificato assente (chiave, `.bak`, cartella). [SC-07, AG-05]
3. Un profilo che non si elimina o lascia resti porta a `Bloccata` con `profile-delete-failed`/`profile-remnants`; nessuna cancellazione fuori da `ProfilesDirectory`; SID non ammessi rifiutati. [SC-10, SC-07]
4. Cartelle conosciute o variabili reindirizzate fuori dal profilo portano a `Bloccata` con `profile-redirected`, senza cancellare nulla fuori dal profilo. [SC-06] (Q118)
5. `CleanLauncherData` cancella solo gli schemi configurati sotto `Root`, salta i launcher non installati, non segue i collegamenti; configurazioni pericolose → codice 3. [SC-06, SC-07, NF-09]
6. `Pronta` solo dopo un nuovo accesso con profilo nuovo e non temporaneo; altrimenti `fresh-session-timeout`/`temporary-profile`. [CV-02, SC-07] (Q117)
7. Test per Steam, Epic, Riot, Battle.net e Discord (§7.1) e procedura scritta per ciascuno nella guida §6. [SC-09]
8. In `CurrentUser` i passi 2–6 non toccano nulla e la pulizia richiede il consenso. [Q70, Q69]
9. Un riavvio a metà pulizia la ripete da capo prima di `Pronta`; "Riprova pulizia" ripete tutti i passi. [CV-02, D-22]
10. Una pulizia fallita produce un solo avviso sul server (se il doppio è confermato). [PN-05, SC-10] (Q119)
11. Import nativi solo dall'elenco aggiornato. [AG-12]

## 7. Casi di test

### 7.1 Automatici (mai profili, registro o sessioni reali: interfacce finte `IWtsSessions`, `IProfileApi`, `IProfileListReader`, `IUserHiveReader`; file solo in cartelle temporanee)

| Criterio | Tipo | Input | Atteso |
| --- | --- | --- | --- |
| 1 | xUnit `CleanupRunnerTests` | sei passi riusciti, consenso `false`; cinque passi; ordine invertito | `Ready`; `cleanup-incomplete`; codice 3 dal validatore. Trait `SC-10` |
| 2 | xUnit `LogoffClientSessionStepTests` | due sessioni del cliente (attiva e disconnessa), una dell'amministratore | logout solo delle due del cliente, attesa finché spariscono; sessione che non sparisce → `logoff-failed`. Trait `AG-05` |
| 2, 3 | xUnit `DeleteClientProfileStepTests` | `DeleteProfileW` riuscito; due `ERROR_SHARING_VIOLATION` poi riuscito; sempre fallito; riuscito ma cartella rimasta con una giunzione verso una cartella esterna; `.bak` rimasta | riuscito; riuscito al terzo tentativo; `profile-delete-failed`; giunzione rimossa senza toccare la cartella esterna, poi riuscito o `profile-remnants` se resta un file bloccato; `profile-remnants`. Trait `SC-07` |
| 3 | xUnit `ClientSidGuardTests` (teoria) | `S-1-5-18`, RID 500, RID 999, SID di dominio diverso, SID locale RID 1001 | rifiutati ×4, ammesso l'ultimo. Trait `SC-07` |
| 4 | xUnit `InspectProfileRedirectionsStepTests` | `AppData=%USERPROFILE%\AppData\Roaming`; `AppData=D:\Games\x`; `Personal=\\srv\d`; hive assente | riuscito; `profile-redirected` ×2; riuscito con `Information`. Trait `SC-06` |
| 5 | xUnit `LauncherDataCleanerTests` | radice con file e cartelle bersaglio, un `ssfn123`, `steamapps\libraryfolders.vdf`, `steamapps\common\Gioco\gioco.exe`, giunzione `userdata` verso cartella esterna; radice assente; configurazioni con `..`, `*`, `Root=C:\` | bersagli spariti, `steamapps` intatto, cartella esterna intatta; salto; codice 3 ×3. Trait `SC-06` |
| 6 | xUnit `AwaitFreshClientSessionStepTests` (`FakeTimeProvider`) | sessione con profilo nuovo; profilo temporaneo; cartella più vecchia dell'inizio del passo 4; nessuna sessione oltre il tempo | riuscito; `temporary-profile`; attesa e poi `fresh-session-timeout`; `fresh-session-timeout`. Trait `CV-02` |
| 7 | xUnit `LauncherCleanupScenarioTests` (teoria, un caso per launcher) | **Steam**: cartella d'installazione finta con i file di §5.4. **Epic** (`AppData\Local\EpicGamesLauncher\Saved`), **Riot** (`AppData\Local\Riot Games\Riot Client\Data`), **Battle.net** (`AppData\Roaming\Battle.net`, `AppData\Local\Battle.net`), **Discord** (`AppData\Roaming\discord\Local Storage`): profilo finto con quei file, passi 4–5 con `IProfileApi` finto che cancella la cartella | per ogni launcher: nessun file di accesso rimasto, dati della libreria intatti. Trait `SC-09` |
| 8 | xUnit | `CurrentUser`, sei passi configurati, consenso `false` | nessuna chiamata alle interfacce finte, `cleanup-incomplete`. Trait `Q70` |
| 9 | xUnit (journal reale) | riavvio simulato dopo il passo 3 (`CleanupPending = 1`) | nuova pulizia dal passo 1. Trait `CV-02` |
| 10 | xUnit integrazione (server in memoria) | passo che fallisce | numero di `Alerts` di tipo `CleanupFailed` sul server = 1 (prima della modifica: 2, se confermato). Trait `SC-10` |
| 11 | xUnit `ArchitectureTests` | elenco import | verde con le tre voci nuove. Trait `AG-12` |

Casi `billing-rules`: non applicabili (nessun calcolo; il flusso completo con conto 150 c del 038 resta verde).

### 7.2 Collaudo sul PC pilota (dopo 072; guida §6, esiti in `docs/06-collaudo-pilota.md`)

Per **ciascuno** tra Steam, Epic, Riot, Battle.net e Discord (SC-09), con account di prova:
1. Sessione aperta dal pannello; accesso al launcher con "ricordami"; per i giochi, avvio di un gioco.
2. "Termina sessione", conto chiuso "Da pagare dopo": la postazione passa `Pulizia` → logout → nuovo accesso automatico → `Pronta`; annotare la durata.
3. Nuova sessione, apertura dello stesso launcher: **nessun account collegato**.
4. Da amministratore: `Get-ChildItem C:\Users`, `reg query "HKLM\SOFTWARE\Microsoft\Windows NT\CurrentVersion\ProfileList"` → un solo profilo del cliente, nuovo; ricerca dei file del launcher fuori dal profilo (elenco della skill `launcher-integration`): annotare quelli rimasti e, se servono, le voci da aggiungere a `LauncherData`.
5. Da ripetere dopo ogni aggiornamento importante del launcher (SC-09).

Più: (a) file aperto in `C:\Users\<cliente>` da un processo dell'amministratore durante la pulizia → `Bloccata` con `profile-remnants`; chiuso il file, "Riprova pulizia" → `Pronta`; (b) cliente che reindirizza `Documenti` su `D:\` (prima di AppLocker, da Impostazioni o `reg add`) → `Bloccata` con `profile-redirected`; (c) spegnimento brusco durante la pulizia → all'accensione la pulizia si ripete (CV-02).

## 8. Vincoli e rischi

- **Distruttivo**: i passi 3–4 chiudono sessioni ed eliminano profili. Guardie del SID, confine `ProfilesDirectory`, niente in `CurrentUser`, test solo con interfacce finte. Mai eseguito sul PC di sviluppo.
- **Durata**: logout + eliminazione + primo accesso con profilo nuovo richiedono 30–90 s; durante la pulizia il cliente vede le schermate di Windows (disconnessione, accesso) invece della schermata "pulizia in corso" del 064. Da misurare sul pilota.
- **Profilo bloccato**: servizi che tengono aperto l'hive dopo il logout fanno fallire `DeleteProfileW`; i nuovi tentativi lo attenuano, poi `Bloccata` (sicuro).
- **Discord** si installa per utente in `%LOCALAPPDATA%`: con il profilo usa-e-getta va reinstallato a ogni sessione (Q127 nel 073).
- **Anticheat**: nessun impatto (logout ed eliminazione del profilo avvengono senza giochi in esecuzione; servizi degli anticheat non toccati).
- **Rete di sicurezza**: il ripristino al riavvio (SC-08) resta fuori ambito.
- Revisione **`security-reviewer`**: sì.

## 9. Fuori ambito

- Accesso automatico, utente cliente, criteri (072); AppLocker (073); manutenzione con gli account di sala (Fase 2, MN-05).
- Visualizzazione del motivo nel pannello (075).

## 10. Domande aperte

| # | Domanda | Proposta consigliata | Alternative |
| --- | --- | --- | --- |
| Q116 | **Come si ottiene il profilo usa-e-getta?** | **(A) Un solo utente cliente fisso; a fine sessione l'agente lo disconnette, elimina il suo profilo e Windows ne crea uno nuovo al successivo accesso automatico.** API standard (logout WTS, eliminazione del profilo), il SID non cambia (AppLocker e pipe restano validi). | **(B) Profilo obbligatorio (`.man`)**: il registro non si salva, ma i file nella cartella del profilo possono sopravvivere; serve preparare il profilo a mano. **(C) Un utente Windows nuovo a ogni sessione**: più isolato, ma SID diverso ogni volta (regole AppLocker per gruppo, ACL della pipe, accesso automatico da riconfigurare) e più lento. |
| Q117 | **Quando la postazione torna Pronta?** | **(A) Solo dopo il nuovo accesso automatico con profilo nuovo** (passo 6): se l'accesso non avviene o Windows usa un profilo temporaneo, `Bloccata` con avviso. | **(B) Subito dopo l'eliminazione del profilo**: più rapida, ma una postazione potrebbe risultare Pronta con lo schermo nero o con un profilo temporaneo. |
| Q118 | **Cartelle (Documenti, AppData…) o variabili reindirizzate dal cliente fuori dal profilo, per esempio sul disco dei giochi.** | **(A) Pulizia fallita (`profile-redirected`), postazione Bloccata**, nessuna cancellazione fuori dal profilo: il gestore controlla e sceglie Manutenzione o Riprova. | **(B) Solo avviso, la pulizia prosegue**: i file del cliente scritti fuori dal profilo resterebbero (SC-06). **(C) Cancellare anche le cartelle esterne**: pericoloso, il cliente potrebbe puntare a una cartella di un gioco e farla cancellare. |
| Q119 | **Una pulizia fallita sembra creare due avvisi sul pannello (dall'evento e dall'avviso dell'agente).** | **(A) Se il test lo conferma, l'agente non manda più l'avviso separato**: resta quello creato dal server dall'evento, con il codice dell'errore. | **(B) Il server scarta il secondo avviso**: correzione sul server, l'agente invariato. **(C) Lasciare com'è.** |

## 11. Stato

`testato` (2026-12-30, `qa-engineer`). Verifica qa: criteri 1–6 e 8–11 coperti da test automatici verdi; criterio 7 coperto da `LauncherCleanupScenarioTests` più guida §6.2 (SC-09 da collaudare sul PC pilota). Aggiunti da qa: `SafeTreeDeleterTests` (confine, radice d'unità, rete, collegamenti) e casi di `InspectProfileRedirectionsStepTests` (eccezione `Fonts` solo per la cartella dei caratteri di Windows, profilo non verificabile con hive caricato). Codici coerenti con il 075 (`PanelReasonCodesTests`).

Prima: `implementato` (2026-12-30, `windows-agent-engineer`). In attesa di `qa-engineer` e `security-reviewer`. Approvato il 2026-12-30 dall'utente (risposte nella sezione "Decisioni dell'utente" qui sotto).

Nota di implementazione:

- Passi in `src/Underdome.Agent/Cleanup/`: `InspectProfileRedirectionsStep`, `LogoffClientSessionStep`, `DeleteClientProfileStep`, `CleanLauncherDataStep`, `AwaitFreshClientSessionStep`, `LauncherDataCleaner` (con `LauncherDataRules`, usate anche dal validatore), `ClientSidGuard`. File non elencati in §5.7: `Cleanup/CleanupPlatform.cs` (interfacce `IWtsSessions`, `IProfileApi`, `IUserHiveReader`, `IMachineAccountDomain` e implementazioni; quelle native solo in `Wts`, in `CurrentUser` implementazioni disattivate che lanciano), `Cleanup/SafeTreeDeleter.cs` (cancellazione che rimuove i reparse point come collegamenti, condivisa dai passi 4 e 5), `Interop/NativeProfiles.cs` (unico chiamante di `DeleteProfileW`). `IProfileListReader` (070) ha un metodo in piu', `HasProfileKey`, per verificare `ProfileList\<SID>` e `<SID>.bak`. `CleanupStepNames` ha `CanonicalOrder`, `CompleteSet`, `WtsOnly`; `CleanupRunState` porta l'inizio della pulizia e del passo 4 al passo 6.
- Attese con codice proprio: i passi 3, 4 e 6 smettono di attendere 2 s prima del loro tempo massimo (`CleanupTiming.Budget`), cosi' rispondono `logoff-failed`/`profile-delete-failed`/`fresh-session-timeout` invece di `step-timeout`. Il passo 6 controlla ogni `Agent:Session:PollIntervalMilliseconds` (il piano non fissa l'intervallo) e richiede una sessione `Active`.
- §5.2 passo 2, scelte da confermare in revisione: (a) eccezione unica `Shell Folders\Fonts` = `%windir%\Fonts` (Windows la scrive per ogni utente; senza, ogni pulizia fallirebbe); (b) i valori con `;` (es. `Path` in `Environment`) si controllano elemento per elemento; (c) una variabile che resta non espansa o un profilo non verificabile dal localizzatore con l'hive caricato = `profile-redirected`; (d) hive non leggibile = eccezione → `step-failed`.
- §5.2 passo 4: registrazione presente ma profilo rifiutato dal localizzatore (070) → `profile-delete-failed` senza chiamare `DeleteProfileW` (mai cancellare fuori da `ProfilesDirectory`); `DeleteProfileW` riceve il percorso verificato, non `NULL`. Guardia del SID: SID non risolto = stesso errore della guardia (`profile-delete-failed`, `Error` 1612); "account locale" verificato traducendo il SID in `DOMINIO\nome` con API gestite (dominio = nome del computer).
- §5.4: `Root` con variabili d'ambiente della macchina espanse; oltre alle regole del piano il validatore rifiuta `Root` dentro la radice dei dati dell'agente (non solo uguale), segmenti che finiscono con `.`, `:` (flussi alternativi) e schemi di un solo segmento fatti solo di `*`, `?`, `.` (`*.*`). Un collegamento in un segmento intermedio dello schema non si segue e fa fallire la voce (`launcher-clean-failed`, 1627); `Root` che e' un collegamento = voce non valida. `SystemFolders` ha `Windows`, `ProgramFiles`, `ProgramFilesX86`, `ProfilesDirectory` (letta da `HKLM\...\ProfileList`, sola lettura).
- §5.3: in `CurrentUser` i passi 2-6 si saltano nel percorso (1611) e, per difesa, anche dentro ogni passo. Il consenso con l'insieme completo si ignora con 1610 `PartialCleanupAcknowledgedIgnored`. Gli elenchi di configurazione si fondono per posizione: `appsettings.Local.json` non puo' togliere passi da `Steps` (annotato nell'esempio); sul PC di sviluppo vale `CurrentUser`.
- §5.6 (Q119): il test d'integrazione `tests/Underdome.Agent.IntegrationTests/CleanupFailedAlertFlowTests.cs`, eseguito prima della modifica, ha trovato **2** avvisi `CleanupFailed` (uno dall'evento, uno da `ReportAlert`): doppio confermato. `CleanupRunner` non manda piu' `ReportAlert` (dipendenza da `IAlertReporter` tolta); `CleanupMessages` va solo nel log (1605 con la descrizione). Aggiornati di conseguenza due test esistenti che si aspettavano l'avviso dell'agente (`CleanupRunnerTests.Run_NoStepsNoConsent_*`, `BootSequenceTests.Boot_ReadyWithoutSession_*`) e `AgentOptionsTests.AppSettings_CloseAndShutdown_BoundFromVersionedFile` (sei passi nel file versionato).
- §7.1: al posto di `FakeTimeProvider` i test usano il `TimerTimeProvider` gia' condiviso con i test del server. In piu' `ArchitectureTests.LogoffAndDeleteProfile_ReachableOnlyFromWtsImplementations`.
- Log 1610-1633 (mai percorsi, nomi di file o valori del registro; il SID si', come nel 070). Codici dei motivi identici alla tabella del 075 (`web/panel/src/i18n/it.ts`).
- Guida: `docs/guides/pilot-m6-lockdown.md` §6 (flusso, SC-09 per Steam, Epic, Riot, Battle.net, Discord, casi di errore).

## Decisioni dell'utente (2026-12-30)

Q116 = A (utente fisso, logout ed eliminazione del profilo), Q117 = A (Pronta solo dopo il nuovo accesso automatico con profilo nuovo), Q118 = A (`profile-redirected` → pulizia fallita, niente cancellazioni fuori dal profilo), Q119 = A. L'utente accetta che a fine sessione il cliente veda per 30–90 s le schermate di disconnessione e accesso di Windows.

**Stato finale: `chiuso` (2026-12-30).** M6 chiusa nello sviluppo: QA "verificato", revisione di sicurezza approvata (con riserve annotate). Collaudo sul PC pilota: `docs/guides/pilot-m6-lockdown.md`.
