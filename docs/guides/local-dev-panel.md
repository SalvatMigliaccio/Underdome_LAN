# Guida: pannello M3 in locale sul PC di sviluppo

Come avviare e provare in locale l'intero pannello M3 (server HTTPS, pannello Vite, operatore Admin di sviluppo e postazioni simulate con `FakeAgent`). Piano `028`; requisiti D-03, NF-09, SC-13, SC-14.

Tutto gira solo nella sessione dell'utente: `scripts/dev.ps1` non tocca utenti, registro, criteri o servizi di Windows. I comandi vanno dati da PowerShell 7, nella radice del repository.

## 1. Prerequisiti (una volta sola)

- .NET 10 SDK (versione in `global.json`), Node.js LTS (versione in `web/.nvmrc`), PowerShell 7. Se manca qualcosa, `dev.ps1` si ferma e dice cosa installare: non installa nulla da solo.
- Certificato HTTPS di sviluppo fidato:
  ```powershell
  dotnet dev-certs https --trust
  ```
- Build iniziale (dipendenze web con `npm ci` e compilazione .NET in Debug, necessaria perché la CLI `admin` e il `FakeAgent` partono con `--no-build`):
  ```powershell
  ./scripts/build.ps1 -Configuration Debug
  ```

## 2. Dove si leggono URL e porte

Nessuna porta è scritta negli script (NF-09). Se cambi una porta, cambiala solo in questi file:

| Cosa | Dove |
| --- | --- |
| URL HTTPS del server | `src/Underdome.Server/appsettings.Development.json` → `Kestrel:Endpoints:Https:Url` |
| Porta del pannello Vite | `web/panel/vite.config.ts` → `server.port` |
| Destinazione del proxy Vite (`/api`, `/hubs`, `/health`) | variabile d'ambiente `UNDERDOME_SERVER_URL`, altrimenti il valore predefinito in `web/panel/vite.config.ts` |

`dev.ps1` stampa alla fine gli URL effettivi (`Server HTTPS: …`, `Pannello dev: …`). Se cambi l'URL del server, imposta `UNDERDOME_SERVER_URL` con lo stesso valore prima di avviare il pannello.

## 3. Avvio con un solo comando (consigliato)

```powershell
./scripts/dev.ps1 -Only PanelTest -FakeAgents 1,2,7
```

Apre una finestra per il server (`dotnet watch`), una per il pannello Vite e una per ogni `FakeAgent`. Attende che il server risponda su `/health`, controlla che esista un operatore Admin, compila il `FakeAgent` una sola volta e poi apre le finestre delle postazioni (con `--no-build`). Apri nel browser l'URL `Pannello dev` stampato alla fine.

Varianti:

| Comando | Effetto |
| --- | --- |
| `./scripts/dev.ps1` (oppure `-Only All`) | server, pannello e frontend postazione `client-ui` |
| `-Only Server` / `-Only Panel` / `-Only Client` | un solo componente |
| `-Only PanelTest` | server + pannello, senza `client-ui`; `-EnsureAdmin` attivo per default |
| `-Only Station [-StationNumber n]` | postazione vera in locale: server (se non già attivo), build di `client-ui`, agente da console e shell (piano 046, guida `pilot-m4-agent-shell.md`, paragrafo 10) |
| `-FakeAgents 1,2,7` | postazioni simulate (numeri 1..99, senza duplicati); usabile anche con `-Only Panel` se il server è già avviato |
| `-EnsureAdmin` / `-EnsureAdmin:$false` | forza o disattiva il controllo del primo Admin |
| `-NoAutoCleanup` | i `FakeAgent` non confermano da soli la pulizia: si prova a mano con `clean-ok` / `clean-fail` |
| `-HealthTimeoutSeconds 90` | attesa massima di `/health` (5..300 s, predefinito 45) |
| `-WhatIf` | mostra cosa farebbe senza avviare processi, senza rete e senza chiedere nulla; con `-FakeAgents` stampa il comando pronto di ogni postazione (con `--code-env UNDERDOME_FAKEAGENT_ENROLLMENT_CODE` se il token non esiste ancora: nessun codice viene generato) |

## 4. Primo Admin di sviluppo

