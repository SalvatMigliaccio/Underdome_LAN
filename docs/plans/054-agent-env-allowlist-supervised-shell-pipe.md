# 054 – Agente: ambiente ad elenco di variabili ammesse (I-A), pipe solo per la shell sorvegliata (I-B), correzioni minori delle cartelle protette e della cache

## 1. Obiettivo

Chiudere i due rilievi importanti della seconda revisione di sicurezza di M4: l'ambiente dei processi avviati come cliente passa da un elenco di esclusione a un **elenco di variabili ammesse** (I-A), e la pipe dell'agente accetta **solo la shell avviata o adottata dal supervisore** (I-B). Nello stesso giro: verifica dopo la creazione delle cartelle protette con proprietario esplicito (minore 1), validatore più severo per `CacheDirectory` e per la posizione della radice (minore 3), file temporanei della cache delle immagini senza scrittura attraverso hard link (minore 4).

## 2. Requisiti

- Milestone: **M4**, caselle 1 (servizio agente) e 2 (shell come shell dell'utente cliente), correzioni della seconda revisione prima della chiusura.
- **I-A**: **SC-01**, **SC-03**, **SC-04** (codice del cliente caricato nei launcher aggira l'elenco dei programmi), **SC-12**, **AG-07**, **AG-12**, **NF-09**, **Q87** (il filtro vale per shell e catalogo).
- **I-B**: **SC-01**, **AG-06**, **AG-08** (riavvio entro 3 s invariato), **AG-07**, **AG-12**, **Q67/Q70** (adozione e sviluppo in `CurrentUser`).
- **Minori 1, 3, 4**: **SC-01**, **SC-07**, **FE-11**, **NF-09**, **D-31**, **Q89**.

## 3. Lato

**Postazione**: `src/Underdome.Agent`, `tests/Underdome.Agent.Tests`, `tests/Underdome.Agent.IntegrationTests`; guida `docs/guides/pilot-m4-agent-shell.md` (sezioni di collaudo, vedi 5.6 e Q96).

## 4. Implementatore

**`windows-agent-engineer`**. Primo piano del giro. Il **055** (`lockdown-engineer`, script d'installazione) dipende dal paragrafo 5.3 di questo piano (proprietario esplicito e verifica dopo la creazione: stesse regole). Il **056** (`server-engineer`) è indipendente e può procedere in parallelo.

Ordine del giro: **054 → 055**; **056** in qualunque momento.

## 5. Progettazione

### 5.1 I-A: ambiente dei processi del cliente ad elenco di variabili ammesse

Oggi `Launching/ChildEnvironment.Sanitize` toglie solo alcuni prefissi (`DOTNET_`, `CORECLR_`, `COR_`, `COMPlus_`, `COREHOST_`, `ASPNETCORE_`, `WEBVIEW2_`) e rimette i valori della macchina in 13 variabili. Passano quindi `NODE_OPTIONS`, `ELECTRON_RUN_AS_NODE` (Discord, launcher Electron), `QT_PLUGIN_PATH`, `QT_QPA_PLATFORM_PLUGIN_PATH` (Battle.net, Origin/EA), `JAVA_TOOL_OPTIONS`, `_JAVA_OPTIONS`, `PATHEXT`, `__COMPAT_LAYER`, `_NT_SYMBOL_PATH` e qualunque altra variabile scritta dal cliente in `HKCU\Environment`.

**Nuove regole di `ChildEnvironment.Sanitize`** (confronto dei nomi senza distinzione di maiuscole):

```text
static IReadOnlyList<KeyValuePair<string, string>> Sanitize(
    IReadOnlyList<KeyValuePair<string, string>> userBlock,       // blocco di CreateEnvironmentBlock(token, false)
    IReadOnlyDictionary<string, string?> machineValues,          // TrustedEnvironment
    IReadOnlySet<string> userVariables)                          // elenco ammesso (configurazione)
```

1. **Dal blocco dell'utente** restano **solo**:
   - le variabili il cui nome è in `userVariables`;
   - le voci il cui nome inizia con `=` (cartelle correnti per unità, `=C:` ecc.).
   Tutte le altre del blocco dell'utente si scartano, qualunque sia il nome.
2. **Dalla macchina** (secondo Q91, opzione A): **tutte** le variabili di `TrustedEnvironment` (l'ambiente del servizio SYSTEM, costruito da `HKLM` e dalla chiave del servizio, non modificabile dal cliente), **tranne**:
   - i nomi presenti in `userVariables` (identità e cartelle dell'utente: per SYSTEM varrebbero `systemprofile`, `C:\Windows\TEMP` ecc., quindi vengono solo dal blocco dell'utente o mancano);
   - i nomi con i prefissi di `RemovedPrefixes` (invariati, costante di sicurezza del 051: valgono anche se impostati sulla macchina);
   - i nomi che iniziano con `=`.
   Comprende quindi `Path`, `PATHEXT`, `ComSpec`, `SystemRoot`, `windir`, `SystemDrive`, `ProgramFiles*`, `CommonProgramFiles*`, `ProgramData`, `ALLUSERSPROFILE`, `PROCESSOR_*`, `NUMBER_OF_PROCESSORS`, `OS`, `COMPUTERNAME`, `PSModulePath`, `DriverData` e le variabili di sistema impostate dagli installer (per esempio `JAVA_HOME`, `CUDA_PATH`).
3. Se un nome compare in entrambe le fonti, vale la regola del punto 1 o 2 in base all'appartenenza a `userVariables`: una variabile ammessa dall'utente non prende mai il valore della macchina e una variabile della macchina non prende mai il valore dell'utente.
4. Uscita ordinata per nome (`OrdinalIgnoreCase`), senza duplicati (l'ultima vince), come oggi. `ToNativeBlock` invariato.

**`TrustedEnvironment`** (`Launching/TrustedEnvironment.cs`): `FromCurrentProcess()` legge **tutto** l'ambiente del processo dell'agente (`Environment.GetEnvironmentVariables()`), non più solo le 13 variabili di `MachineVariables`. Immutabile, singleton, mai nei log. `ChildEnvironment.MachineVariables` si toglie (o resta solo come elenco dei nomi che il validatore vieta nell'elenco ammesso, vedi sotto).

**Configurazione (NF-09, secondo Q92, opzione A)**: nuova sezione `Agent:ChildEnvironment` in `AgentOptions` (`AgentChildEnvironmentOptions`) e in `appsettings.json`:

```json
"ChildEnvironment": {
  "UserVariables": [ "USERNAME", "USERDOMAIN", "USERPROFILE", "HOMEDRIVE", "HOMEPATH", "APPDATA", "LOCALAPPDATA",
                     "TEMP", "TMP", "PUBLIC", "SESSIONNAME", "LOGONSERVER", "OneDrive" ]
}
```

`AgentOptionsValidator` (solo `Wts`; in `CurrentUser` la sezione si ignora): codice 3 (EventId 1001 esistente) se
- `UserVariables` è vuoto o contiene un nome vuoto, con `=`, `\0`, spazi iniziali/finali o più lungo di 255 caratteri;
- un nome inizia con uno dei `RemovedPrefixes`;
- un nome è in **`ChildEnvironment.ForbiddenUserVariables`**, costante di sicurezza nel codice (come i prefissi): `Path`, `PATHEXT`, `ComSpec`, `SystemRoot`, `windir`, `SystemDrive`, `ProgramFiles`, `ProgramFiles(x86)`, `ProgramW6432`, `CommonProgramFiles`, `CommonProgramFiles(x86)`, `CommonProgramW6432`, `ProgramData`, `ALLUSERSPROFILE`, `NODE_OPTIONS`, `ELECTRON_RUN_AS_NODE`, `QT_PLUGIN_PATH`, `QT_QPA_PLATFORM_PLUGIN_PATH`, `QT_QPA_PLATFORM`, `JAVA_TOOL_OPTIONS`, `_JAVA_OPTIONS`, `JDK_JAVA_OPTIONS`, `__COMPAT_LAYER`, `_NT_SYMBOL_PATH`, `_NT_ALT_SYMBOL_PATH`, `PYTHONPATH`, `PYTHONSTARTUP`, `PYTHONHOME`, `PERL5OPT`, `PERL5LIB`, `RUBYOPT`, `LD_PRELOAD`. Motivo: un errore di configurazione non deve poter riaprire il rilievo; l'elenco ammesso si può allargare solo con nomi innocui.

**Dove si applica**: `WtsUserProcessLauncher` costruisce il filtro da un nuovo singleton `Launching/ChildEnvironmentPolicy` (`TrustedEnvironment` + `IOptions<AgentOptions>`, insieme `userVariables` calcolato una volta) e lo passa a `NativeSessions.StartProcessAsSessionUser` come oggi, per shell e voci del catalogo (Q87). `CurrentUserProcessLauncher` (sviluppo, Q70) **invariato**. Nessuna nuova API nativa: `NativeApiAllowlist` invariato.

**Log**: un `Debug` `ChildEnvironmentFiltered` (nuovo EventId, primo libero del blocco degli avvii) con il **solo numero** di variabili scartate dal blocco dell'utente, mai nomi né valori.

### 5.2 I-B: la pipe accetta solo il processo della shell sorvegliata

Oggi `PipeClientVerifier.Verify` controlla percorso dell'immagine, sessione e SID: un cliente può chiudere la shell e avviare a mano `Underdome.Shell.exe` (con il proprio ambiente, per esempio `COR_ENABLE_PROFILING`/`CORECLR_PROFILER_PATH`, che `StartupHookSupport=false` non blocca), e quella copia verrebbe accettata sulla pipe; in più, dopo l'uscita della shell, il supervisore **adotterebbe** la copia del cliente (`ShellSupervisor.FindShell`).

**Nuovo** `Shell/SupervisedShellProcess.cs` (singleton, stesso stile di `ConnectedShellProcess`):

```text
internal sealed class SupervisedShellProcess
{
    int? ProcessId { get; }
    void Set(int processId);          // >0
    void Clear(int processId);        // azzera solo se è ancora quel processo
    event EventHandler<int?>? Changed;
}
```

**`ShellSupervisor`**:
- dopo `StartAsync` riuscito chiama `SupervisedShellProcess.Set(pid)` **subito**, prima dei log; dopo l'uscita osservata (o il cambio di sessione) chiama `Clear(pid)` subito, prima del ritardo di riavvio. `CurrentProcessId` diventa una lettura di `SupervisedShellProcess.ProcessId` (resta per i test esistenti).
- **Riuso del PID**: il PID è affidabile solo finché un handle del processo è aperto. Oggi `ProcessExitWaiter` apre il processo (`Process.GetProcessById`) dentro `WaitForExitAsync`, dopo che il PID è già stato usato. Cambiare `IProcessExitWaiter` in `IProcessExitWatch? TryWatch(int processId)` (oggetto `IDisposable` che tiene il `Process` aperto ed espone `Task Exited`; `null` se il processo non esiste già più): il supervisore chiama `TryWatch` subito dopo l'avvio o la scelta della shell da adottare, poi `Set(pid)`; `Clear(pid)` e `Dispose` all'uscita osservata o al cambio di sessione. `TryWatch` nullo → il processo si considera uscito (nessun `Set`). Resta un intervallo di microsecondi tra la creazione del processo e `TryWatch`, accettato.
- **Adozione (secondo Q93, opzione A)**:
  - `Wts`: una shell già presente nella sessione (stesso percorso, stessa sessione) si adotta **solo al primo controllo dopo l'avvio dell'agente** (riavvio o aggiornamento dell'agente con la shell aperta). In ogni altro momento (dopo un'uscita della shell sorvegliata, a una nuova sessione) una shell trovata e **non** avviata dal supervisore è **estranea**: il supervisore la termina con `IProcessTerminator` (già usato da `AppCloser`, nessuna API nuova), attende la sua uscita al massimo `Agent:Shell:ForeignShellExitTimeoutMilliseconds` (nuovo, predefinito 2000, intervallo 100..10000) perché liberi il mutex d'istanza singola della shell (piano 042), poi avvia la propria. Log `Warning` `ForeignShellTerminated` (nuovo EventId) con PID e sessione; avviso al pannello `AgentError` codice `foreign-shell` al più una volta per sessione del cliente.
  - `CurrentUser` (sviluppo, Q70): adozione sempre ammessa come oggi (serve ad avviare la shell dal debugger). Il PID adottato diventa comunque il PID sorvegliato, quindi la verifica della pipe vale anche in sviluppo.

**`PipeClientVerifier.Verify`**: nuova verifica, dopo `no-client-session` e prima di `path-mismatch`: se `pid != SupervisedShellProcess.ProcessId` → `Reject("not-supervised-shell")`. Le verifiche di percorso, sessione e SID restano tutte, nello stesso ordine.

**Corsa al riavvio** (la shell si collega prima che il supervisore abbia pubblicato il PID, oppure tra l'uscita e il nuovo avvio): in `ShellPipeServer.HandleClientAsync`, se l'esito è `not-supervised-shell` **e** `SupervisedShellProcess.ProcessId` è nullo, si attende un `Changed` al più `Agent:Pipe:SupervisedShellWaitMilliseconds` (nuovo, predefinito 2000, intervallo 0..10000) e si ripete **una** volta la verifica. Solo se il secondo esito è ancora un rifiuto si conta il rifiuto, si scrive `PipeClientRejected` e si valuta l'avviso `pipe-client-rejected` (così il riavvio normale della shell non produce avvisi falsi). Con un PID sorvegliato presente e diverso, rifiuto immediato. In ogni caso la shell rifiutata riprova da sola dopo `Shell:Pipe:ReconnectMilliseconds` (piano 042).

**Cambio della shell sorvegliata con un client collegato**: `ShellPipeServer` si iscrive a `SupervisedShellProcess.Changed`; se il PID collegato non è più quello sorvegliato (nuova sessione, shell sostituita), annulla il `RunAsync` del router e chiude la connessione (log `Information` `PipeClientSuperseded`, nuovo EventId). `ConnectedShellProcess` resta com'è e viene azzerato come oggi.

**Registrazione**: `SupervisedShellProcess` singleton in `Hosting/AgentHostBuilder.cs`, iniettato in `ShellSupervisor`, `PipeClientVerifier`, `ShellPipeServer`.

### 5.3 Minore 1: proprietario esplicito e verifica dopo la creazione (`Storage/ProtectedDirectories.cs`)

Oggi `Secure` (righe 247–250) chiama `CreateProtected` e ritorna. `DirectoryInfo.Create(DirectorySecurity)` (`FileSystemAclExtensions.Create`) su una cartella **già esistente** non fa nulla e non applica l'ACL: se il cliente crea la radice in `ProgramData` tra il controllo `Exists` e la creazione, l'agente la tratterebbe come propria (TOCTOU). Il proprietario, inoltre, è quello predefinito del token.

- **`IFileSystemSecurity.CreateProtected(string path, DirectorySecurity security, SecurityIdentifier owner)`**: l'implementazione copia il descrittore (`GetSecurityDescriptorSddlForm(AccessControlSections.Access)` → nuovo `DirectorySecurity`), imposta `SetOwner(owner)` e crea la cartella con quel descrittore (proprietario e DACL nello stesso `CreateDirectory`). `ProtectedDirectories` passa sempre **SYSTEM** (`S-1-5-18`, il token dell'agente lo può assegnare senza privilegi). Un `IOException` della creazione (un file comparso al suo posto) è trattato come cartella non sicura.
- **Verifica dopo ogni creazione**, in `Secure`, subito dopo `CreateProtected`: `Inspect(path)` (reparse point, cartella, proprietario SYSTEM/Administrators) **e** `MatchesExpected(path, expected)`. Se uno dei due non torna → motivo nuovo `UnsafeDirectoryReason.ChangedDuringCreate = "changed-during-create"`:
  - radice o `Agent` → `DataDirectoryUnsafe` e `AgentStartupException(InvalidConfiguration)`, codice 3 (come gli altri motivi);
  - `Cache` o `media` → `CacheDirectoryUnsafe`, immagini non disponibili, avviso `unsafe-cache-directory` (Q89), nessuna modifica.
- `ApplyProtected` invariato (solo DACL, su cartelle già verificate).
- `MediaFolderAcl.Build` e le altre ACL attese non cambiano (il proprietario non entra in `MatchesExpected`).

### 5.4 Minore 3: validatore (`Configuration/AgentOptionsValidator.CheckDataRoot`, righe 337–341)

Solo `Wts`, codice 3 (EventId 1001):
- `CacheDirectory` **uguale** a `DataDirectory` (dopo `Path.GetFullPath` e senza separatore finale, confronto senza maiuscole) → errore "Agent:CacheDirectory deve essere diversa da Agent:DataDirectory". Oggi passa, perché le due hanno lo stesso padre. L'annidamento (`Cache` dentro `Agent` o viceversa) è già escluso dalla regola dello stesso padre: aggiungere comunque un controllo esplicito di prefisso con separatore (`data + '\'` prefisso di `cache` o viceversa) per chiarezza e per i test.
- **Padre della radice** (secondo Q94, opzione A): la cartella padre della radice deve essere esattamente `Environment.GetFolderPath(SpecialFolder.CommonApplicationData)` (`C:\ProgramData`), letta dal sistema e non dalle variabili d'ambiente. Il nome della radice resta configurabile (NF-09). Errore: "La radice dei dati (padre di Agent:DataDirectory) deve stare direttamente in ProgramData".

### 5.5 Minore 4: file temporaneo della cache (`Catalog/MediaCache.cs`, riga 320)

`File.WriteAllBytesAsync(temp, …)` apre con `FileMode.Create`: un `.tmp` già presente (anche un hard link, che non è un reparse point) viene troncato e scritto attraverso il collegamento.

- Dopo il controllo dei reparse point (righe 310–318, invariato): se `temp` esiste come file regolare, `File.Delete(temp)` (cancellare un hard link toglie solo il collegamento). Se la cancellazione fallisce → `MediaEntrySkipped` con il nome e nessuna scrittura.
- Scrittura con `new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, FileOptions.Asynchronous)` e `WriteAsync` + `FlushAsync`; un `IOException` perché il file è ricomparso → `MediaEntrySkipped`, nessuna scrittura. Poi `File.Move(temp, target, overwrite: true)` come oggi.

### 5.6 Guida del collaudo sul pilota (secondo Q96, opzione A)

L'implementatore scrive per esteso in `docs/guides/pilot-m4-agent-shell.md`, al posto del rimando della riga 137, tre sezioni nuove (numerate dopo il paragrafo 12 o come sottoparagrafi dell'8, a scelta, con l'indice aggiornato):
1. **Ambiente dei processi del cliente (piani 051 e 054, I-A)**: i passi 1–6 del collaudo del piano 051, aggiornati con le variabili di questo piano (vedi 7.2, passi A1–A6), e la prova dei sette launcher.
2. **Cartelle in `ProgramData` (piani 052 e 054, minori)**: i passi 1–5 del collaudo del piano 052 per esteso, più il passo C1 di 7.2.
3. **Shell sorvegliata e pipe (piano 054, I-B)**: passi B1–B4 di 7.2.

Ogni passo ha comandi esatti da copiare, esito atteso e una casella `[ ]`. Aggiornare anche le voci corrispondenti in `.skill/pilot-pc-checklist/SKILL.md` (la sessione principale riesegue `scripts/setup-claude.ps1`). Il passo 6 del 052 ("Riprova pulizia" da Pronta) lo riscrive il piano 056.

### 5.7 File da creare e modificare

- **Creare**: `src/Underdome.Agent/Launching/ChildEnvironmentPolicy.cs`, `src/Underdome.Agent/Shell/SupervisedShellProcess.cs`, `src/Underdome.Agent/Configuration/AgentChildEnvironmentOptions.cs` (o dentro `AgentOptions.cs`, come le altre sezioni); test nuovi (sezione 7).
- **Modificare**: `Launching/{ChildEnvironment,TrustedEnvironment,UserProcessLauncher}.cs`, `Shell/ShellSupervisor.cs`, `Pipes/{PipeClientVerifier,ShellPipeServer}.cs`, `Processes/ProcessSnapshot.cs` (`IProcessExitWaiter` → `TryWatch`, e i suoi altri chiamanti se ce ne sono), `Storage/ProtectedDirectories.cs`, `Configuration/{AgentOptions,AgentOptionsValidator}.cs`, `Catalog/MediaCache.cs`, `Hosting/{AgentLog,AgentHostBuilder}.cs`, `appsettings.json`, `appsettings.Local.json.example` (commento sulla sezione `ChildEnvironment`); test esistenti da adattare: `ChildEnvironmentTests` (le variabili "simili ai prefissi" ora si tolgono), `ShellSupervisorTests` (adozione), `PipeClientVerifierTests`, `ProtectedDirectoriesTests`, `FakeFileSystemSecurity`, `AgentOptionsDataRootTests`, `MediaCacheProtectionTests`.
- **Documentazione**: guida e skill come in 5.6. Dopo la chiusura la sessione principale aggiorna `docs/04-progettazione-tecnica.md` §5 ("ambiente del cliente ad elenco ammesso; pipe solo per la shell sorvegliata; adozione solo all'avvio dell'agente").

## 6. Criteri di accettazione

1. In `Wts` i processi avviati come cliente ricevono dal blocco dell'utente **solo** le variabili di `Agent:ChildEnvironment:UserVariables` e le voci che iniziano con `=`; `NODE_OPTIONS`, `ELECTRON_RUN_AS_NODE`, `QT_PLUGIN_PATH`, `QT_QPA_PLATFORM_PLUGIN_PATH`, `JAVA_TOOL_OPTIONS`, `_JAVA_OPTIONS`, `__COMPAT_LAYER`, `_NT_SYMBOL_PATH` e qualunque nome sconosciuto impostati dal cliente sono assenti. [SC-01, SC-03, SC-04]
2. Le variabili della macchina (`Path`, `PATHEXT`, `ComSpec`, `SystemRoot`, `PROCESSOR_*`, `NUMBER_OF_PROCESSORS`, `OS`, `COMPUTERNAME`, le altre di `TrustedEnvironment`) hanno sempre il valore della macchina, anche se il cliente le ridefinisce; le variabili dell'elenco ammesso non prendono mai il valore della macchina; i prefissi di `RemovedPrefixes` sono assenti anche se impostati sulla macchina. [SC-01, SC-12] (secondo Q91)
3. `UserVariables` vuoto, con nomi malformati, con un prefisso vietato o con un nome di `ForbiddenUserVariables` → codice 3 in `Wts`; ignorato in `CurrentUser`. [NF-09, SC-01] (secondo Q92)
4. Nessuna API nativa nuova; `CurrentUserProcessLauncher` invariato; nei log solo il numero delle variabili scartate. [AG-12, Q70]
5. La pipe rifiuta con `not-supervised-shell` un processo con percorso, sessione e SID corretti ma PID diverso da quello della shell sorvegliata; accetta la shell avviata o adottata dal supervisore. [SC-01, AG-07]
6. In `Wts`, dopo l'uscita della shell sorvegliata, una shell estranea nella sessione viene terminata (log `ForeignShellTerminated`, avviso `foreign-shell` una volta per sessione) e sostituita da una avviata dall'agente; al primo controllo dopo l'avvio dell'agente una shell già presente viene adottata. In `CurrentUser` l'adozione resta sempre ammessa. [SC-01, AG-08, Q67, Q70] (secondo Q93)
7. Corsa al riavvio: una shell che si collega prima della pubblicazione del PID viene accettata alla seconda verifica entro `SupervisedShellWaitMilliseconds`, senza `PipeClientRejected` né avviso; con un PID sorvegliato diverso il rifiuto è immediato. Se il PID sorvegliato cambia con un client collegato, la connessione si chiude. [AG-08, SC-01]
8. Il PID sorvegliato si pubblica solo con un handle del processo aperto e si azzera subito all'uscita osservata. [SC-01]
9. Ogni cartella creata dall'agente nasce con proprietario SYSTEM esplicito; dopo la creazione si rifanno tipo, proprietario e `MatchesExpected`: se non tornano, radice/`Agent` → codice 3 `DataDirectoryUnsafe` motivo `changed-during-create`; `Cache`/`media` → immagini non disponibili e avviso `unsafe-cache-directory`. [SC-01, SC-07, D-31, Q89]
10. Validatore `Wts`: `CacheDirectory` uguale o annidata rispetto a `DataDirectory` → codice 3; radice il cui padre non è `ProgramData` → codice 3. [NF-09, SC-01] (secondo Q94)
11. La cache delle immagini non scrive mai attraverso un `.tmp` preesistente: il `.tmp` rimasto si cancella e il nuovo si apre con `FileMode.CreateNew`; se ricompare o non si cancella, nessuna scrittura e `MediaEntrySkipped`. [SC-01, FE-11]
12. La guida `docs/guides/pilot-m4-agent-shell.md` contiene per esteso i collaudi di 051, 052 (passi 1–5) e 054, con comandi ed esiti attesi; nessun rimando ai piani al loro posto. [D-15]
13. Nessuna regressione: suite completa verde, build senza warning, test di architettura invariati. [NF-04, AG-12]

## 7. Casi di test

### 7.1 Automatici (PC di sviluppo; mai `%ProgramData%` reale)

| Criterio | Tipo | Input | Atteso |
| --- | --- | --- | --- |
| 1 | xUnit `ChildEnvironmentTests` (teoria) | blocco utente con `NODE_OPTIONS=--require x`, `node_options`, `ELECTRON_RUN_AS_NODE=1`, `QT_PLUGIN_PATH`, `QT_QPA_PLATFORM_PLUGIN_PATH`, `JAVA_TOOL_OPTIONS`, `_JAVA_OPTIONS`, `__COMPAT_LAYER=RunAsInvoker`, `_NT_SYMBOL_PATH`, `CORE_LIMIT`, `FOO`; più `USERPROFILE`, `TEMP`, `=C:=C:\` | solo `USERPROFILE`, `TEMP`, `=C:` (più le variabili della macchina). Trait `SC-01`, `SC-04` |
| 2 | xUnit (teoria) | macchina: `Path=C:\Windows`, `PATHEXT=.COM;.EXE`, `PROCESSOR_ARCHITECTURE=AMD64`, `COMPUTERNAME=PC01`, `JAVA_HOME=C:\Java`, `USERPROFILE=C:\Windows\system32\config\systemprofile`, `DOTNET_ROOT=C:\dn`; utente: `Path=C:\Users\c\bin`, `PATHEXT=.EXE;.EVIL`, `USERPROFILE=C:\Users\c` | `Path`, `PATHEXT`, `PROCESSOR_ARCHITECTURE`, `COMPUTERNAME`, `JAVA_HOME` della macchina; `USERPROFILE` dell'utente; `DOTNET_ROOT` assente; ordinato senza duplicati. Trait `SC-01` |
| 2 | xUnit | `UserVariables` contiene `TEMP`, blocco utente senza `TEMP`, macchina con `TEMP=C:\Windows\TEMP` | `TEMP` assente (mai il valore di SYSTEM). Trait `SC-01` |
| 2 | xUnit `TrustedEnvironmentTests` | `FromCurrentProcess` con una variabile impostata nel processo di test (collezione non parallela) | presente nei valori. Trait `SC-01` |
| 3 | xUnit `AgentOptionsTests` (teoria) | `UserVariables`: `[]`, `[""]`, `["A=B"]`, `[" TEMP"]`, `["DOTNET_X"]`, `["NODE_OPTIONS"]`, `["path"]`; poi lo stesso in `CurrentUser` | codice 3 ×7 in `Wts`; nessun errore in `CurrentUser`. Trait `NF-09` |
| 4 | xUnit `ArchitectureTests`, `UserProcessLauncherTests` | elenco degli import; `CurrentUserProcessLauncher` | invariati; nessun filtro in `CurrentUser`. Log del filtro senza nomi (logger finto: nessun messaggio contiene `NODE_OPTIONS`). Trait `AG-12`, `Q70` |
| 5 | xUnit `PipeClientVerifierTests` (identità e snapshot finti) | PID 100 con percorso, sessione e SID giusti, supervisionato 200; poi supervisionato 100 | `not-supervised-shell`; poi `ok`. Ordine dei motivi invariato per gli altri casi. Trait `SC-01` |
| 6 | xUnit `ShellSupervisorTests` (`FakeTimeProvider`, terminatore finto) | `Wts`: shell presente al primo controllo; poi uscita della shell sorvegliata con una shell estranea (PID 300) nella sessione | adottata al primo controllo; dopo l'uscita: terminazione di 300, attesa dell'uscita, avvio nuovo, `ForeignShellTerminated`, avviso `foreign-shell` una volta (anche con due estranee in fila nella stessa sessione). Trait `SC-01`, `AG-08` |
| 6 | stessa classe | `CurrentUser`: uscita e shell presente | adottata, nessuna terminazione. Trait `Q70` |
| 6 | stessa classe | estranea che non esce entro `ForeignShellExitTimeoutMilliseconds` | avvio della propria comunque dopo l'attesa; misura del riavvio nel log. Trait `AG-08` |
| 7 | xUnit `ShellPipeServerTests` (pipe vera con nome casuale, come i test esistenti del 041) | client con PID non ancora pubblicato; `Set(pid)` dopo 200 ms | accettato, `RejectedCount = 0`, nessun avviso; con PID sorvegliato diverso: rifiuto immediato senza attesa; `Changed` verso un altro PID con client collegato → connessione chiusa, `PipeClientSuperseded`. Trait `AG-08`, `SC-01` |
| 8 | xUnit `ShellSupervisorTests` | attesa dell'uscita che fallisce all'apertura | nessun `Set`; trattato come uscita. Trait `SC-01` |
| 9 | xUnit `ProtectedDirectoriesTests` (`FakeFileSystemSecurity`) | radice assente; il finto, alla `CreateProtected`, simula una cartella già esistente del cliente (proprietario `S-1-5-21-…-1001`), poi un reparse point, poi ACL diversa; stesse prove su `Cache` e `media` | radice: codice 3, `DataDirectoryUnsafe` con `changed-during-create`, nessuna `ApplyProtected`; `Cache`/`media`: `false`, `CacheDirectoryUnsafe`, nessuna modifica. `CreateProtected` chiamata con owner `S-1-5-18`. Trait `SC-01`, `D-31` |
| 9 | xUnit (cartella temporanea reale) | `WindowsFileSystemSecurity.CreateProtected` con owner = SID dell'utente del test (assegnabile senza privilegi) | proprietario uguale al SID passato; DACL protetta come attesa. Trait `SC-07` |
| 10 | xUnit `AgentOptionsDataRootTests` (teoria) | `Cache` = `Data`; `Data=C:\ProgramData\U\Agent`, `Cache=C:\ProgramData\U\Agent\Cache`; `Data=D:\Dati\U\Agent` (padre della radice non `ProgramData`); predefiniti | codice 3 ×3; predefiniti validi. Trait `NF-09` |
| 11 | xUnit `MediaCacheProtectionTests` (cartella temporanea) | `<sha>.png.tmp` preesistente creato come **hard link** (`File.CreateHardLink` non esiste in .NET: crearlo con `cmd /c mklink /H`, test saltato con motivo se non disponibile) verso un file esterno con contenuto noto | dopo lo scaricamento il file esterno è intatto; `<sha>.png` ha il contenuto nuovo. Trait `SC-01` |
| 11 | xUnit (finto o cartella temporanea) | `.tmp` non cancellabile (file aperto senza condivisione dal test) | nessuna scrittura, `MediaEntrySkipped`. Trait `FE-11` |
| 12 | Revisione (qa) | guida | sezioni presenti con comandi ed esiti; riga 137 sostituita |
| 13 | Suite | `./scripts/test.ps1` | verde, 0 warning |

Casi obbligatori di `billing-rules`: non applicabili.

### 7.2 Collaudo sul PC pilota (con l'utente, dopo `security-reviewer`; da scrivere nella guida, 5.6)

**A. Ambiente (I-A).** Da utente **cliente**:
- A1. `setx NODE_OPTIONS "--require C:\Users\<cliente>\x.js"`, `setx ELECTRON_RUN_AS_NODE 1`, `setx QT_PLUGIN_PATH C:\Users\<cliente>\qt`, `setx JAVA_TOOL_OPTIONS -javaagent:x.jar`, `setx __COMPAT_LAYER RunAsInvoker`, `setx PATHEXT ".COM;.EXE;.EVIL"`, più le variabili del collaudo 051 (`DOTNET_STARTUP_HOOKS`, `WEBVIEW2_ADDITIONAL_BROWSER_ARGUMENTS`, `ProgramFiles`, `COR_ENABLE_PROFILING`).
- A2. Disconnessione e nuovo accesso.
- A3. Con Process Explorer da amministratore: nell'ambiente di `Underdome.Shell.exe`, di Discord e di un launcher avviato dalla home nessuna delle variabili di A1; `PATHEXT` e `ProgramFiles` con i valori della macchina; `USERPROFILE`, `APPDATA`, `TEMP` del cliente.
- A4. Avvio dalla home di **Steam, Epic, Riot, Battle.net, EA app, Ubisoft Connect e Discord**: ciascuno parte, mostra l'accesso e (dove c'è un gioco installato) avvia un gioco. Annotare per ciascuno l'esito; se uno si rompe, annotare il messaggio e quale variabile manca (Process Explorer sul processo avviato a mano da amministratore, per confronto) e **non** aggiungere variabili all'elenco senza un piano.
- A5. `netstat -ano | findstr 9222` vuoto; il trascinamento di un file sulla shell non apre nulla (051).
- A6. Pulizia: `reg delete HKCU\Environment /v <nome> /f` per ogni variabile.

**B. Shell sorvegliata (I-B).** Da utente cliente, prima del lockdown di M6 (Gestione attività raggiungibile):
- B1. Chiudere `Underdome.Shell.exe` da Gestione attività e, entro mezzo secondo, avviare da `cmd` `set COR_ENABLE_PROFILING=1 && "C:\Program Files\Underdome\Shell\Underdome.Shell.exe"`. Atteso: entro 3 s la shell avviata a mano viene chiusa e ne parte una dell'agente; nel registro eventi `ForeignShellTerminated`; avviso `foreign-shell` sul pannello.
- B2. Con la shell dell'agente aperta, avviare a mano una seconda copia: esce subito (mutex del 042); nessun `PipeClientRejected`.
- B3. Da amministratore, `Restart-Service Underdome.Agent` con la shell aperta: la shell resta aperta (adozione), si ricollega alla pipe, nessun avviso.
- B4. Chiusura normale della shell (riavvio AG-08): nessun avviso `pipe-client-rejected` sul pannello, riavvio entro 3 s (`ShellRestarted` con i millisecondi).

**C. Cartelle.**
- C1. Dopo l'installazione (055), `icacls C:\ProgramData\Underdome\Agent`, `…\Cache`, `…\Cache\media` e `(Get-Acl …).Owner`: proprietario `NT AUTHORITY\SYSTEM` per le cartelle create dall'agente, ACL del 052.

## 8. Vincoli e rischi

- **Anticheat (AG-11..13)**: nessun hook, nessuna iniezione; la terminazione di una shell estranea usa la stessa API di `AppCloser` (`TerminateProcess` su un processo della sessione del cliente, non su un gioco). Nessuna API nuova.
- **Compatibilità dei launcher (Q87)**: togliere tutte le variabili dell'utente può rompere un launcher che si aspetta una propria variabile in `HKCU\Environment`. Le variabili impostate dagli installer di sistema restano (Q91 = A). Da verificare sul pilota con i sette programmi (A4); l'elenco si allarga da configurazione senza ricompilare, entro i divieti del validatore.
- **Ambiente della macchina**: con Q91 = A passa tutto l'ambiente impostato dall'amministratore (`HKLM` e chiave del servizio). È fidato per SC-01 (il cliente non lo scrive); un amministratore che imposta `NODE_OPTIONS` sulla macchina lo impone a tutti, come oggi.
- **Requisiti per M6 (da annotare nel piano di lavoro, non qui)**:
  - **hijacking COM** in `HKCU\Software\Classes\CLSID` (e `InprocServer32`): il cliente può far caricare una DLL sua a launcher e shell senza variabili d'ambiente. Va chiuso in M6 (profilo usa-e-getta, AppLocker sulle DLL o criteri), è fuori da questo piano;
  - **livelli di compatibilità** in `HKCU\Software\Microsoft\Windows NT\CurrentVersion\AppCompatFlags\Layers`: stesso effetto di `__COMPAT_LAYER`, stessa soluzione;
  - **shell di Windows**: se in M6 `Underdome.Shell.exe` diventa la shell di Winlogon dell'utente cliente, quella copia non passa dal filtro dell'ambiente e, con Q93 = A, non verrebbe adottata dopo il primo controllo ma terminata. M6 deve scegliere tra una shell di Winlogon minima che lascia partire la shell all'agente, oppure rivedere l'adozione.
- **Corsa al riavvio e AG-08**: terminare una shell estranea aggiunge fino a `ForeignShellExitTimeoutMilliseconds` al riavvio, solo nel caso di manomissione; il riavvio normale non cambia (B4 lo misura).
- **Riuso del PID**: mitigato tenendo aperto l'handle per tutta la sorveglianza (criterio 8).
- **Proprietario esplicito**: SYSTEM è assegnabile dal token dell'agente; nei test reali si usa il SID dell'utente del test. Lo script del 055 usa invece `Administrators` (un amministratore non può assegnare SYSTEM senza `SeRestorePrivilege`): entrambi sono proprietari fidati per agente e script.
- **Validatore (Q94 = A)**: una radice fuori da `ProgramData` (per esempio su `D:`) non è più ammessa; oggi nessuna installazione la usa.
- **Segreti**: nessun valore di variabile, PID e percorsi soltanto nei log.
- **Configurazione (NF-09)**: elenco ammesso e due attese nuove in `appsettings.json`; i divieti sono costanti di sicurezza motivate.
- Revisione **`security-reviewer`**: sì (avvio di processi, pipe, ACL, operazioni da SYSTEM sul file system).

## 9. Fuori ambito

- Script d'installazione (piano 055) e server (piano 056).
- Hijacking COM, livelli di compatibilità nel registro, AppLocker/WDAC sulle DLL (M6).
- Shell di Winlogon dell'utente cliente (M6).
- Pulizia di `HKCU\Environment` a fine sessione (profilo usa-e-getta, M6).

## 10. Stato

`testato` (2026-12-29, `qa-engineer`: esito verificato; ci.ps1 verde e 3 ripetizioni di `dotnet test -c Release` verdi; test QA aggiunti in `QaOwnerAndRootRulesCoherenceTests` e `QaDataRootCoherence.Tests.ps1`). Prima: `implementato` (2026-12-18, `windows-agent-engineer`; note in §12). Approvato il 2026-12-18. Risposte dell'utente: Q91 = A, Q92 = A, Q93 = A, Q94 = A, Q96 = A (opzioni consigliate, approvate in blocco).

## 11. Domande decise

| # | Domanda | Proposta consigliata | Alternative |
| --- | --- | --- | --- |
| Q91 | **Le variabili che non vengono dal cliente da dove si prendono?** | **(A) Tutto l'ambiente della macchina** (quello del servizio dell'agente, impostato dall'amministratore), tranne le variabili dell'utente ammesse e i prefissi già vietati dal 051. Passano così anche le variabili messe dagli installer di sistema (`JAVA_HOME`, `CUDA_PATH`…), che qualche gioco o launcher potrebbe usare. Il cliente non può scriverle. | **(B) Solo un elenco chiuso** della macchina (le 13 del 051 più `PATHEXT`, `PROCESSOR_*`, `NUMBER_OF_PROCESSORS`, `OS`, `COMPUTERNAME`): più stretto, ma un gioco che si affida a una variabile di sistema potrebbe non partire, e lo si scoprirebbe solo sul pilota. |
| Q92 | **Dove sta l'elenco delle variabili del cliente ammesse?** | **(A) In configurazione** (`Agent:ChildEnvironment:UserVariables`, predefinito con le 13 variabili proposte dal revisore), con un divieto nel codice per i nomi pericolosi (`NODE_OPTIONS`, `QT_PLUGIN_PATH`, `Path`…): se un launcher sul pilota ha bisogno di una variabile in più, si aggiunge senza ricompilare, ma un errore non può riaprire il problema. | **(B) Costante nel codice**, motivata come costante di sicurezza: ogni aggiunta richiede una nuova versione dell'agente. |
| Q93 | **Quando l'agente può adottare una shell che non ha avviato lui?** | **(A) Solo al primo controllo dopo il proprio avvio** (riavvio o aggiornamento dell'agente con la shell aperta, che così non lampeggia). In ogni altro momento una shell non sua viene chiusa e sostituita da una avviata dall'agente. In sviluppo (`CurrentUser`) l'adozione resta sempre possibile, per avviare la shell dal debugger. | **(B) Mai**: a ogni avvio dell'agente la shell si chiude e riparte (un attimo di schermo nero anche durante gli aggiornamenti), nessun caso residuo. **(C) Come oggi** (adozione sempre): la verifica del PID sulla pipe non servirebbe, perché il cliente farebbe adottare la sua copia. |
| Q94 | **Dove può stare la radice dei dati dell'agente?** | **(A) Solo direttamente in `ProgramData`** (il nome della cartella resta configurabile): è l'unico posto previsto, e i permessi di `ProgramData` sono noti. | **(B) Ovunque**, ma l'agente verifica proprietario e collegamenti di tutte le cartelle superiori: più flessibile, più codice e più casi da provare, senza un bisogno reale oggi. |
| Q96 | **Chi scrive per esteso nella guida del pilota i collaudi di 051, 052 e 054?** (vale anche per 055 e 056) | **(A) Ogni implementatore la sua parte**: `windows-agent-engineer` in questo piano (ha implementato 051, 052 e 054 e conosce nomi ed eventi), `lockdown-engineer` nel 055 (installazione), `server-engineer` nel 056 ("Riprova pulizia"). `qa-engineer` controlla che ci siano. | **(B) La sessione principale**, come documentazione, dopo l'implementazione dei tre piani: meno lavoro per gli implementatori, ma i dettagli (eventi, messaggi) vanno ricostruiti dal codice. **(C) Tutto a `lockdown-engineer` nel 055**, che cura già la guida d'installazione. |

## 12. Note di implementazione (`windows-agent-engineer`, 2026-12-18)

Build `Underdome.Agent`, `Underdome.Shell` e test senza warning; `Underdome.Agent.Tests` 451 superati, 1 ignorato (il controllo di `artifacts/station`, come prima); `Underdome.Agent.IntegrationTests` 21 superati; `Underdome.Shell.Tests` 159 superati. Server non toccato (piano 056 in parallelo).

### Dove sta ogni criterio

| # | Implementazione | Test |
| --- | --- | --- |
| 1 | `Launching/ChildEnvironment.Sanitize` (blocco dell'utente: solo elenco ammesso e voci `=`); `Launching/ChildEnvironmentPolicy` (insieme calcolato una volta da `Agent:ChildEnvironment:UserVariables`); `Launching/UserProcessLauncher.WtsUserProcessLauncher` lo passa a `NativeSessions.StartProcessAsSessionUser` per shell e catalogo | `ChildEnvironmentTests.Sanitize_UserVariableNotAllowed_Removed`, `Sanitize_OnlyAllowedAndDriveDirectoriesFromUserBlock`; `UserProcessLauncherTests.Wts_EveryStart_PassesMachineFilter` |
| 2 | `ChildEnvironment.Sanitize` (macchina: tutto tranne elenco ammesso, `RemovedPrefixes`, voci `=`); `Launching/TrustedEnvironment.FromCurrentProcess` legge tutto l'ambiente del processo; `ChildEnvironment.MachineVariables` tolto | `ChildEnvironmentTests.Sanitize_MachineValuesWin_…`, `Sanitize_AllowedVariableMissingInUserBlock_NeverTakesMachineValue`; `UserProcessLauncherTests.TrustedEnvironment_FromCurrentProcess_ReadsWholeProcessEnvironment` |
| 3 | `ChildEnvironment.ForbiddenUserVariables`, `ChildEnvironment.CheckUserVariableName`; `Configuration/AgentOptionsValidator.CheckChildEnvironment` (solo `Wts`); `AgentChildEnvironmentOptions` in `AgentOptions.cs`; `appsettings.json`; commento in `appsettings.Local.json.example` | `AgentOptionsTests.Validator_UserVariablesInvalid_FailsInWts_IgnoredInCurrentUser` (8 casi), `AppSettings_ChildEnvironmentAndSupervisedShell_BoundFromVersionedFile`; `ChildEnvironmentTests.CheckUserVariableName` |
| 4 | Nessun P/Invoke nuovo; `CurrentUserProcessLauncher` invariato; `AgentLog.ChildEnvironmentFiltered` (1905, `Debug`, solo il numero) | `ArchitectureTests` e `ForbiddenApiSourceScanTests` invariati e verdi; `UserProcessLauncherTests.CurrentUser_StartInfo_KeepsProcessEnvironmentUnfiltered`, controllo del log in `Wts_EveryStart_PassesMachineFilter` |
| 5 | `Shell/SupervisedShellProcess`; `Pipes/PipeClientVerifier.Verify` (`not-supervised-shell` dopo `no-client-session`, prima di `path-mismatch`) | `PipeClientVerifierTests.Verify_RightPathSessionAndUser_ButNotSupervised_…`, `Verify_NotSupervisedComesAfterNoSessionAndBeforePath`, casi esistenti invariati |
| 6 | `Shell/ShellSupervisor` (adozione al primo controllo in `Wts`, sempre in `CurrentUser`; `TerminateForeignAsync` con `IProcessTerminator`, attesa `Agent:Shell:ForeignShellExitTimeoutMilliseconds`; `AgentLog.ForeignShellTerminated` 1760; avviso `foreign-shell` una volta per sessione del cliente) | `ShellSupervisorTests.Wts_FirstCheck_ExistingShellAdopted_NoTermination`, `Wts_AfterExit_ForeignShellsTerminatedAndReplaced_AlertOncePerSession`, `Wts_NewSession_ForeignShellTerminated_AlertAgain`, `Wts_ForeignShellDoesNotExit_OwnStartedAfterTimeout_RestartMeasured`, `CurrentUser_AfterExit_ShellPresent_AdoptedWithoutTermination` |
| 7 | `Pipes/ShellPipeServer.HandleClientAsync` + `WaitForSupervisedShellAsync` (`Agent:Pipe:SupervisedShellWaitMilliseconds`), chiusura su `SupervisedShellProcess.Changed` con `AgentLog.PipeClientSuperseded` (1861) | `ShellPipeServerTests.ShellConnectsBeforePidPublished_…`, `OtherPidSupervised_RejectedImmediately_…`, `NoPidPublishedWithinWait_Rejected`, `SupervisedPidChangesWhileConnected_ConnectionClosed_Superseded`; `PipeFlowTests` (pipe vera) |
| 8 | `Processes/ProcessSnapshot.cs`: `IProcessExitWaiter.TryWatch` → `IProcessExitWatch` (handle `SYNCHRONIZE` aperto fino al `Dispose`); il supervisore pubblica dopo `TryWatch`, azzera e rilascia all'uscita o al cambio di sessione, prima del ritardo | `ShellSupervisorTests.PidPublishedOnlyWithOpenHandle_ClearedRightAfterExit`, `WatchFailsToOpen_NoPublication_TreatedAsExit` |
| 9 | `Storage/ProtectedDirectories.cs`: `IFileSystemSecurity.CreateProtected(path, security, owner)` (DACL copiata + `SetOwner` nello stesso `CreateDirectory`), owner SYSTEM; verifica dopo la creazione (`Inspect` + `MatchesExpected`), `UnsafeDirectoryReason.ChangedDuringCreate`; `IOException` della creazione = stesso motivo | `ProtectedDirectoriesTests.EveryCreatedFolder_OwnerSystemExplicit`, `RootOrAgent_ChangedDuringCreate_ExitCode3_NoApply` (8), `CacheOrMedia_ChangedDuringCreate_FalseWithoutChanges` (8), `RealCreateProtected_ExplicitOwnerAndProtectedDacl`, `RealCreateProtected_ExistingFolder_LeftUntouched_DetectedByVerification` |
| 10 | `AgentOptionsValidator.CheckDataRoot`: cache diversa e non annidata, padre della radice = `Environment.GetFolderPath(CommonApplicationData)` | `AgentOptionsDataRootTests` (12 casi non validi, 2 validi, messaggi dedicati) |
| 11 | `Catalog/MediaCache.TryWriteTempAsync`: `.tmp` cancellato, poi `FileMode.CreateNew`; errori → `MediaEntrySkipped` | `MediaCacheProtectionTests.Download_PreexistingTmpHardLink_ExternalFileUntouched` (hard link vero con `mklink /H`), `Download_TmpNotDeletable_NothingWritten_Skipped`, `Download_StaleRegularTmp_ReplacedByNewContent` |
| 12 | `docs/guides/pilot-m4-agent-shell.md` paragrafi 13 (051+054, A1–A6 e sette launcher), 14 (052 passi 1–5 + C1), 15 (B1–B4); rimando del paragrafo 8 sostituito; `.skill/pilot-pc-checklist/SKILL.md` aggiornata (la sessione principale riesegue `scripts/setup-claude.ps1`) | revisione di `qa-engineer` |
| 13 | — | suite di agente, integrazione e shell verdi, 0 warning |

### Scostamenti e scelte lasciate libere dal piano

1. **Cartella `ProgramData` iniettabile nei test.** `AgentOptionsValidator` riceve un singleton `SystemFolders` (valore di sistema registrato in `AddAgentCore`); `Collect(options, env)` e `CheckDataRoot(options, failures)` usano il valore di sistema, gli overload con `programData` servono ai test. Senza questo gli host di prova `Wts` con le cartelle in `%TEMP%` (`AgentOptionsTests`, `EnrollCommandTests`) sarebbero falliti con codice 3 prima del controllo che provano. `AgentTestHost.Build` registra come `ProgramData` il padre della radice solo per cartelle in `%TEMP%`. In produzione nessuna differenza.
2. **Difesa in profondità nel filtro.** Un nome dell'elenco ammesso che è anche in `ForbiddenUserVariables` o ha un prefisso vietato si scarta comunque dal blocco dell'utente (il validatore lo impedisce già in `Wts`).
3. **`ChildEnvironmentPolicy`** riceve anche `ILogger` (per `ChildEnvironmentFiltered`).
4. **Primo controllo (Q93).** È la prima iterazione del supervisore dopo l'avvio, anche se in quel momento non c'è una sessione del cliente: una shell trovata in una sessione comparsa dopo è estranea. Conseguenza: se la sessione del cliente sparisce e torna (cambio utente verso l'amministratore e ritorno) la shell lasciata viva nella vecchia sessione viene terminata e sostituita (il piano chiede `Dispose` al cambio di sessione, quindi il PID non è più affidabile). Da osservare sul pilota.
5. **Terminazione non riuscita** di una shell estranea: evento esistente 1955 `ProcessTerminateFailed`, avviso `foreign-shell` comunque, poi avvio della propria (che uscirà per l'istanza singola se l'estranea resta viva: lo segnala il ciclo di crash).
6. **Processo uscito prima di `TryWatch`** (o sorveglianza non apribile): trattato come uscita, con il normale ritardo di riavvio.
7. **Validatore:** con `CacheDirectory` uguale o annidata rispetto a `DataDirectory` si riporta solo quel messaggio (gli altri controlli della radice si saltano).
8. **Integrazione:** `PipeFlowTests` toglie il supervisore come prima e quindi pubblica a mano il PID del client di prova in `SupervisedShellProcess` (le verifiche di percorso, sessione e utente restano quelle vere).

### Regole per il piano 055 (stesse dell'agente)

- **Proprietario esplicito alla creazione:** la cartella nasce con proprietario e DACL protetta nello stesso `CreateDirectory` (nessun istante con ACL ereditata o proprietario predefinito). L'agente usa SYSTEM (`S-1-5-18`); lo script usa Administrators (`S-1-5-32-544`). Proprietari fidati per entrambi: solo `S-1-5-18` e `S-1-5-32-544`.
- **Verifica dopo la creazione,** subito, sulla cartella appena creata: (1) non è un reparse point (attributi letti senza seguire il collegamento); (2) è una cartella; (3) proprietario ∈ {SYSTEM, Administrators}; (4) DACL attesa: protetta (`AreAccessRulesProtected`), nessuna voce ereditata, insieme delle voci esplicite uguale a quello atteso dopo il raggruppamento per (SID, tipo, `InheritanceFlags`, `PropagationFlags`) con i diritti uniti in OR. Il proprietario non entra nel confronto della DACL. Se uno dei punti non torna, o la creazione fallisce perché al suo posto c'è un file, motivo `changed-during-create` e nessuna modifica (niente `SetAccessControl`).
- **Cartella già esistente:** reparse point → `reparse-point`; non cartella → `not-a-directory`; proprietario diverso → `untrusted-owner`; tutte le cartelle del gruppo si verificano prima di qualunque modifica; la DACL si riapplica (solo DACL) solo se diversa e solo su cartelle verificate.
- **Radice (§5.4, solo `Wts`):** percorsi espansi, `GetFullPath`, senza separatore finale, confronto senza maiuscole. `CacheDirectory` ≠ `DataDirectory` e nessuna delle due dentro l'altra (prefisso con `\`); radice = padre di `DataDirectory`, non radice di un'unità, diversa da `ProgramData`, `Program Files` e `Windows`; **padre della radice esattamente** `Environment.GetFolderPath(CommonApplicationData)` (letto dal sistema, non da `%ProgramData%`); padre di `CacheDirectory` = radice. Il nome della radice resta configurabile.

**Stato finale: `chiuso` (2026-12-29).** M4 chiusa: QA verificato, revisione di sicurezza approvata con riserve (rilievi rimandati a M6 in `docs/02-piano-di-lavoro.md`), prova generale tablet + PC di Max riuscita (`docs/06-collaudo-pilota.md`).
