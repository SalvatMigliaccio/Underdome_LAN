# 070 – Agente: variabili del cliente ricavate dal profilo (N-2), voci `=` scartate (N-6), cartella sparita durante la verifica (N-7)

## 1. Obiettivo

Le variabili d'ambiente di identità e cartelle dell'utente (APPDATA, LOCALAPPDATA, USERPROFILE, TEMP…) passate a shell e voci del catalogo non vengono più dal blocco dell'utente, che il cliente controlla, ma dal profilo registrato in `HKLM\…\ProfileList` (N-2). In più: le voci `=…` del blocco d'ambiente si scartano (N-6) e una cartella sparita tra creazione e verifica è `changed-during-create` (N-7). Il localizzatore del profilo serve anche al piano 071.

## 2. Requisiti

- Milestone **M6**, casella "Rilievi di sicurezza rimandati da M4" (N-2, N-6, N-7).
- **SC-01**, **SC-03..07**, **SC-12**, **AG-07**, **AG-12**, **NF-09**, **D-31**, **Q87**, **Q89**, **Q91**, **Q92**.

## 3. Lato

**Postazione**: `src/Underdome.Agent`, test in `tests/Underdome.Agent.Tests`; guida `docs/guides/pilot-m6-lockdown.md` §5.

## 4. Implementatore

**`windows-agent-engineer`**. Dopo il **069** (stessi file di avvio, per evitare conflitti). Il **071** dipende da §5.1.

## 5. Progettazione

### 5.1 Localizzatore del profilo (`Identity/ClientProfileLocator.cs`, `IClientProfileLocator`)

```text
ClientProfile? TryGetProfile(SecurityIdentifier sid)
record ClientProfile(string ProfileDirectory, string? PublicDirectory, bool IsTemporary, DateTimeOffset? DirectoryCreatedUtc)
```

