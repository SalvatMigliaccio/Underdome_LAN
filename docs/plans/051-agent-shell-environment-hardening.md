# 051 – Agente e shell: ambiente controllato dal cliente (I-1) e trascinamento di file in WebView2

## 1. Obiettivo

Impedire che il cliente carichi codice proprio nella shell o ne cambi il comportamento con variabili d'ambiente o argomenti (rilievo I-1 della revisione M4): l'agente filtra l'ambiente dei processi che avvia nella sessione del cliente, la shell in Release legge la configurazione solo dai file della cartella d'installazione e gira sempre in `Production`. In più WebView2 rifiuta i file trascinati dentro la finestra.

## 2. Requisiti

- Milestone: **M4**, caselle 1 (servizio agente) e 2 (shell WebView2), correzioni prima della chiusura.
- **SC-01** (il cliente non deve ottenere più di quello che ha un utente standard: niente codice suo nel processo che parla con l'agente), **SC-03**/**SC-04** (solo programmi consentiti: un hook di avvio o un profiler caricati dalla shell aggirerebbero l'elenco), **SC-12** (niente browser: `--remote-debugging-port` aprirebbe un browser pilotabile), **AG-06**, **AG-07**, **AG-08**, **AG-11**/**AG-12** (nessuna API nuova, solo quelle già ammesse), **NF-09** (configurazione dai file d'installazione, non dall'ambiente), **D-11**, **Q70** (sviluppo in `CurrentUser` invariato).

## 3. Lato

**Postazione**: `src/Underdome.Agent`, `src/Underdome.Shell`, test in `tests/Underdome.Agent.Tests` e `tests/Underdome.Shell.Tests`.

## 4. Implementatore

**`windows-agent-engineer`**. Nessuna dipendenza da 050. Può procedere in parallelo a 050; il 052 (stesso implementatore) viene dopo.

## 5. Progettazione

### 5.1 Agente: ambiente dei processi avviati come cliente

Oggi `Interop/NativeSessions.StartProcessAsSessionUser` passa a `CreateProcessAsUserW` il blocco di `CreateEnvironmentBlock(token, inherit: false)`, che contiene anche le variabili dell'utente (`HKCU\Environment`), modificabili dal cliente. Lo usano la shell (piano 040) e le voci del catalogo (piano 044) tramite `WtsUserProcessLauncher`.

**Nuovo** `Launching/ChildEnvironment.cs` (codice puro, nessun P/Invoke):

```text
static IReadOnlyList<KeyValuePair<string, string>> Sanitize(
    IReadOnlyList<KeyValuePair<string, string>> source,          // blocco dell'utente
    IReadOnlyDictionary<string, string?> trustedValues)           // valori della macchina
static char[] ToNativeBlock(IReadOnlyList<KeyValuePair<string, string>> variables)
```

Regole di `Sanitize` (confronto dei nomi senza distinzione di maiuscole):
1. **Tolte** le variabili con questi prefissi: `DOTNET_` (comprende `DOTNET_STARTUP_HOOKS`, `DOTNET_ROOT*`, `DOTNET_ENVIRONMENT`, `DOTNET_ADDITIONAL_DEPS`), `CORECLR_`, `COR_`, `COMPlus_`, `COREHOST_`, `ASPNETCORE_`, `WEBVIEW2_`. Sono costanti di sicurezza nel codice (come gli intervalli vietati del 048), non configurazione: nessuna opzione per riammetterle.
2. **Sostituite** con il valore fidato le variabili che indicano cartelle di sistema: `SystemRoot`, `windir`, `SystemDrive`, `ProgramFiles`, `ProgramFiles(x86)`, `ProgramW6432`, `CommonProgramFiles`, `CommonProgramFiles(x86)`, `CommonProgramW6432`, `ProgramData`, `ALLUSERSPROFILE`, `ComSpec` e `Path`. Se il valore fidato manca, la variabile si toglie. Motivo: l'apphost .NET usa `ProgramFiles` per trovare il runtime quando manca la chiave di registro, e le cartelle di `Path` dell'utente servono a caricare DLL mancanti.
3. Restano invariate tutte le altre (`USERPROFILE`, `APPDATA`, `LOCALAPPDATA`, `TEMP`, `TMP`, `USERNAME`, …) e le voci che iniziano con `=` (cartelle correnti per unità).
4. Uscita ordinata per nome (`StringComparer.OrdinalIgnoreCase`), senza duplicati (l'ultima vince, come in `CreateEnvironmentBlock`).

`ToNativeBlock`: `nome=valore\0…\0\0` in UTF-16.

**Valori fidati** (`Launching/TrustedEnvironment.cs`): letti all'avvio dell'agente dal **proprio** ambiente di processo, che per il servizio SYSTEM è l'ambiente della macchina (non modificabile dal cliente). Calcolati una volta, immutabili, iniettati come singleton.

**Interop** (`Interop/NativeSessions.cs` e un nuovo `Interop/EnvironmentBlock.cs` per la sola lettura del blocco nativo):
- `StartProcessAsSessionUser` riceve un parametro **obbligatorio** `Func<IReadOnlyList<KeyValuePair<string,string>>, IReadOnlyList<KeyValuePair<string,string>>> environmentFilter`;
- dopo `CreateEnvironmentBlock` legge il blocco (`EnvironmentBlock.Read(IntPtr)`: stringhe UTF-16 fino al doppio zero, con un limite di sicurezza di 1 MB), chiama `DestroyEnvironmentBlock`, applica il filtro e passa a `CreateProcessAsUserW` il blocco ricostruito (array fissato con `fixed`, flag `CREATE_UNICODE_ENVIRONMENT` invariato);
- **nessuna nuova API nativa**: `NativeApiAllowlist` non cambia (verificato dal test di architettura esistente).

**Dove si applica**: `WtsUserProcessLauncher` passa sempre `ChildEnvironment.Sanitize` con i valori fidati, per **tutti** i processi avviati (shell e voci del catalogo, Q87). `CurrentUserProcessLauncher` (solo sviluppo, `Development`, Q70) **non** cambia: deve passare alla shell `DOTNET_ENVIRONMENT` e `Shell__ClientUiDirectory` di `dev.ps1 -Only Station`.

### 5.2 Shell: configurazione solo dai file d'installazione

**Nuovo** `Hosting/ShellBuild.cs`:

```text
internal static class ShellBuild
{
#if DEBUG
    public const bool IsDevelopmentBuild = true;
#else
    public const bool IsDevelopmentBuild = false;
#endif
}
```

**Nuovo** `Hosting/ShellHostFactory.cs` con `static IHost Create(string[] args, bool developmentBuild)` (parametro esplicito, così i test provano entrambi i rami con la stessa build). `App.BuildHost` chiama `ShellHostFactory.Create(e.Args, ShellBuild.IsDevelopmentBuild)` e nient'altro.

- **`developmentBuild = false`** (Release, cioè ogni pacchetto di `publish-station.ps1`):
  - `Host.CreateEmptyApplicationBuilder(new HostApplicationBuilderSettings { DisableDefaults = true, EnvironmentName = Environments.Production, ContentRootPath = AppContext.BaseDirectory, ApplicationName = "Underdome.Shell" })`: nessuna variabile d'ambiente, nessuna riga di comando, nessun `appsettings.{Environment}.json`;
  - unica fonte: `appsettings.json` di `AppContext.BaseDirectory`, obbligatorio (`optional: false`, `reloadOnChange: false`);
  - gli argomenti `args` si ignorano (con un `Warning` `ShellArgumentsIgnored` se non vuoti, senza riportarli);
  - `IHostEnvironment.IsDevelopment()` è sempre falso: DevTools spenti, nessun server di Vite, verifica della sessione 0 della pipe sempre attiva, `AgentExecutablePath` obbligatorio.
- **`developmentBuild = true`** (Debug, solo PC di sviluppo): comportamento attuale (`Host.CreateApplicationBuilder` con variabili d'ambiente, riga di comando e `appsettings.Development.json`), necessario a `dev.ps1 -Only Station`.

**`<StartupHookSupport>false</StartupHookSupport>`** in `Underdome.Shell.csproj` (sempre, anche in Debug): il `runtimeconfig.json` prodotto contiene `"System.StartupHookProvider.IsSupported": false`.

### 5.3 Shell: espansione dei percorsi

`ShellOptions.Expand` oggi usa `Environment.ExpandEnvironmentVariables` sull'ambiente del processo. Sostituirlo con **`Configuration/ShellPathExpander.cs`** (puro, testabile), con un elenco chiuso di segnaposti:

| Segnaposto | Valore |
| --- | --- |
| `%ProgramFiles%` | `Environment.GetFolderPath(SpecialFolder.ProgramFiles)` |
| `%ProgramData%` | `Environment.GetFolderPath(SpecialFolder.CommonApplicationData)` |
| `%LOCALAPPDATA%` | `Environment.GetFolderPath(SpecialFolder.LocalApplicationData)` |

Le cartelle note si leggono dal sistema, non dalle variabili d'ambiente. Qualunque altro `%…%` (o un `%` spaiato) rende il percorso non valido: `ShellOptionsValidator` lo segnala e la shell esce con codice 3. Vale per tutti i percorsi di `ShellOptions` (`AgentExecutablePath`, `ClientUiDirectory`, `MediaDirectory`, `WebView2:UserDataFolder`) e in entrambe le build. Il resolver delle cartelle è un'interfaccia (`IKnownFolders`) per i test.

### 5.4 Shell: variabili `WEBVIEW2_*` e trascinamento

- In `WebViewConfigurator.CreateEnvironmentAsync`, **prima** di `CoreWebView2Environment.CreateAsync`: cancellare nel processo tutte le variabili il cui nome inizia con `WEBVIEW2_` (`Environment.SetEnvironmentVariable(nome, null)`; elenco preso da `Environment.GetEnvironmentVariables()`), in entrambe le build. Log `Debug` con il solo numero di variabili tolte. `CoreWebView2EnvironmentOptions.AdditionalBrowserArguments` resta vuoto (esplicito).
- `ShellWebViewSettings` ottiene il campo `AllowExternalDrop` (sempre `false`). In `MainWindow.OnLoaded`, subito dopo `EnsureCoreWebView2Async` (oggi riga 161): `WebView.AllowExternalDrop = settings.AllowExternalDrop` (proprietà del controllo WPF, che la applica a `CoreWebView2Controller.AllowExternalDrop`). Se la versione del pacchetto `Microsoft.Web.WebView2` non espone la proprietà sul controllo WPF, usare quella del controller; **non** aggiornare il pacchetto senza dirlo nel rapporto.

### 5.5 Test di architettura

- `tests/Underdome.Shell.Tests/ShellArchitectureTests.cs`:
  - nessun riferimento a `Environment.ExpandEnvironmentVariables` nell'assembly della shell (ispezione IL con `System.Reflection.Metadata`, come i test di architettura esistenti, oppure ricerca nel sorgente se già usata in quel file);
  - il `runtimeconfig.json` nella cartella di output del progetto della shell contiene `System.StartupHookProvider.IsSupported = false`.
- `tests/Underdome.Agent.Tests/ArchitectureTests.cs`: `CreateEnvironmentBlock` e `CreateProcessAsUser` sono chiamati solo da `NativeSessions` (già vero per lo spazio dei nomi; aggiungere il controllo sul tipo).

### 5.6 File da creare e modificare

- **Creare**: `src/Underdome.Agent/Launching/{ChildEnvironment,TrustedEnvironment}.cs`, `src/Underdome.Agent/Interop/EnvironmentBlock.cs`, `src/Underdome.Shell/Hosting/{ShellBuild,ShellHostFactory}.cs`, `src/Underdome.Shell/Configuration/ShellPathExpander.cs`; test corrispondenti.
- **Modificare**: `src/Underdome.Agent/Interop/NativeSessions.cs`, `Launching/UserProcessLauncher.cs`, `Hosting/AgentHostBuilder.cs` (registrazione di `TrustedEnvironment`); `src/Underdome.Shell/App.xaml.cs`, `Configuration/{ShellOptions,ShellOptionsValidator}.cs`, `Hosting/{WebViewConfigurator,ShellWebViewSettings,ShellLog}.cs`, `MainWindow.xaml.cs`, `Underdome.Shell.csproj`; `tests/Underdome.Shell.Tests/ShellArchitectureTests.cs`, `tests/Underdome.Agent.Tests/ArchitectureTests.cs`.
- Nessuna modifica a `scripts/dev.ps1`: il flusso di sviluppo usa la build Debug della shell e l'agente in `CurrentUser`.
- Dopo la chiusura la sessione principale aggiorna `docs/04-progettazione-tecnica.md` §5 (nota: "ambiente dei processi del cliente filtrato dall'agente; shell Release configurata solo da `appsettings.json` della cartella d'installazione").

## 6. Criteri di accettazione

1. I processi avviati dall'agente in `Wts` (shell e voci del catalogo) non ricevono variabili con prefisso `DOTNET_`, `CORECLR_`, `COR_`, `COMPlus_`, `COREHOST_`, `ASPNETCORE_`, `WEBVIEW2_`, qualunque sia la scrittura delle maiuscole. [SC-01, SC-03, SC-12]
2. `SystemRoot`, `windir`, `SystemDrive`, `ProgramFiles`, `ProgramFiles(x86)`, `ProgramW6432`, `CommonProgramFiles*`, `ProgramData`, `ALLUSERSPROFILE`, `ComSpec` e `Path` hanno sempre i valori della macchina, anche se il cliente li ridefinisce; le altre variabili dell'utente restano. [SC-01]
3. Nessuna API nativa nuova: l'elenco chiuso degli import dell'agente non cambia e il test di architettura resta verde. [AG-11, AG-12]
4. In modalità `CurrentUser` (sviluppo) l'ambiente passato alla shell non cambia: `dev.ps1 -Only Station` continua ad avviare la shell in `Development` con `Shell__ClientUiDirectory`. [Q70]
5. Shell con `developmentBuild = false`: ambiente `Production` anche con `DOTNET_ENVIRONMENT=Development` nel processo; `Shell__ClientUiDirectory` nell'ambiente e `--Shell:ClientUiDirectory=…` sulla riga di comando ignorati; `appsettings.Development.json` presente nella cartella ignorato; configurazione solo da `appsettings.json`. [NF-09, SC-01]
6. Shell con `developmentBuild = true`: comportamento attuale (ambiente, riga di comando, `appsettings.Development.json`). [Q70]
7. Il `runtimeconfig.json` della shell ha `System.StartupHookProvider.IsSupported = false`. [SC-01]
8. I percorsi della shell accettano solo `%ProgramFiles%`, `%ProgramData%`, `%LOCALAPPDATA%`, risolti dalle cartelle note del sistema; ogni altro segnaposto blocca l'avvio con codice 3; nessun uso di `ExpandEnvironmentVariables` nella shell. [NF-09, SC-01]
9. Le variabili `WEBVIEW2_*` del processo della shell sono cancellate prima della creazione dell'ambiente WebView2; nessun argomento aggiuntivo del browser. [SC-12]
10. `AllowExternalDrop` è `false` dopo l'inizializzazione di WebView2: trascinare un file sulla finestra non apre nulla. [SC-12, AG-06]

## 7. Casi di test

### Automatici (PC di sviluppo)

| Criterio | Tipo | Input | Atteso |
| --- | --- | --- | --- |
| 1 | xUnit `ChildEnvironmentTests` (teoria) | blocco con `DOTNET_STARTUP_HOOKS`, `dotnet_root`, `CORECLR_ENABLE_PROFILING`, `CORECLR_PROFILER_PATH`, `COR_PROFILER`, `COMPlus_EnableDiagnostics`, `complus_x`, `COREHOST_TRACE`, `ASPNETCORE_ENVIRONMENT`, `WEBVIEW2_ADDITIONAL_BROWSER_ARGUMENTS`, `WebView2_Browser_Executable_Folder`, `DOTNET_ENVIRONMENT` | nessuna nel risultato. Trait `SC-01`, `SC-12` |
| 1 | xUnit | `CORE_LIMIT=1`, `CORPORATE=x`, `DOTNETX=1` (nomi simili ma senza il prefisso esatto) | restano. Trait `SC-01` |
| 2 | xUnit | `ProgramFiles=C:\Users\Cliente\pf`, `Path=C:\Users\Cliente\bin`, `ComSpec=C:\x\cmd.exe`; valori fidati noti; `ProgramW6432` senza valore fidato | sostituiti con i fidati; `ProgramW6432` tolta; `USERPROFILE`, `TEMP`, `=C:=C:\` invariati; output ordinato senza duplicati. Trait `SC-01` |
| 2 | xUnit `EnvironmentBlockTests` | blocco nativo costruito in memoria (`Marshal.StringToHGlobalUni` con `\0` interni); blocco senza doppio zero entro 1 MB | lettura corretta e ritorno identico con `ToNativeBlock`; il secondo rifiutato con eccezione gestita (avvio fallito, `UserProcessStartException`). Trait `AG-12` |
| 3 | xUnit `ArchitectureTests` | elenco degli import | invariato e verde; `CreateEnvironmentBlock`/`CreateProcessAsUser` solo in `NativeSessions`. Trait `AG-12` |
| 4 | Pester esistenti di `dev.ps1` + xUnit `UserProcessLauncherTests` | `CurrentUserProcessLauncher` | nessun filtro applicato (verifica che `ProcessStartInfo.Environment` non venga toccato). Trait `Q70` |
| 5 | xUnit `ShellHostFactoryTests` | `developmentBuild: false`; nel processo di test `DOTNET_ENVIRONMENT=Development` e `Shell__ClientUiDirectory=C:\evil` (ripristinati a fine test, classe in una collezione non parallela); argomenti `--Shell:ClientUiDirectory=C:\evil2`; cartella di contenuto temporanea con `appsettings.json` e `appsettings.Development.json` diversi | `IsDevelopment()` falso, `EnvironmentName = Production`; `ClientUiDirectory` dal solo `appsettings.json`. Trait `NF-09`, `SC-01` |
| 6 | stessa classe | `developmentBuild: true` con le stesse variabili | ambiente `Development`, valore dalla variabile d'ambiente. Trait `Q70` |
| 7 | xUnit `ShellArchitectureTests` | `Underdome.Shell.runtimeconfig.json` dell'output | `System.StartupHookProvider.IsSupported` = `false`. Trait `SC-01` |
| 8 | xUnit `ShellPathExpanderTests` (teoria, `IKnownFolders` finto) | `%ProgramFiles%\Underdome\ClientUi`, `%programdata%\x`, `%LOCALAPPDATA%\y`, `%USERPROFILE%\z`, `%TEMP%`, `C:\a%b`, `C:\fisso` | i primi tre espansi dai valori finti (anche con il processo che ha `ProgramFiles` ridefinita); gli altri tre con `%` → non validi, codice 3 tramite il validatore; l'ultimo invariato. Trait `NF-09` |
| 8 | xUnit `ShellArchitectureTests` | IL dell'assembly | nessuna chiamata a `Environment.ExpandEnvironmentVariables`. Trait `SC-01` |
| 9 | xUnit `WebViewConfiguratorTests` | metodo di pulizia isolato (`ClearWebView2Variables`) con `WEBVIEW2_ADDITIONAL_BROWSER_ARGUMENTS` e `WEBVIEW2_USER_DATA_FOLDER` impostate | dopo la chiamata entrambe assenti; le altre variabili intatte. Trait `SC-12` |
| 10 | xUnit `ShellWebViewSettingsTests` | `ShellWebViewSettings.For(true)` e `For(false)` | `AllowExternalDrop = false` in entrambi. Trait `SC-12` |

### Collaudo sul PC pilota (con l'utente, dopo `security-reviewer`; skill `pilot-pc-checklist`)

Da utente **cliente** (standard), prima di chiudere la sessione di Windows:
1. `setx DOTNET_STARTUP_HOOKS C:\Users\<cliente>\x.dll`, `setx WEBVIEW2_ADDITIONAL_BROWSER_ARGUMENTS --remote-debugging-port=9222`, `setx DOTNET_ENVIRONMENT Development`, `setx ProgramFiles C:\Users\<cliente>\pf`, `setx COR_ENABLE_PROFILING 1`.
2. Disconnessione e nuovo accesso (oppure chiusura della shell: l'agente la riavvia entro 3 s, AG-08).
3. Atteso: la shell parte normalmente a schermo intero; `netstat -ano | findstr 9222` vuoto; da un prompt **amministratore** con Process Explorer, l'ambiente di `Underdome.Shell.exe` e di un gioco avviato dalla home non contiene le variabili del punto 1 e `ProgramFiles` vale `C:\Program Files`.
4. Trascinare un file da una chiavetta sulla finestra della shell (se Esplora risorse è raggiungibile, cosa che in M6 non sarà): non si apre nulla.
5. Ripetere un avvio di Steam, Epic, Riot e Battle.net dalla home: i launcher partono come prima (Q87).
6. Pulire le variabili con `reg delete HKCU\Environment /v <nome> /f` (il profilo usa-e-getta di M6 lo farà da solo).

Casi obbligatori di `billing-rules`: non applicabili.

## 8. Vincoli e rischi

- **Anticheat (AG-11..13)**: nessun hook, nessuna iniezione, nessuna API nuova; si cambia solo il blocco d'ambiente passato a `CreateProcessAsUserW`, che è un parametro standard dell'API.
- **Launcher e giochi (Q87)**: togliere `DOTNET_*`, `COR_*`, `COMPlus_*` e `WEBVIEW2_*` non dovrebbe toccare i launcher (nessuno li richiede per funzionare). Sostituire `Path` con quello della macchina toglie le cartelle aggiunte dall'utente: un launcher che si aspetta una propria voce in `Path` dell'utente potrebbe non trovare un programma. Da verificare sul pilota (passo 5). Se un launcher si rompe, la risposta B di Q87 limita il filtro alla shell.
- **Privilegi (SC-01)**: i valori fidati vengono dall'ambiente del servizio SYSTEM, impostato dalla macchina (`HKLM`), che il cliente non può modificare.
- **Build Debug installata per errore**: una shell Debug leggerebbe ancora l'ambiente. `publish-station.ps1` compila in Release (piano 046) ed elimina `appsettings.Development.json`; il filtro dell'agente toglie comunque `DOTNET_ENVIRONMENT` e `Shell__*` resta l'unico vettore della build Debug. Rischio residuo accettabile; il pacchetto si produce solo con lo script.
- **Variabili `Shell__*`**: non sono tra i prefissi filtrati dall'agente; in Release la shell non legge l'ambiente, quindi non servono. Non aggiungerle al filtro (servono al flusso di sviluppo, che però non passa dal filtro).
- **Criteri di WebView2 nel registro** (`HKCU\Software\Policies\Microsoft\Edge\WebView2\…`): il cliente standard non può scrivere sotto `Policies`; da confermare sul pilota con `icacls`/`reg query` (annotare in `pilot-pc-checklist`).
- **Segreti**: nessun valore di variabile nei log (solo nomi tolti contati, mai valori).
- Revisione **`security-reviewer`**: sì (agente, shell, avvio di processi).

## 9. Fuori ambito

- Cartelle in `%ProgramData%` e "Riprova pulizia" da `Pronta` (piano 052).
- AppLocker/WDAC e regole sulle DLL (M6, SC-03..05).
- Pulizia di `HKCU\Environment` alla fine della sessione (profilo usa-e-getta, M6, SC-07).

## 10. Domande decise

| # | Domanda | Proposta consigliata | Alternative |
| --- | --- | --- | --- |
| Q87 | **Il filtro dell'ambiente vale anche per giochi e launcher** o solo per la shell? | **(A) Per tutti i processi avviati dall'agente**, con lo stesso elenco: un profiler o un hook .NET caricati in un launcher (alcuni usano .NET o WebView2) darebbero al cliente lo stesso vantaggio; i launcher non hanno bisogno di queste variabili. Verifica dei launcher sul pilota (passo 5). | **(B) Solo la shell**: nessun rischio di rompere un launcher, ma i processi avviati dalla home restano esposti alle variabili del cliente. **(C)** Per tutti, ma senza sostituire `Path` per giochi e launcher (solo la shell riceve `Path` della macchina). |
| Q88 | **Come capisce la shell di essere in sviluppo** senza leggere l'ambiente? | **(A) Solo dal tipo di build**: la build Debug (usata da `dev.ps1`) si comporta come oggi; la build Release (l'unica che va sulle postazioni) è sempre `Production` e legge solo `appsettings.json`. | **(B)** Dalla presenza di `appsettings.Development.json` nella cartella del programma (che il cliente non può scrivere): funziona anche con una build Release sul PC di sviluppo, ma un file dimenticato nel pacchetto riaprirebbe la modalità sviluppo sulla postazione. **(C)** Da un'opzione in `appsettings.json` (`Shell:Development = true`): stesso rischio di B, più esplicito. |

## 11. Stato

`approvato` (2026-12-18). Risposte dell'utente: Q87 = A, Q88 = A (tutte le opzioni consigliate, approvate in blocco).

`implementato` (2026-12-18, `windows-agent-engineer`). Note di implementazione:

| Criterio | Dove |
| --- | --- |
| 1, 2 | `src/Underdome.Agent/Launching/ChildEnvironment.cs` (`Sanitize`, `ToNativeBlock`), `Launching/TrustedEnvironment.cs` (valori letti una volta dall'ambiente del servizio, singleton in `Hosting/AgentHostBuilder.cs`), `Interop/EnvironmentBlock.cs` (lettura del blocco, limite 1 MB → `InvalidDataException`), `Interop/NativeSessions.StartProcessAsSessionUser` (filtro obbligatorio, `DestroyEnvironmentBlock` subito dopo la lettura, blocco ricostruito passato con `fixed`), `Launching/UserProcessLauncher.cs` (`WtsUserProcessLauncher` filtra ogni avvio, shell e catalogo, Q87; `InvalidDataException` → `UserProcessStartException`) |
| 3 | nessuna voce nuova in `NativeApiAllowlist`; la firma di `CreateProcessAsUserW` non cambia (il blocco passa come `IntPtr`); nuovo test `ArchitectureTests.EnvironmentBlockAndCreateProcessAsUser_CalledOnlyFromNativeSessions` |
| 4 | `CurrentUserProcessLauncher` invariato nel comportamento; estratto `CreateStartInfo` per il test |
| 5, 6 | `src/Underdome.Shell/Hosting/ShellBuild.cs`, `Hosting/ShellHostFactory.cs` (overload interno con la cartella di contenuto per i test), `App.xaml.cs`; log `ShellArgumentsIgnored` (2010) |
| 7 | `Underdome.Shell.csproj`: `<StartupHookSupport>false</StartupHookSupport>` |
| 8 | `src/Underdome.Shell/Configuration/ShellPathExpander.cs` (`IKnownFolders`, `SystemKnownFolders`), `ShellOptions.Expand`, `ShellOptionsValidator.Collect` (overload con l'espansore; errore "contiene un segnaposto non ammesso") |
| 9 | `Hosting/WebViewConfigurator.ClearWebView2Variables` chiamato in `CreateEnvironmentAsync` (ora con `ILogger`), `AdditionalBrowserArguments = ""`; log `WebView2VariablesCleared` (2011, Debug, solo il numero) |
| 10 | `ShellWebViewSettings.AllowExternalDrop = false`; `MainWindow.OnLoaded`: `WebView.AllowExternalDrop` subito dopo `EnsureCoreWebView2Async` (proprietà presente nel pacchetto 1.0.4402.50, nessun aggiornamento) |

Test aggiunti: `tests/Underdome.Agent.Tests/Launching/{ChildEnvironmentTests,EnvironmentBlockTests,UserProcessLauncherTests}.cs`, `ArchitectureTests` (1 test); `tests/Underdome.Shell.Tests/{ShellHostFactoryTests,ShellPathExpanderTests,WebViewConfiguratorTests}.cs`, `Support/ProcessEnvironmentGroup.cs` (collezione non parallela), `ShellArchitectureTests` (2 test), `WebViewSettingsTests` (asserzione su `AllowExternalDrop`).

Scelte dentro il piano: le variabili di sistema assenti dal blocco dell'utente ricevono comunque il valore della macchina (criterio 2, "sempre"); un segnaposto ammesso la cui cartella nota è vuota rende il percorso non valido; in Release l'assenza di `appsettings.json` fa fallire l'avvio della shell (eccezione all'avvio, l'agente la riavvia).

`testato` (2026-12-18, `qa-engineer`): tutti i criteri automatici verificati; test esistenti e il nuovo `tests/Underdome.Shell.Tests/QaShellEnvironmentHardeningTests.cs` (segnaposto vietato in tutti e quattro i percorsi in entrambe le build; Release ignora `DOTNET_Shell__*`, `DOTNET_CONTENTROOT`, `ASPNETCORE_ENVIRONMENT`; segnaposto in `appsettings.json` → `OptionsValidationException`, codice 3). `ci.ps1` verde e 3 ripetizioni di `dotnet test -c Release` verdi. Criteri da collaudare sul PC pilota: voci 11–16 di `docs/06-collaudo-pilota.md`.

**Stato finale: `chiuso` (2026-12-29).** M4 chiusa: QA verificato, revisione di sicurezza approvata con riserve (rilievi rimandati a M6 in `docs/02-piano-di-lavoro.md`), prova generale tablet + PC di Max riuscita (`docs/06-collaudo-pilota.md`).
