# Underdome.Shell — CLIENT (postazione, utente standard)

**Lato:** client/postazione. Processo WPF + WebView2 a schermo intero che fa da interfaccia del cliente (AG-06; la sostituzione di Esplora risorse come shell di Windows è M6). Piano 042.

Responsabilità:
- ospitare il frontend compilato di `web/client-ui` (`Shell:ClientUiDirectory`) tramite il nome virtuale `https://{Shell:AppHost}/` e le immagini del catalogo tramite `https://{Shell:MediaHost}/` (WebView2 Evergreen, Q75);
- bloccare ogni altra navigazione, nuove finestre, download e permessi; DevTools, menu contestuale, tasti del browser e zoom spenti (SC-11, SC-12);
- collegarsi alla named pipe dell'agente (`Shell:Pipe:Name`), verificare che il server sia l'agente (sessione 0, percorso `Shell:AgentExecutablePath` se leggibile) e presentarsi con `shellHello` (SC-01);
- far passare tra frontend e agente solo i tipi di `ShellMessageRouting` (AG-07);
- segnalare all'agente il processo della finestra in primo piano (`foregroundReport`, Q61) e sospendere WebView2 quando c'è un gioco davanti (FE-04, NF-03);
- su `closeWindows` mandare solo `WM_CLOSE` alle finestre visibili dei processi indicati nella stessa sessione (AG-10, Q73).

Vincoli (AG-11..13): finestra mai `Topmost`, nessun hook, tasto rapido globale, input simulato, accesso alla memoria di altri processi. Import nativi solo in `Interop/`, elenco chiuso in `tests/Underdome.Shell.Tests/NativeApiAllowlist.cs`. Alt+F4 annulla solo l'evento `Closing` della propria finestra; le scorciatoie di Windows si bloccano in M6 con criteri e registro.

Gira con privilegi da utente standard (SC-01, nessun manifest: `asInvoker`): tutto ciò che richiede privilegi passa dall'agente.

Configurazione: `appsettings.json` accanto all'eseguibile (`appsettings.Development.json` con `DOTNET_ENVIRONMENT=Development`: sessione 0 non richiesta, percorso dell'agente facoltativo, DevTools e `Shell:DevServerUrl` = `http://localhost:<porta>` ammessi). Log nel registro eventi, sorgente `Underdome.Shell` (registrata dall'installazione, piano 046). Piano 051: la build **Release** (l'unica nei pacchetti delle postazioni) ignora variabili d'ambiente, riga di comando e `appsettings.Development.json` ed è sempre `Production`; la modalità sviluppo esiste solo nella build Debug usata da `dev.ps1`. Nei percorsi sono ammessi solo i segnaposti `%ProgramFiles%`, `%ProgramData%` e `%LOCALAPPDATA%`, risolti dalle cartelle note del sistema. Hook di avvio .NET disattivati (`StartupHookSupport=false`), variabili `WEBVIEW2_*` tolte prima di creare WebView2, trascinamento di file spento.

Codici di uscita: 0 seconda istanza nella stessa sessione; 1 crash del browser WebView2 o errore non gestito (l'agente la riavvia); 3 configurazione non valida.

Dipende da: `Underdome.Contracts`.