- Legge con `Microsoft.Win32.Registry` (vista 64 bit, nessun P/Invoke) `HKLM\SOFTWARE\Microsoft\Windows NT\CurrentVersion\ProfileList\<SID>\ProfileImagePath` e `ProfileList\ProfilesDirectory`, `ProfileList\Public`; espande `%…%` con l'ambiente fidato dell'agente (`TrustedEnvironment`, mai quello del cliente).
- Valido solo se: percorso assoluto locale (niente `\\`, `\\?\`, `\\.\`), unità fissa (`DriveInfo.DriveType == Fixed`), padre esattamente uguale a `ProfilesDirectory` espanso (confronto senza maiuscole, senza separatore finale), cartella esistente e non reparse point (attributi letti senza seguire il collegamento). Altrimenti `null` con `Warning` (solo SID e motivo, mai valori).
- `IsTemporary`: nome della cartella `TEMP` o `TEMP.*`, oppure bit "temporaneo" del valore `State` (`0x0800`, da confermare sul pilota). `PublicDirectory` con le stesse regole (padre = padre di `ProfilesDirectory`), altrimenti `null`.

### 5.2 Variabili ricavate (`Launching/ChildEnvironment`, `ChildEnvironmentPolicy`) — Q115 = A

- Nuova costante di sicurezza `ChildEnvironment.ProfileDerivedVariables`: `USERPROFILE`, `APPDATA`, `LOCALAPPDATA`, `TEMP`, `TMP`, `HOMEDRIVE`, `HOMEPATH`, `PUBLIC`, `USERNAME`, `USERDOMAIN`, `LOGONSERVER`. Valori, sempre, da `ClientProfile` e dalla sessione:

| Variabile | Valore |
| --- | --- |
| `USERPROFILE` | `P` = `ProfileDirectory` |
| `APPDATA` / `LOCALAPPDATA` | `P\AppData\Roaming` / `P\AppData\Local` |
| `TEMP`, `TMP` | `P\AppData\Local\Temp` |
| `HOMEDRIVE` / `HOMEPATH` | radice di `P` senza `\` finale (`C:`) / resto di `P` (`\Users\cliente`) |
| `PUBLIC` | `PublicDirectory` (assente se `null`) |
| `USERNAME` / `USERDOMAIN` / `LOGONSERVER` | nome dell'utente della `ClientSession` / `Environment.MachineName` / `\\` + nome del computer |

- Regole di `Sanitize` (sostituiscono la regola 1 del 054): (a) le variabili ricavate hanno sempre il valore della tabella, qualunque cosa contenga il blocco dell'utente; (b) le altre variabili di `Agent:ChildEnvironment:UserVariables` passano dal blocco dell'utente solo se il valore è "sicuro": al più 2048 caratteri, nessun carattere di controllo, nessuna occorrenza di `\\` (UNC, `\\?\`, `\\.\`); altrimenti si scartano; (c) **N-6**: le voci il cui nome inizia con `=` si scartano sempre; (d) regola della macchina (054 punto 2) invariata.
- `UserVariables` predefinito in `appsettings.json` diventa `[ "SESSIONNAME" ]` (le ricavate non servono più nell'elenco; `OneDrive` tolta: OneDrive è disattivato dal 072). Un nome ricavato presente nell'elenco si accetta e si ignora (`Information` all'avvio). Validatore del 054 invariato per il resto.
- **Profilo non disponibile** (`null` o `IsTemporary`): `WtsUserProcessLauncher` rifiuta l'avvio con `ProfileUnavailableException`; il supervisore la tratta come avvio fallito con avviso `AgentError` `profile-unavailable` (una volta per sessione del cliente, al posto di `shell-start-failed`); la voce del catalogo risponde `LaunchProgress(Failed, "profile-unavailable")`. Nuovo codice in `CommandErrorCodes`/`ShellProtocol.ErrorCodes` solo se il frontend lo deve distinguere: qui si riusa `launch-failed` verso la shell e il codice preciso va solo nel log e nell'avviso.
- `CurrentUser` (sviluppo, Q70): invariato, nessun filtro.
- Log: `ChildEnvironmentFiltered` riporta anche il numero di valori non sicuri scartati, mai nomi né valori.

### 5.3 N-7 (`Storage/ProtectedDirectories.cs`)

Nella verifica subito dopo `CreateProtected` (054 §5.3), `DirectoryNotFoundException` e `FileNotFoundException` lanciate da `Inspect` o `MatchesExpected` → motivo `changed-during-create` con le stesse conseguenze (radice/`Agent` codice 3; `Cache`/`media` immagini disattivate con avviso).

### 5.4 Fine sessione

Il ripristino di `HKCU\Environment` e `User Shell Folders` a fine sessione (seconda parte di N-2) avviene eliminando il profilo (071). Le cartelle reindirizzate dal cliente si controllano nel 071 (Q118).

### 5.5 File

- **Creare**: `Identity/ClientProfileLocator.cs`, `Launching/ProfileUnavailableException.cs`, test.
- **Modificare**: `Launching/{ChildEnvironment,ChildEnvironmentPolicy,UserProcessLauncher}.cs`, `Shell/ShellSupervisor.cs`, `Launching/LaunchService.cs`, `Storage/ProtectedDirectories.cs`, `Configuration/AgentOptionsValidator.cs`, `Hosting/{AgentLog,AgentHostBuilder}.cs`, `appsettings.json`, `appsettings.Local.json.example`; test `ChildEnvironmentTests`, `UserProcessLauncherTests`, `ProtectedDirectoriesTests`, `AgentOptionsTests`.

## 6. Criteri di accettazione

1. In `Wts` le variabili ricavate hanno sempre i valori della tabella §5.2, anche se il blocco dell'utente le ridefinisce (anche verso UNC o altre cartelle). [SC-03..07, SC-12]
2. Le altre variabili ammesse passano solo con valore sicuro; quelle con `\\`, caratteri di controllo o oltre 2048 caratteri si scartano. [SC-01, SC-12]
3. Nessuna voce `=…` arriva ai processi avviati come cliente. [SC-01] (N-6)
4. Il localizzatore rifiuta profili con percorso UNC, su unità non fissa, fuori da `ProfilesDirectory`, inesistenti o reparse point; riconosce un profilo temporaneo. [SC-07]
5. Senza profilo valido shell e voci del catalogo non partono; avviso `profile-unavailable` una volta per sessione. [SC-01, AG-04]
6. `CurrentUser` invariato; nessuna API nativa nuova; nei log nessun nome o valore di variabile. [Q70, AG-12]
7. Una cartella sparita durante la verifica dopo la creazione produce `changed-during-create`. [SC-01, D-31] (N-7)
8. Guida §5 scritta. [D-15]

## 7. Casi di test

### 7.1 Automatici

| Criterio | Tipo | Input | Atteso |
| --- | --- | --- | --- |
| 1 | xUnit `ChildEnvironmentTests` (teoria) | profilo `C:\Users\cliente`; blocco utente con `APPDATA=\\srv\x`, `TEMP=D:\Games\t`, `USERPROFILE=C:\Users\altro`, `HOMEPATH=\x` | valori della tabella §5.2. Trait `SC-07` |
| 2 | xUnit (teoria) | `SESSIONNAME=Console`; `SESSIONNAME=\\srv\a`; valore con `\u0007`; 2049 caratteri | primo passa, gli altri assenti. Trait `SC-12` |
| 3 | xUnit | blocco con `=C:=C:\`, `=ExitCode=0` | assenti. Trait `SC-01` |
| 4 | xUnit `ClientProfileLocatorTests` (registro finto dietro un'interfaccia `IProfileListReader`, cartelle in temp) | percorsi: valido; `\\srv\p`; `D:\Users\c` con `ProfilesDirectory=C:\Users`; cartella assente; giunzione; `C:\Users\TEMP`; `State` con `0x0800` | valido; `null` ×4; temporaneo ×2. Trait `SC-07` |
| 5 | xUnit `ShellSupervisorTests`, `LaunchServiceTests` | localizzatore che restituisce `null` | nessun avvio; un avviso `profile-unavailable` per sessione; voce del catalogo `Failed`. Trait `AG-04` |
| 6 | xUnit `UserProcessLauncherTests`, `ArchitectureTests` | `CurrentUser`; elenco import; logger finto | invariati; nessun messaggio contiene `APPDATA=` o valori. Trait `Q70` |
| 6 | xUnit `AgentOptionsTests` | `UserVariables` con `APPDATA` | valido, `Information`. Trait `NF-09` |
| 7 | xUnit `ProtectedDirectoriesTests` (`FakeFileSystemSecurity`) | `Inspect` che lancia `DirectoryNotFoundException` dopo la creazione | radice: codice 3 `changed-during-create`; `Cache`: disattivata con avviso. Trait `D-31` |
| 8 | Revisione qa | guida §5 | presente |

Casi `billing-rules`: non applicabili.

### 7.2 Collaudo sul PC pilota (prima di AppLocker in Enforce)

1. Da cliente: `setx APPDATA \\127.0.0.1\c$\x`, `setx TEMP D:\Games\tmp`, `setx SESSIONNAME \\127.0.0.1\s`; chiudere la shell da amministratore (riavvio dall'agente).
2. Process Explorer elevato → ambiente di `Underdome.Shell.exe` e di un launcher avviato dalla home: `APPDATA`, `TEMP` del profilo, `SESSIONNAME` assente, nessuna voce `=`.
3. I sette programmi del collaudo 054 A4 partono ancora (Steam, Epic, Riot, Battle.net, EA app, Ubisoft Connect, Discord).
4. Pulizia: `reg delete HKCU\Environment /v <nome> /f` (dopo il 071 basta finire la sessione).

## 8. Vincoli e rischi

- **Cartelle conosciute**: i programmi che usano `SHGetKnownFolderPath` leggono `User Shell Folders`, non le variabili; il reindirizzamento lì si tratta nel 071 (Q118) e sparisce con il profilo.
- **Compatibilità**: togliere `OneDrive` e i valori non sicuri può cambiare il comportamento di un launcher; verificato al passo 3.
- **`State` del profilo**: il bit del profilo temporaneo è da confermare sul pilota; il nome `TEMP*` resta il controllo principale.
- **Anticheat**: nessun impatto (solo valori d'ambiente al momento della creazione del processo).
- Revisione **`security-reviewer`**: sì.

## 9. Fuori ambito

- Eliminazione del profilo, controllo dei reindirizzamenti, pulizia dei launcher (071).
- Hijacking COM e livelli di compatibilità (073, Q129).

## 10. Domande aperte

| # | Domanda | Proposta consigliata | Alternative |
| --- | --- | --- | --- |
| Q115 | **Da dove prendono il valore APPDATA, LOCALAPPDATA, USERPROFILE, TEMP e le altre variabili dell'utente (N-2)?** | **(A) Sempre ricavate dal profilo registrato in `HKLM` e dalla sessione**, ignorando il valore del cliente; le altre variabili ammesse passano solo senza percorsi di rete. | **(B) Valore del cliente solo se locale e dentro la cartella del profilo**, altrimenti ricavato: conserva eventuali personalizzazioni lecite, ma più casi da provare. **(C) Scartare solo i valori di rete (UNC)**: il cliente potrebbe ancora puntare TEMP o APPDATA su una cartella della libreria dei giochi. |

## 11. Stato

`testato` (2026-12-30, `qa-engineer`). Verifica qa: criteri 1–7 coperti da test automatici verdi; criterio 8 (guida §5) presente. Scostamenti dichiarati valutati coerenti (in particolare `PublicDirectory` con padre = `ProfilesDirectory`, corretto). Collaudi di §7.2 nella skill `pilot-pc-checklist` (M6 – ambiente dal profilo), da collaudare sul PC pilota.

Prima: `implementato` (2026-12-30, `windows-agent-engineer`). In attesa di `qa-engineer` e `security-reviewer`.

Nota di implementazione:

- Localizzatore in `src/Underdome.Agent/Identity/ClientProfileLocator.cs` (`IClientProfileLocator`, `IProfileListReader`, `RegistryProfileListReader`); oltre alle regole di §5.1 rifiuta anche percorsi non normalizzati (`..`, `.`) e con `/`. Motivi nel log 1906 `ClientProfileRejected` (solo SID e motivo).
- **Scostamento §5.1 (`PublicDirectory`)**: il piano dice "padre = padre di `ProfilesDirectory`", ma `ProfileList\Public` vale `%SystemDrive%\Users\Public`, il cui padre è `ProfilesDirectory` stesso (`C:\Users`); alla lettera `PUBLIC` mancherebbe sempre. Implementato con padre = `ProfilesDirectory`. Da confermare in revisione.
- §5.2: `ProfileUnavailableException` deriva da `UserProcessStartException` (reso non `sealed`), così chi non la distingue la tratta come avvio fallito. Verso la shell la voce del catalogo risponde `launch-failed` (seconda frase di §5.2), non `profile-unavailable`; il codice preciso va nel log (1908) e nell'avviso del supervisore. L'avviso `profile-unavailable` lo manda solo il supervisore della shell (una volta per sessione del cliente, chiave sessione + SID). Testo dell'avviso in `ShellAlertTexts.ProfileUnavailable` (`Shell/ShellProcessSecurity.cs`, file non elencato in §5.5).
- `Information` all'avvio per i nomi ricavati in `UserVariables`: 1909 `ProfileDerivedVariablesConfigured` dal costruttore di `ChildEnvironmentPolicy` (solo il numero).
- §5.3 (N-7): oltre alle eccezioni, anche una cartella che dopo la creazione non esiste più (`Exists` falso) dà `changed-during-create`.
- Guida: `docs/guides/pilot-m6-lockdown.md` §5.

## Decisioni dell'utente (2026-12-30)

Q115 = A (variabili sempre ricavate dal profilo in HKLM e dalla sessione; le altre ammesse solo senza percorsi UNC `\\`).

**Stato finale: `chiuso` (2026-12-30).** M6 chiusa nello sviluppo: QA "verificato", revisione di sicurezza approvata (con riserve annotate). Collaudo sul PC pilota: `docs/guides/pilot-m6-lockdown.md`.