Al primo avvio con `-Only PanelTest` (o con `-EnsureAdmin`), se nel database di sviluppo non c'è un Admin attivo, lo script chiede:
- il nome (invio = `DevAdmin`);
- il PIN, due volte, senza mostrarlo (`Read-Host -AsSecureString`), con lunghezza definita da `Panel:Auth:MinPinLength`/`MaxPinLength` (predefinito 6–8). Lo script legge i due valori da `appsettings.json` con override di `appsettings.Development.json`; override in `appsettings.Local.json` o in variabili d'ambiente non sono letti dallo script, ma il server resta l'autorità e rifiuta un PIN non conforme (lo script mostra l'errore della CLI e si ferma). Una configurazione incoerente (valore mancante, non intero, minore di 1, minimo maggiore del massimo) ferma lo script con un errore chiaro.

Il PIN passa al server solo su stdin (`admin create-operator … --pin-stdin`), mai sulla riga di comando, a video o su file. Scegli un PIN tuo: nessun PIN d'esempio è previsto. Dagli avvii successivi l'Admin esiste già e la domanda non compare.

## 5. Prima registrazione di un FakeAgent e token riusato

- **Primo avvio di una postazione** (file del token assente): lo script genera un codice monouso con `admin enrollment-code --station <n>` e lo passa solo alla finestra del `FakeAgent`, nella variabile d'ambiente `UNDERDOME_FAKEAGENT_ENROLLMENT_CODE` di quel processo (`--code-env`): il codice non compare sulla riga di comando (elenco dei processi) né a video. Il `FakeAgent` toglie la variabile dal proprio ambiente appena l'ha letta; la finestra la rimuove alla chiusura del `FakeAgent`. Generare il codice richiede **PowerShell aperto come Amministratore** (D-29): senza elevazione lo script si ferma con un messaggio chiaro (codice di uscita 5). Il codice vale 10 minuti e una sola volta.
- **Avvii successivi**: il `FakeAgent` riusa il token cifrato con DPAPI CurrentUser e non serve più l'elevazione. Il token non è mai scritto in chiaro.

## 6. Dove stanno i dati di sviluppo

| Cosa | Percorso |
| --- | --- |
| Dati del server (database SQLite, chiavi, certificati) | `%LOCALAPPDATA%\Underdome\Server.Dev` (da `Storage:DataDirectory` in `appsettings.Development.json`) |
| Token DPAPI dei `FakeAgent` | `%LOCALAPPDATA%\Underdome\FakeAgent.Dev\station-<n>.dpapi` |

Nulla di questo va nel repository.

## 7. Comandi nella finestra di un FakeAgent

| Comando | Effetto |
| --- | --- |
| `req` / `cancel` | richiede l'accesso / annulla la richiesta |
| `game [nome]` / `stop` | avvia un gioco del catalogo, solo voci di tipo Gioco assegnate alla postazione (il tempo parte) / lo chiude. Senza giochi nel catalogo non invia nulla |
| `app [nome]` | avvia un launcher o un'app del catalogo: evento `GameStarted` salvato, il tempo non parte (TR-03) |
| `staff [nota]` | chiama lo staff |
| `gap <minuti>` | simula un buco di connessione (es. `gap 10`) |
| `end` | termina la sessione |
| `clean-ok` / `clean-fail [motivo]` | esito della pulizia (con `-NoAutoCleanup`) |
| `status` / `catalog` / `help` / `quit` | stato, catalogo ricevuto, aiuto, uscita |

## 8. Avvio manuale, un terminale per componente

```powershell
# Terminale 1 – server
dotnet watch --project src/Underdome.Server run

# Una volta sola – primo Admin (il PIN viene chiesto senza eco)
dotnet run --project src/Underdome.Server --no-build -- admin create-operator --name <nome> --role Admin

# Terminale 2 – pannello Vite con proxy verso il server
npm --prefix web run dev --workspace @underdome/panel

# Terminale 3 – postazione simulata (PowerShell come Amministratore solo per il codice)
dotnet run --project src/Underdome.Server --no-build -- admin enrollment-code --station 7
$env:UNDERDOME_FAKEAGENT_ENROLLMENT_CODE = Read-Host -Prompt 'Codice di registrazione' -MaskInput
dotnet run --project tools/Underdome.FakeAgent -- --server <URL server> --code-env UNDERDOME_FAKEAGENT_ENROLLMENT_CODE --mac 02-00-00-00-00-07 --trust-dev-certificate --token-file "$env:LOCALAPPDATA\Underdome\FakeAgent.Dev\station-7.dpapi"
Remove-Item Env:UNDERDOME_FAKEAGENT_ENROLLMENT_CODE -ErrorAction SilentlyContinue
```

`<URL server>` è il valore di `Kestrel:Endpoints:Https:Url` (sezione 2). Il codice passa in una variabile d'ambiente e non sulla riga di comando, così non resta nella cronologia di PowerShell né nell'elenco dei processi (piano 033). `--code <CODICE>` esiste ancora ma è sconsigliato. Dal secondo avvio basta la riga `dotnet run --project tools/Underdome.FakeAgent …` senza `--code-env`.

## 9. Prova della build di produzione servita dal server (con CSP)

1. `npm --prefix web run build --workspace @underdome/panel` (crea `web/panel/dist`).
2. Crea `src/Underdome.Server/appsettings.Local.json` (ignorato da git, vedi `appsettings.Local.json.example`) con il percorso assoluto della build:
   ```json
   { "Panel": { "StaticRoot": "<radice del repository>\\web\\panel\\dist" } }
   ```
3. Avvia (o riavvia) il server e apri l'URL del server nel browser: il pannello arriva dal server con le intestazioni di sicurezza (CSP). Nella console del browser non devono comparire violazioni CSP.

## 10. Percorso di prova M3 (circa 5 minuti)

Login con PIN → `req` sul PC 07 (suono + Accetta) → `game` (il tempo parte) → Pausa / Ripresa → Termina → "Da pagare dopo e pulisci" → scheda CASSA (Segna pagato, Esporta CSV) → scheda CATALOGO (+ Aggiungi gioco con immagine) → scheda IMPOSTAZIONI (tariffa, sveglia WoL) → attesa inattività o Blocca.

## 11. Ripulire l'ambiente di sviluppo

1. Chiudi le finestre `Underdome dev - …` (o `Ctrl+C` e poi `exit`).
2. Per ripartire da zero, cancella **insieme** dati del server e token dei `FakeAgent` (i token valgono solo per il database che li ha emessi):
   ```powershell
   Remove-Item -Recurse -Force "$env:LOCALAPPDATA\Underdome\Server.Dev", "$env:LOCALAPPDATA\Underdome\FakeAgent.Dev"
   ```
   Al prossimo avvio servono di nuovo il primo Admin e (da Amministratore) la registrazione delle postazioni.
3. Per una sola postazione: `dotnet run --project src/Underdome.Server --no-build -- admin revoke-token --station <n>` e cancella `station-<n>.dpapi`.
4. Se hai creato `src/Underdome.Server/appsettings.Local.json` solo per la prova CSP, cancellalo.

## 12. Problemi frequenti

| Sintomo | Causa e rimedio |
| --- | --- |
| "Il server non ha risposto su …/health" | certificato non fidato (`dotnet dev-certs https --trust`), server ancora in compilazione (`-HealthTimeoutSeconds 90`) o errore nella finestra `Underdome dev - Server` |
| "web/node_modules non esiste" | esegui `./scripts/build.ps1 -Configuration Debug` |
| Errori di `--no-build` o DLL mancanti nella CLI `admin` | manca la build Debug: `./scripts/build.ps1 -Configuration Debug` |
| "avvia PowerShell come Amministratore (D-29)" | prima registrazione di una postazione: riapri PowerShell come Amministratore solo per quel primo avvio |
| Il `FakeAgent` rifiuta il token | database di sviluppo ricreato o token revocato: cancella `station-<n>.dpapi` e riavvia (nuovo codice) |
| Codice di registrazione scaduto | vale 10 minuti e una volta sola: rilancia `dev.ps1` |
| Vite non parte: porta occupata | `strictPort` è attivo: chiudi l'altro processo o cambia `server.port` in `web/panel/vite.config.ts` |
| Il pannello non raggiunge le API | `UNDERDOME_SERVER_URL` diverso dall'URL in `appsettings.Development.json` |
| "Il database non e' aggiornato" | avvia prima il server, che applica le migrazioni |
