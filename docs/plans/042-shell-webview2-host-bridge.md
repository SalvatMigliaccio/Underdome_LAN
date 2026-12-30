# 042 – Shell: finestra a schermo intero con WebView2, client della pipe, ponte verso il frontend, primo piano e chiusura ordinata

## 1. Obiettivo

Trasformare lo scheletro WPF di `Underdome.Shell` nella shell vera: una finestra a schermo intero (non sopra i giochi) che ospita `web/client-ui` in WebView2 da file locali, si collega all'agente con la named pipe verificando che dall'altra parte ci sia davvero l'agente, fa passare tra frontend e agente solo i messaggi ammessi, segnala all'agente la finestra in primo piano e chiude in modo ordinato le finestre che l'agente le indica.

## 2. Requisiti

- Milestone: **M4**, casella 2.
- **AG-06** (la shell è l'interfaccia del cliente, senza desktop: la sostituzione di Esplora risorse è M6), **AG-08** (la shell è riavviabile: si chiude solo se lo chiede Windows o l'agente la termina), **AG-11** (nessun hook, nessun overlay sopra i giochi: finestra **non** `Topmost`), **AG-12** (solo finestra in primo piano ed elenco finestre), **AG-13** (nessuna scorciatoia intercettata nel codice), **SC-01** (utente standard, `asInvoker`), **SC-11**/**SC-12** (nessuna navigazione esterna, nessun browser), **AG-04** e **FE-04** (primo piano, sospensione del frontend), **AG-10** (chiusura ordinata, Q73), **FE-03**, **FE-11**, **NF-03**, **NF-09**, **NF-10**.

## 3. Lato

**Postazione**: `src/Underdome.Shell`, nuovo progetto di test `tests/Underdome.Shell.Tests`.

## 4. Implementatore

**`windows-agent-engineer`**. Dipende da **034** (contratti e fixture). Per le prove complete serve **041** (pipe dell'agente); il frontend minimo arriva con **043** (fino ad allora si carica il `client-ui` segnaposto).

## 5. Progettazione

### 5.1 Avvio e configurazione

- Pacchetti nuovi (centralizzati): `Microsoft.Web.WebView2` (motivo: §1, shell WebView2), `Microsoft.Extensions.Hosting` (configurazione, opzioni, log) e `Microsoft.Extensions.Logging.EventLog` (sorgente `Underdome.Shell`, registrata dallo script d'installazione del 046; se manca, i log si perdono senza errori).
- `App.xaml.cs`: mutex di istanza singola `Local\Underdome.Shell` (per sessione): una seconda istanza esce subito con codice 0. Nessun `StartupUri`: la finestra si crea dopo aver letto la configurazione.
- `appsettings.json` nella cartella della shell (`Shell:*`) e `appsettings.Development.json`:

| Chiave | Predefinito | Note |
| --- | --- | --- |
| `Shell:Pipe:Name` | `Underdome.Shell` | uguale ad `Agent:Pipe:Name` |
| `Shell:Pipe:ReconnectMilliseconds` | `500` | |
| `Shell:AgentExecutablePath` | `%ProgramFiles%\Underdome\Agent\Underdome.Agent.exe` | verifica del server della pipe |
| `Shell:ClientUiDirectory` | `%ProgramFiles%\Underdome\ClientUi` | `dist` di `web/client-ui` |
| `Shell:MediaDirectory` | `%ProgramData%\Underdome\Cache\media` | immagini del catalogo (039) |
| `Shell:AppHost` / `Shell:MediaHost` | `app.underdome.example` / `media.underdome.example` | nomi virtuali WebView2 (dominio riservato, mai risolto in rete) |
| `Shell:WebView2:UserDataFolder` | `%LOCALAPPDATA%\Underdome\WebView2` | nel profilo del cliente: sparisce con il profilo usa-e-getta (M6) |
| `Shell:Foreground:PollMilliseconds` | `1000` | |
| `Shell:DevServerUrl` | `""` | solo `Development` e solo `http://localhost:<porta>` (Vite), altrimenti ignorato con avviso |

Fuori da `Development`: DevTools spenti sempre, `DevServerUrl` ignorato.

### 5.2 Finestra (`MainWindow.xaml`)

- `WindowStyle="None"`, `ResizeMode="NoResize"`, `WindowState="Maximized"`, sfondo nero, **`Topmost="False"`** (AG-11: la shell non resta mai sopra un gioco), `ShowInTaskbar="False"`.
- Titolo da risorse (`AppTitle`, già esistente, NF-10). Testi visibili della shell (es. "Collegamento alla postazione in corso…", "Interfaccia non disponibile") in `Properties/Resources.resx`.
- `Closing`: annullato (Alt+F4, chiusura da barra), salvo durante la fine della sessione di Windows (`Application.SessionEnding`). Nessun hook né `RegisterHotKey`: è il normale evento della finestra.
- Crash del processo del browser di WebView2 (`ProcessFailed` di tipo `BrowserProcessExited`) → la shell esce con codice 1 e la riavvia l'agente (040). `RenderProcessExited` → ricarica della pagina una volta, poi uscita.

### 5.3 WebView2 (`Hosting/WebViewConfigurator.cs`)

- `CoreWebView2Environment.CreateAsync(browserExecutableFolder: null, userDataFolder, options)` (runtime Evergreen, Q75); `AreBrowserExtensionsEnabled = false`.
- Impostazioni: `AreDevToolsEnabled = false` (`true` solo in `Development`), `AreDefaultContextMenusEnabled = false`, `AreDefaultScriptDialogsEnabled = false`, `IsStatusBarEnabled = false`, `IsZoomControlEnabled = false`, `IsPinchZoomEnabled = false`, `AreBrowserAcceleratorKeysEnabled = false` (niente F5, Ctrl+P, Ctrl+F…), `IsPasswordAutosaveEnabled = false`, `IsGeneralAutofillEnabled = false`, `IsSwipeNavigationEnabled = false`, `IsWebMessageEnabled = true`.
- `SetVirtualHostNameToFolderMapping(AppHost, ClientUiDirectory, Deny)` e `(MediaHost, MediaDirectory, DenyCors)`.
- Navigazione (`Hosting/NavigationPolicy.cs`, funzione pura): consentiti solo `https://{AppHost}/…` (e `DevServerUrl` in sviluppo). `NavigationStarting` e `FrameNavigationStarting` fuori elenco → `Cancel`; `NewWindowRequested` → `Handled = true` senza aprire nulla; `DownloadStarting` → `Cancel`; `PermissionRequested` → `Deny` per tutto.
- Pagina iniziale `https://{AppHost}/index.html`.

### 5.4 Client della pipe (`Pipes/AgentPipeClient.cs`)

- `NamedPipeClientStream(".", name, InOut, Asynchronous)`; tentativi ogni `ReconnectMilliseconds`; dopo la connessione:
  - **verifica del server** (`Pipes/PipeServerVerifier.cs`): `GetNamedPipeServerProcessId` → pid; `ProcessIdToSessionId(pid) = 0` (sessione dei servizi: un processo del cliente non può stare lì); percorso dell'immagine (`OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION)` + `QueryFullProcessImageNameW`) uguale ad `AgentExecutablePath` se leggibile. In `Development` la sessione 0 non è richiesta (l'agente gira da console). Verifica fallita → chiusura, `Warning`, nuovo tentativo; nessun messaggio inviato.
  - `shellHello(ProtocolVersion, ShellVersion)` e attesa del `result`.
- Formato: copia di `PipeFraming` (4 byte little-endian, max 64 KB), verificata con le fixture d'oro del 034.
- Pipe giù: le richieste del frontend ricevono subito `result` `Failed` con `agent-unavailable`; alla riconnessione la shell manda `connectivityChanged` e chiede un `getSnapshot` per conto del frontend.

### 5.5 Ponte con il frontend (`Bridge/WebBridge.cs`)

- `WebMessageReceived`: accettato solo se `e.Source` inizia con `https://{AppHost}/` (o `DevServerUrl` in sviluppo); al massimo 64 KB; deserializzato in `ShellMessage`; inoltrato all'agente **solo** se il tipo è in `ShellMessageRouting.FrontendToAgentTypes`; altrimenti scartato e registrato.
- Messaggi dall'agente: inoltrati al frontend con `PostWebMessageAsJson` solo se in `AgentToFrontendTypes`; `closeWindows` gestito internamente (5.7).
- Dopo `NavigationCompleted` riuscito: `shellInfo(MediaBaseUrl = "https://{MediaHost}/", ProtocolVersion)`.

### 5.6 Primo piano e sospensione (`Foreground/ForegroundWatcher.cs`, Q61, FE-04)

- `DispatcherTimer` ogni `PollMilliseconds`: `GetForegroundWindow` → `GetWindowThreadProcessId` → pid (o `null`); se cambia → `foregroundReport(pid)` all'agente.
- `foregroundChanged` dall'agente con `ShellInForeground = false` e `GameInForeground = true` → WebView2 nascosto (`Visibility = Collapsed`) e `CoreWebView2.TrySuspendAsync()`; `Window.Activated` → visibile e `Resume()`. Il frontend riceve comunque il messaggio (M5 decide le animazioni).

### 5.7 Chiusura ordinata (`Foreground/WindowCloser.cs`, Q73)

Su `closeWindows(OperationId, ProcessIds)`: `EnumWindows`; per ogni finestra di primo livello visibile (`IsWindowVisible`) il cui processo (`GetWindowThreadProcessId`) è nell'elenco, **non** è la shell stessa e sta nella stessa sessione della shell (`ProcessIdToSessionId`) → `PostMessageW(hwnd, WM_CLOSE, 0, 0)`. Risponde `closeWindowsDone(OperationId, numero di finestre)`. L'unico messaggio inviato a finestre altrui è `WM_CLOSE`, tramite un solo metodo `RequestClose(hwnd)` (nessun altro uso di `PostMessage`/`SendMessage`).

### 5.8 Import nativi ammessi (`Interop/`, elenco chiuso in `tests/Underdome.Shell.Tests/NativeApiAllowlist.cs`)

`user32`: `GetForegroundWindow`, `GetWindowThreadProcessId`, `EnumWindows`, `IsWindowVisible`, `PostMessageW`; `kernel32`: `GetNamedPipeServerProcessId`, `ProcessIdToSessionId`, `OpenProcess`, `QueryFullProcessImageNameW`, `CloseHandle`.

### 5.9 Progetto di test `tests/Underdome.Shell.Tests`

`net10.0-windows`, riferimento a `Underdome.Shell` e `Underdome.Contracts`; aggiunto alla soluzione. Test di architettura (elenco degli import; nessun `Topmost = true`/`Topmost="True"`; nessun `RegisterHotKey`, `SetWindowsHookEx`, `SetWinEventHook`, `SendInput`, `keybd_event`; `PostMessageW` chiamato solo da `RequestClose` con `WM_CLOSE`; manifest assente o `asInvoker`), più test delle classi pure.

## 6. Criteri di accettazione

1. La shell si avvia a schermo intero senza bordi, non `Topmost`, non elevata; una seconda istanza nella stessa sessione esce subito. [AG-06, AG-11, SC-01]
2. Alt+F4 non chiude la shell; un crash del processo del browser fa uscire la shell (e l'agente la riavvia). [AG-08]
3. Il frontend si carica solo da file locali tramite il nome virtuale; ogni altra navigazione, nuova finestra, download o permesso è bloccato; DevTools, menu contestuale, tasti del browser e zoom sono spenti fuori da `Development`. [SC-11, SC-12, AG-06]
4. La shell parla solo con un server della pipe nella sessione 0 con il percorso dell'agente (in produzione) e si presenta con `shellHello`. [SC-01]
5. Dal frontend passano all'agente solo i 7 tipi ammessi, solo dall'origine dell'app e sotto i 64 KB; dall'agente al frontend solo i tipi ammessi; pipe giù → `agent-unavailable`. [AG-07, SC-01]
6. La shell segnala all'agente il processo in primo piano quando cambia e si sospende quando un gioco è in primo piano. [AG-04, FE-04, NF-03]
7. `closeWindows` manda solo `WM_CLOSE` alle finestre visibili dei processi indicati nella stessa sessione, mai alla shell, e risponde con il numero di finestre. [AG-10, AG-11]
8. Import nativi solo dall'elenco; nessun hook, tasto rapido, input simulato o finestra sopra i giochi. [AG-11, AG-12, AG-13]
9. Percorsi, nomi e intervalli da configurazione; testi da risorse. [NF-09, NF-10]

## 7. Casi di test

### Automatici (PC di sviluppo)

| Criterio | Tipo | Input | Atteso |
| --- | --- | --- | --- |
| 1, 8 | xUnit `ShellArchitectureTests` | assembly e XAML della shell | nessun `Topmost`, `RegisterHotKey`, hook, `SendInput`; import solo dall'elenco. Trait `AG-11`, `AG-12`, `AG-13` |
| 3 | xUnit `NavigationPolicyTests` `[Theory]` | `https://app.underdome.example/index.html`; `https://app.underdome.example.evil.com/`; `http://app.underdome.example/`; `https://store.steampowered.com/`; `file:///C:/Windows`; `DevServerUrl` in `Production` | consentito solo il primo (e il dev server solo in `Development`). Trait `SC-11` |
| 3 | xUnit `WebViewSettingsTests` (impostazioni calcolate da una funzione pura `ShellWebViewSettings.For(environment)`) | `Production`, `Development` | valori di 5.3; DevTools solo in `Development`. Trait `SC-12` |
| 4 | xUnit `PipeServerVerifierTests` (API finte) | server in sessione 1; sessione 0 con percorso diverso; sessione 0 con percorso giusto; percorso illeggibile in sessione 0 | rifiutato, rifiutato, accettato, accettato. Trait `SC-01` |
| 4 | xUnit `PipeFramingTests` | fixture d'oro agente → shell e shell → agente | lette e scritte identiche. Trait `SC-01` |
| 5 | xUnit `WebBridgeTests` | dal frontend: `launchItem` da origine giusta; `launchItem` da `https://evil`; `foregroundReport`; messaggio di 70 KB; con pipe giù `getSnapshot` | inoltrato; scartato; scartato; scartato; `result Failed agent-unavailable`. Trait `AG-07` |
| 5 | xUnit | dall'agente: `closeWindows`, `sessionTick` | il primo non arriva al frontend; il secondo sì |
| 6 | xUnit `ForegroundWatcherTests` (API finte) | pid 100, 100, 200, nessuna finestra | `foregroundReport` 100, 200, `null` (nessun duplicato). Trait `AG-04` |
| 7 | xUnit `WindowCloserTests` (API finte) | finestre di pid 10 (visibile), 10 (nascosta), 20, della shell, pid 10 in altra sessione; richiesta [10, shell] | un solo `WM_CLOSE` (pid 10 visibile, stessa sessione), risposta con 1. Trait `AG-10` |
| 9 | Ispezione (qa) | `Grep "app.underdome\|%ProgramFiles%" src/Underdome.Shell/*.cs` | nessuna occorrenza nel codice (solo nei `.json`) |
| — | Manuale (qa, PC di sviluppo, con 041 e agente in `CurrentUser`) | `dotnet run` dell'agente in `Development` con `Agent:Shell:ExecutablePath` sulla shell compilata | la shell parte a schermo intero, mostra `client-ui`, si ricollega se si riavvia l'agente; Alt+F4 non la chiude; F12 non apre nulla in `Production` |

### Collaudo sul PC pilota (con l'utente, dopo 046)

1. WebView2 Runtime presente (`Get-ItemProperty 'HKLM:\SOFTWARE\WOW6432Node\Microsoft\EdgeUpdate\Clients\{F3017226-FE2A-4295-8BDF-00C3A9A7E4C5}'`), versione annotata.
2. Utente cliente: shell a schermo intero; Alt+F4, F5, Ctrl+P, tasto destro, F12, Ctrl+rotellina: nessun effetto (AG-06, SC-12).
3. Avviato un gioco (dopo il 044): la shell non resta sopra il gioco; Gestione attività mostra il processo WebView2 sospeso o con CPU ~0 (FE-04, NF-03).
4. Cartella `%LOCALAPPDATA%\Underdome\WebView2` creata nel profilo del cliente.

## 8. Vincoli e rischi

- **Anticheat (AG-11..13)**: la shell legge solo la finestra in primo piano e l'elenco delle finestre, e manda `WM_CLOSE` come farebbe la X della finestra; niente hook, niente input simulato, niente finestre sopra i giochi.
- **Scorciatoie di Windows** (Win, Ctrl+Shift+Esc, Ctrl+Alt+Canc): non si toccano nel codice; si bloccano in M6 con criteri e registro (AG-13).
- **WebView2 Evergreen**: si aggiorna da Internet tramite Edge Update; con la whitelist DNS (Fase 2, SC-11) i domini di aggiornamento vanno consentiti, altrimenti il runtime invecchia (Q75).
- **Dati del browser nel profilo**: cookie e cache di WebView2 stanno nel profilo del cliente e spariscono con il profilo usa-e-getta (M6); il frontend non usa comunque cookie.
- **NF-03**: il processo del browser di WebView2 pesa decine di MB; la sospensione con il gioco in primo piano è necessaria per stare sotto i 300 MB complessivi (misura in M7).
- Revisione `security-reviewer`: sì (shell, pipe, navigazione).

## 9. Fuori ambito

- Schermate del frontend (M5) e frontend minimo del 043.
- Overlay Select+Start e ritorno della shell in primo piano durante il gioco (Fase 2, FE-08).
- Registrazione della shell come shell di Windows (M6).

## 10. Domande decise

| # | Domanda | Proposta consigliata | Alternative |
| --- | --- | --- | --- |
| Q75 | **Quale WebView2 Runtime sulle postazioni.** | **Evergreen** (quello già installato con Windows 11 e aggiornato da Microsoft): nessun file in più nell'installazione, aggiornamenti di sicurezza automatici. Da annotare: con la whitelist DNS (Fase 2) vanno consentiti i domini di aggiornamento di Edge. | (B) **Versione fissa** distribuita con la shell (~150 MB per postazione): versione sotto controllo e nessun aggiornamento da Internet, ma gli aggiornamenti di sicurezza li dobbiamo distribuire noi (NF-07). |

## 11. Stato

`approvato` (2026-12-15). L'utente ha approvato in blocco tutte le proposte consigliate delle domande aperte Q61–Q77.

`implementato` (2026-12-15, `windows-agent-engineer`). `dotnet build Underdome.sln -c Debug`: 0 avvisi, 0 errori; `dotnet test Underdome.sln`: Shell 126 (nuovi), Domain 731, Agent 243, Agent.IntegrationTests 18, Server 1260, tutti verdi (test della shell ripetuti 4 volte senza instabilità).

Dove sono i criteri di accettazione (percorsi sotto `src/Underdome.Shell/`):
1. AG-06, AG-11, SC-01 – `MainWindow.xaml` (`WindowStyle=None`, `Maximized`, `Topmost=False`, `ShowInTaskbar=False`), nessun manifest (`asInvoker`); `App.xaml.cs` mutex `Local\Underdome.Shell` (seconda istanza → codice 0). Test: `ShellArchitectureTests.ShellSources_NeverSetTopmost`, `ShellProject_ManifestAbsentOrAsInvoker`.
2. AG-08 – `MainWindow.OnClosing` (annullato salvo `AllowClose`, impostato da `App.OnSessionEnding` o da un'uscita voluta), `OnProcessFailed` (`BrowserProcessExited` → codice 1; `RenderProcessExited` → una ricarica, poi codice 1). Verifica manuale.
3. SC-11, SC-12 – `Hosting/NavigationPolicy.cs`, `Hosting/ShellWebViewSettings.cs`, `Hosting/WebViewConfigurator.cs` (Evergreen, estensioni spente, nomi virtuali `Deny`/`DenyCors`, `NavigationStarting`/`FrameNavigationStarting` annullati fuori elenco, `NewWindowRequested` gestito, `DownloadStarting` annullato, permessi negati). Test: `NavigationPolicyTests`, `WebViewSettingsTests`.
4. SC-01 – `Pipes/PipeServerVerifier.cs`, `Pipes/AgentPipeClient.cs` (verifica prima di ogni messaggio, poi `shellHello`), `Pipes/PipeFraming.cs`. Test: `PipeServerVerifierTests`, `PipeFramingTests` (fixture d'oro), `AgentPipeClientTests` (pipe vera, server finto).
5. AG-07, SC-01 – `Bridge/WebBridge.cs`. Test: `WebBridgeTests`.
6. AG-04, FE-04, NF-03 – `Foreground/ForegroundWatcher.cs` (solo cambi, `DispatcherTimer` di `Shell:Foreground:PollMilliseconds`), sospensione in `MainWindow.OnForegroundChanged`/`ResumeWebView` (`Visibility=Collapsed` + `TrySuspendAsync`, `Activated` → `Resume`). Test: `ForegroundWatcherTests`.
7. AG-10, AG-11 – `Foreground/WindowCloser.cs`, `Interop/User32.RequestClose` unico chiamante di `PostMessageW` con `WM_CLOSE`. Test: `WindowCloserTests`, `WebBridgeTests.OnAgentMessage_CloseWindows_…`, `ShellArchitectureTests.PostMessage_IsPrivate_AndCalledOnlyByRequestCloseWithWmClose`.
8. AG-11..13 – `Interop/` (unico namespace con import), elenco chiuso `tests/Underdome.Shell.Tests/NativeApiAllowlist.cs`. Test: `ShellArchitectureTests` (elenco, namespace, API vietate, nessuna chiamata a `Process.MainModule`/`Modules`, nessun `RegisterHotKey`/hook/`SendInput` nei sorgenti, `OpenProcess` privato con solo `PROCESS_QUERY_LIMITED_INFORMATION`).
9. NF-09, NF-10 – `Configuration/ShellOptions.cs`, `ShellOptionsValidator.cs`, `appsettings.json`, `appsettings.Development.json`; testi in `Properties/Resources.resx` (`StatusLoading`, `StatusUnavailable`). Test: `ShellOptionsValidatorTests`, `ShellArchitectureTests.ShellCode_HasNoHardCodedHostsOrInstallPaths`.

Scostamenti dal testo del piano (stesso comportamento atteso):
- **Sessione del server della pipe**: da utente standard `ProcessIdToSessionId` su un servizio SYSTEM fallisce con accesso negato (verificato su questo PC, errore 5 su `services`, `lsass`, `svchost`). Se fallisce, la sessione si legge da `Process.SessionId` (elenco processi del sistema, nessun handle sul processo). Il percorso dell'immagine di un servizio SYSTEM di norma non è leggibile da utente standard: vale "accettato se illeggibile" del par. 5.4.
- **Stretta di mano**: l'agente (041) non manda un `result` per un `shellHello` accettato, ma lo stato; lo manda solo per rifiutarlo. La shell aspetta il primo messaggio (5 s): un `result` con l'id dell'hello = rifiuto (nuovo tentativo 20 volte più lento), altrimenti collegata.
- **Riconnessione**: la shell chiede `getSnapshot` per conto del frontend (risposta inoltrata); non inventa un `connectivityChanged`, perché l'agente manda quello vero appena collegato (e il frontend 043 su quel messaggio chiede già una nuova fotografia).
- **Messaggi con WebView2 sospeso**: mentre è sospeso la shell non chiama `PostWebMessageAsJson` (un `sessionTick` al secondo lo risveglierebbe): i messaggi si tengono da parte (massimo 256, dei `sessionTick` solo l'ultimo) e si consegnano alla ripresa.
- `NamedPipeClientStream` aperto con `TokenImpersonationLevel.Identification`: l'agente non può agire a nome del cliente.
- In `Development` `Shell:AgentExecutablePath` può essere vuoto (verifica del percorso saltata); fuori è obbligatorio.

File toccati: `src/Underdome.Shell/` (`App.xaml`, `App.xaml.cs`, `MainWindow.xaml`, `MainWindow.xaml.cs`, `Underdome.Shell.csproj`, `README.md`, `appsettings.json`, `appsettings.Development.json`, `Properties/Resources.resx`, `Configuration/`, `Hosting/`, `Pipes/`, `Bridge/`, `Foreground/`, `Interop/`), `tests/Underdome.Shell.Tests/` (nuovo), `Directory.Packages.props` (`Microsoft.Extensions.Hosting`, `Microsoft.Extensions.Logging.EventLog`, `Microsoft.Web.WebView2` 1.0.4402.50), `Underdome.sln`.

`testato` (2026-12-18, `qa-engineer`). Verifica indipendente dal piano: criteri 1, 8 `ShellArchitectureTests` (Topmost, manifest, elenco chiuso, namespace, API vietate, moduli, `PostMessageW`/`OpenProcess` privati); 3 `NavigationPolicyTests`, `WebViewSettingsTests`; 4 `PipeServerVerifierTests`, `PipeFramingTests`, `AgentPipeClientTests`; 5 `WebBridgeTests`; 6 `ForegroundWatcherTests` (100, 200, `null`); 7 `WindowCloserTests`; 9 `ShellOptionsValidatorTests`, `ShellCode_HasNoHardCodedHostsOrInstallPaths` e ispezione (nessun `app.underdome`/`%ProgramFiles%` nei `.cs`). Criterio 2 (Alt+F4, crash del browser) e la sospensione del criterio 6: solo manuali.

- Scostamenti dello Stato coerenti (sessione del server della pipe da `Process.SessionId`, messaggi trattenuti a WebView2 sospeso, `TokenImpersonationLevel.Identification`). La prova manuale sul PC di sviluppo (agente in `CurrentUser` + shell) non è stata eseguita da qa: resta nella guida (paragrafo 10). Correzione di qa a `AgentPipeClientTests.UnverifiedServer_NothingSent` (fallito 1 volta su 2 ripetizioni della soluzione con `IOException` "pipe in chiusura"): il client rifiuta il server e chiude subito; se chiudeva prima che il test chiamasse `WaitForConnectionAsync`, `ConnectNamedPipe` falliva con ERROR_NO_DATA. Ora l'attesa parte prima del client; asserzioni invariate (nessun byte letto, server rifiutato, non collegato). Comportamento della shell corretto.
- Suite: `./scripts/ci.ps1` verde (build Release 0 avvisi; xUnit 2 450 passati, 0 falliti, 1 saltato [`PublishedStation_HasOnlyAllowedNativeBinaries_AndNoDrivers`, senza `artifacts/station`]: Domain 740, Agent 303, Agent.IntegrationTests 19, Shell 126, Server 1 262; Vitest 400 [design-system 90, client-ui 65, panel 245]; Pester 202, 0 falliti; PSScriptAnalyzer pulito); `dotnet test Underdome.sln` ripetuto 5 volte di fila: 5 su 5 verdi, ognuna con 2 450 passati, 0 falliti, 1 saltato.
- Da collaudare sul PC pilota: guida `docs/guides/pilot-m4-agent-shell.md` §12 (esiti in `docs/06-collaudo-pilota.md`): voce 5 e i passi 1–4 del piano (WebView2 Runtime, Alt+F4/F5/Ctrl+P/tasto destro/F12/Ctrl+rotellina senza effetto, WebView2 sospeso durante il gioco, cartella `%LOCALAPPDATA%\Underdome\WebView2`).

**Stato finale: `chiuso` (2026-12-29).** M4 chiusa: QA verificato, revisione di sicurezza approvata con riserve (rilievi rimandati a M6 in `docs/02-piano-di-lavoro.md`), prova generale tablet + PC di Max riuscita (`docs/06-collaudo-pilota.md`).
