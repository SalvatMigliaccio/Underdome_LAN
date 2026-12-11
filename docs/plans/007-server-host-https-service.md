# 007 – Host del server: servizio di Windows, solo HTTPS, porta e cartelle

## 1. Obiettivo

Rendere `Underdome.Server` un host pronto per il tablet: gira come servizio di Windows, rifiuta di partire se non ha almeno un endpoint HTTPS o se ha un endpoint HTTP (dentro e fuori Development), prende porta e cartelle solo dalla configurazione, non usa User Secrets e si ferma con un errore chiaro se la porta è occupata.

## 2. Requisiti

- Milestone: **M2**, caselle "Servizio Windows ASP.NET Core…" (parte servizio, **SV-01**) e "Porta configurabile, nessun conflitto con Pancafè" (**SV-05**).
- **SC-13**, **D-24**, Q10 della M1: niente HTTP in chiaro, neanche in sviluppo (richiesta della revisione di sicurezza di fine M1).
- **MN-03** e regola 5 di `CLAUDE.md`: niente User Secrets per credenziali o token, i segreti passano da DPAPI (piano 008).
- **NF-09**, **D-25** (porta 5443 configurabile), **SV-04** (solo LAN: indirizzo di ascolto e firewall).

## 3. Lato

**Server** (`src/Underdome.Server`, `tests/Underdome.Server.Tests`), più la guida di installazione in `docs/guides/`.

## 4. Implementatore

**`server-engineer`**. Nessuna dipendenza; può andare in parallelo con 005 e 006. Prerequisito di 008, 009 e di tutti i piani server successivi.

## 5. Progettazione

### 5.1 Struttura di `Program.cs`

```text
Program.cs                      → if (args[0] == "admin") AdminCli (piano 010); altrimenti host web
Hosting/ServerHostBuilder.cs    → crea e configura WebApplication (estensioni AddUnderdomeHosting / MapUnderdomeHealth)
Hosting/HostRunner.cs           → esegue l'app e traduce gli errori di avvio in codice di uscita
```

- `WebApplicationOptions { Args = args, ContentRootPath = WindowsServiceHelpers.IsWindowsService() ? AppContext.BaseDirectory : null }`: da servizio la cartella di lavoro è `System32`, quindi il content root va fissato alla cartella dell'eseguibile.
- `builder.Configuration.AddJsonFile("appsettings.Local.json", optional: true, reloadOnChange: false)` resta (già presente).
- `builder.Services.AddWindowsService(o => o.ServiceName = <Service:Name>)` con il nome letto dalla configurazione.
- Ogni piano successivo aggiunge una riga `builder.Services.AddUnderdomeXxx(builder.Configuration)` / `app.MapUnderdomeXxx()`; `Program.cs` non contiene logica.

### 5.2 Solo HTTPS: controllo all'avvio

`Hosting/TransportSecurityRules.cs`: `public static IReadOnlyList<string> Validate(IConfiguration configuration)`, pura, restituisce gli errori (vuota = valida). Regole:

| # | Regola | Errore |
| --- | --- | --- |
| R1 | Le chiavi radice `urls`, `http_ports`, `https_ports` (da `ASPNETCORE_URLS`, `DOTNET_URLS`, `ASPNETCORE_HTTP_PORTS`, `--urls`, …) devono essere assenti o vuote: gli endpoint si dichiarano solo in `Kestrel:Endpoints` | "SC-13: endpoint fuori da Kestrel:Endpoints non ammessi (chiave …)" |
| R2 | Ogni `Kestrel:Endpoints:<nome>:Url` deve avere schema `https` (confronto senza distinzione di maiuscole) | "SC-13: endpoint HTTP non ammesso: <nome>" |
| R3 | Deve esistere almeno un `Kestrel:Endpoints:<nome>:Url` | "SC-13: nessun endpoint HTTPS configurato" |

Il messaggio cita il nome dell'endpoint e la chiave, **mai** valori di sezioni `Certificate` (password).

Applicazione:
- `Hosting/TransportSecurityOptions.cs` (classe vuota marcatore) + `TransportSecurityOptionsValidator : IValidateOptions<TransportSecurityOptions>` che riceve `IConfiguration` e chiama `TransportSecurityRules.Validate`; registrazione con `AddOptions<TransportSecurityOptions>().ValidateOnStart()`. La validazione all'avvio scatta in `Host.StartAsync` **prima** dei servizi ospitati, quindi prima che Kestrel apra la porta, ed è attiva anche con `TestServer`.
- `Hosting/BoundAddressesVerifier.cs` (`IHostedLifecycleService`, `StartedAsync`): legge `IServer.Features.Get<IServerAddressesFeature>()`; se un indirizzo non è `https://` registra un `Critical` e chiama `IHostApplicationLifetime.StopApplication()` con codice di uscita ≠ 0. Se la funzionalità manca o è vuota (`TestServer`) non fa nulla. È una seconda linea di difesa.
- Vale in ogni ambiente: nessun `if (IsDevelopment())` intorno a queste regole.

### 5.3 Configurazione

`appsettings.json` (versionato):

```json
{
  "Logging": { … invariato … },
  "Service": { "Name": "UnderdomeServer" },
  "Kestrel": { "Endpoints": { "Https": { "Url": "https://0.0.0.0:5443" } } },
  "Storage": {
    "DataDirectory": "%ProgramData%\\Underdome\\Server",
    "RestrictAcl": true
  }
}
```

`appsettings.Development.json`: `Kestrel:Endpoints:Https:Url = https://localhost:5443` (sovrascrive), `Storage:DataDirectory = %LOCALAPPDATA%\\Underdome\\Server.Dev`, `Storage:RestrictAcl = false`. Valori secondo Q08, Q10, Q11.

`appsettings.Local.json.example`: aggiornato con esempi commentati (`Kestrel:Endpoints:Https:Url`, `Storage:DataDirectory`) e la nota "nessun segreto in questo file".

Nota: con la porta anche in `appsettings.json` decade il criterio 9 del piano 001 ("5443 solo in `appsettings.Development.json`"): la porta resta comunque solo in file di configurazione (NF-09).

### 5.4 Cartelle dei dati

`Hosting/StorageOptions.cs` (`DataDirectory`, `RestrictAcl`) con `ValidateDataAnnotations` + `ValidateOnStart` (`DataDirectory` obbligatorio, percorso assoluto dopo l'espansione delle variabili d'ambiente).

`Hosting/DataPaths.cs` (singleton): `string Root`, `string Resolve(string relativeOrAbsolute)` (i percorsi relativi delle altre sezioni — database, media, certificati, backup locali — si risolvono rispetto a `Root`), `void EnsureCreated()`.

`EnsureCreated` all'avvio (chiamato da `Program.cs` dopo `Build()`, prima di `RunAsync`):
- crea `Root` se manca;
- se `RestrictAcl = true` e la cartella è stata appena creata: ACL esplicita **senza ereditarietà** con controllo completo a `SYSTEM`, `BUILTIN\Administrators` e all'identità del processo (l'account del servizio, Q10); nessun altro;
- se `RestrictAcl = true` e la cartella esiste già: se l'ACL concede lettura a `Users`, `Authenticated Users` o `Everyone`, `Warning` a ogni avvio (non la modifica: potrebbe averla impostata l'amministratore).
- Le chiamate ACL sono Windows-only: classe con `[SupportedOSPlatform("windows")]` e controllo `OperatingSystem.IsWindows()` all'uso (il progetto resta `net10.0`, vedi Q18).

### 5.5 Porta occupata e codice di uscita

`HostRunner.RunAsync(WebApplication app) → Task<int>`:
- intercetta `IOException` con `AddressInUseException` (anche come `InnerException`) durante l'avvio: log `Critical` con `EventId(1001, "PortInUse")` e il solo indirizzo configurato, restituisce **2**;
- `OptionsValidationException` all'avvio: log `Critical` `EventId(1002, "InvalidConfiguration")` con i messaggi di validazione, restituisce **3**;
- altre eccezioni non gestite: `Critical` `EventId(1000, "HostCrashed")`, restituisce **1**;
- uscita normale: 0.
`Program.cs` termina con `return await HostRunner.RunAsync(app)`. Nessun ripiego automatico su un'altra porta (Q09): gli agenti hanno l'indirizzo in configurazione.

### 5.6 Niente User Secrets

- `Underdome.Server.csproj` **non** ha `UserSecretsId` e il pacchetto non genera `UserSecretsIdAttribute`.
- Test (5.8) che lo verifica sull'assembly e sulle sorgenti di configurazione.
- Commento in `Program.cs`: "Req: MN-03 – nessun User Secrets: i segreti stanno cifrati con DPAPI (piano 008)".

### 5.7 Log

- Provider integrati: console (sviluppo) ed Event Log di Windows (da servizio, aggiunto da `AddWindowsService`), sorgente = `Service:Name` (Q13). Nessun pacchetto in più.
- Regola: nessun token, codice, PIN, password o contenuto di `Authorization` nei log. `HttpLogging` **non** si attiva.

### 5.8 Supporto ai test

`tests/Underdome.Server.Tests/Support/UnderdomeServerFactory.cs`: `WebApplicationFactory<Program>` che imposta ambiente (parametro, default `Development`), `Storage:DataDirectory` su una cartella temporanea per istanza (cancellata in `DisposeAsync`), `Storage:RestrictAcl = false`, e accetta impostazioni aggiuntive (`WithSettings(IDictionary<string,string?>)`). I piani successivi la estendono. `HealthEndpointTests` passa a questa fabbrica.

### 5.9 Guida di installazione (passi manuali)

`docs/guides/server-install.md`, scritta dall'implementatore (documentazione), che i piani 008, 014, 015 estendono. Contenuto di questo piano, da eseguire **solo sul tablet, dall'utente** (CLAUDE.md, "Cose che puoi fare solo con l'utente"):

1. Verifica porte di Pancafè con Pancafè avviato: `Get-NetTCPConnection -State Listen | Sort-Object LocalPort | Select-Object LocalAddress,LocalPort,OwningProcess,@{n='Process';e={(Get-Process -Id $_.OwningProcess).ProcessName}}` e `Get-NetUDPEndpoint` (Q07). Annotare l'esito nel piano.
2. Pubblicazione sul PC di sviluppo secondo Q12 (`dotnet publish src/Underdome.Server -c Release -r win-x64 --self-contained true -o <cartella>`), copia in `C:\Program Files\Underdome\Server\`.
3. `appsettings.Local.json` accanto all'eseguibile, solo se serve cambiare porta o cartelle.
4. Sorgente dell'Event Log: `New-EventLog -LogName Application -Source UnderdomeServer` (PowerShell come amministratore; in PowerShell 7 tramite `[System.Diagnostics.EventLog]::CreateEventSource`).
5. Servizio (Q10): `sc.exe create UnderdomeServer binPath= "\"C:\Program Files\Underdome\Server\Underdome.Server.exe\"" obj= "NT SERVICE\UnderdomeServer" start= auto DisplayName= "Underdome LAN – Server"`; `sc.exe description …`; ripristino: `sc.exe failure UnderdomeServer reset= 86400 actions= restart/5000/restart/30000/restart/60000` e `sc.exe failureflag UnderdomeServer 1` (riavvio anche con codice di uscita ≠ 0).
6. Cartella dati: creata dal servizio al primo avvio con l'ACL di 5.4; verifica con `icacls "%ProgramData%\Underdome\Server"`.
7. Firewall (Q08): `New-NetFirewallRule -DisplayName "Underdome Server (HTTPS)" -Direction Inbound -Protocol TCP -LocalPort 5443 -Profile Private -RemoteAddress LocalSubnet -Program "C:\Program Files\Underdome\Server\Underdome.Server.exe" -Action Allow`; la rete della sala deve essere di tipo "Privata".
8. Avvio (`Start-Service UnderdomeServer`) — richiede il certificato del piano 008: i passi 8–10 si eseguono dopo 008.
9. Verifica: `Invoke-WebRequest https://<ip-tablet>:5443/health` da un altro PC della LAN → 200 `ok`; `http://<ip-tablet>:5443` non risponde.
10. Riavvio del tablet **senza** accedere: il servizio è `Running` (SV-01); Pancafè funziona come prima (SV-05).

## 6. Criteri di accettazione

1. Con un endpoint `http://` in `Kestrel:Endpoints` l'host non parte, sia in `Development` sia in `Production`; l'errore cita SC-13 e il nome dell'endpoint. [SC-13, D-24]
2. Senza alcun endpoint in `Kestrel:Endpoints` l'host non parte, in entrambi gli ambienti. [SC-13]
3. Con `urls`, `http_ports` o `https_ports` valorizzati (anche `https://…`) l'host non parte. [SC-13]
4. Con un solo endpoint `https://` l'host parte e `GET /health` risponde 200 `ok`. [SC-13, D-25]
5. Il codice C# non contiene numeri di porta né percorsi: porta, nome del servizio e cartella dati vengono da configurazione. [NF-09, D-25, SV-05]
6. L'assembly del server non ha `UserSecretsIdAttribute` e nessuna sorgente di configurazione punta a `secrets.json`, anche in `Development`. [MN-03]
7. `WindowsServiceLifetimeOptions.ServiceName` è il valore di `Service:Name`. [SV-01]
8. Porta occupata → codice di uscita 2 e log `Critical` con `EventId` 1001; configurazione non valida → codice 3. [SV-05]
9. La cartella dati viene creata se manca; con `RestrictAcl = true` l'ACL è quella di 5.4. [SC-13, regola 5 CLAUDE.md]
10. Nessun log contiene l'intestazione `Authorization` né il contenuto di sezioni `Certificate`. [regola 5 CLAUDE.md]
11. `docs/guides/server-install.md` contiene i passi di 5.9. [SV-01, SV-05]
12. Collaudo sul tablet (con l'utente, dopo 008): servizio in esecuzione dopo un riavvio senza accesso, `/health` raggiungibile dalla LAN solo in HTTPS, Pancafè non disturbato. [SV-01, SV-04, SV-05]

## 7. Casi di test

| Criterio | Tipo | Input | Atteso |
| --- | --- | --- | --- |
| 1–3 | xUnit `TransportSecurityRulesTests` (`[Theory]`) | `IConfiguration` in memoria: solo `https://localhost:5443`; `http://localhost:5000`; `https` + `http`; nessun endpoint; `urls=https://*:5443`; `http_ports=80`; `HTTP://` maiuscolo | errori attesi per riga; valida solo la prima. Trait `SC-13` |
| 1–3 | xUnit `TransportSecurityStartupTests` | `UnderdomeServerFactory` con ambiente `Development` e `Production` × configurazioni non valide; `CreateClient()` | `OptionsValidationException` (o eccezione che la contiene) con "SC-13". Trait `SC-13`, `D-24` |
| 4 | xUnit `HealthEndpointTests` | fabbrica con endpoint HTTPS | 200 `ok`. Trait `D-25` |
| 5 | Ispezione (qa) | `Grep "5443|ProgramData|LOCALAPPDATA"` in `src/**/*.cs` | nessuna occorrenza |
| 6 | xUnit `UserSecretsTests` | `typeof(Program).Assembly.GetCustomAttribute<UserSecretsIdAttribute>()`; sorgenti di `IConfigurationRoot.Providers` della fabbrica in `Development` | `null`; nessun `JsonConfigurationProvider` con percorso che contiene `UserSecrets`/`secrets.json`. Trait `MN-03` |
| 7 | xUnit | fabbrica con `Service:Name = TestName`; `IOptions<WindowsServiceLifetimeOptions>` | `ServiceName == "TestName"`. Trait `SV-01` |
| 8 | xUnit `HostRunnerTests` | `TcpListener` su `127.0.0.1:0`; `WebApplication` di test con Kestrel sulla stessa porta e certificato generato in memoria (`CertificateRequest`); `HostRunner.RunAsync` | restituisce 2, log con `EventId` 1001 (`FakeLogger` di `Microsoft.Extensions.Diagnostics.Testing`, se Q01 lo ammette, altrimenti logger di test scritto a mano). Trait `SV-05` |
| 8 bis | xUnit | `HostRunner` con configurazione non valida | 3. Trait `SC-13` |
| 9 | xUnit `DataPathsTests` | cartella temporanea inesistente, `RestrictAcl = true` | creata; ACL senza ereditarietà, solo le identità di 5.4. Trait `SC-13` |
| 10 | xUnit | richiesta con `Authorization: Bearer segreto-di-prova` a `/health`, logger in memoria | nessun messaggio contiene `segreto-di-prova`. Trait `SC-13` |
| 11 | Ispezione (qa) | guida | passi presenti |
| 12 | Collaudo sul tablet (utente) | passi 1–10 della guida | come in 5.9; esito annotato nel piano |

Casi obbligatori di `billing-rules`: non applicabili.

## 8. Vincoli e rischi

- **SV-05 / D-25**: la porta 5443 è confermata solo dopo il passo 1 della guida (Q07). Fino ad allora vale per lo sviluppo.
- **Servizi**: non installare il servizio sul PC di sviluppo (CLAUDE.md). I test non chiamano `sc.exe` né creano sorgenti dell'Event Log.
- **ACL**: i test di 5.4 lavorano solo su cartelle temporanee dell'utente di test, mai su `%ProgramData%`.
- **Firewall**: la regola limita a rete privata e sottorete locale (SV-04). Se il tablet è anche in Wi-Fi su un'altra rete, la regola non deve aprirla (profilo `Private` solo sulla rete della sala).
- **`TestServer` non apre porte**: le regole di 5.2 valgono sulla configurazione; il controllo sugli indirizzi reali (`BoundAddressesVerifier`) si prova sul tablet e nel test di 008 con Kestrel vero.
- Nessun impatto su anticheat (il server non gira sulle postazioni).

## 9. Fuori ambito

- Certificato di produzione autogenerato e DPAPI (piano 008): senza 008 il servizio sul tablet non ha un certificato e non parte.
- Database e migrazioni (009), hub (010), CLI di amministrazione (010).
- Script di installazione automatico e installer (Q12: Fase 2).
- Impostazioni di alimentazione del tablet (NF-05): passo della checklist di installazione finale, non di questo piano.
- Lo stesso controllo "niente User Secrets" per l'agente: va nel piano dell'agente in M4.

## 10. Stato

`approvato` (2026-12-10). L'utente ha approvato in blocco tutte le proposte delle domande aperte (Q01–Q35), comprese le correzioni alla progettazione Q06 (`AgentRestarted`, D-26), Q28 (`BeginCleanup`, D-27) e Q26 (`Lock`, D-28). Q07: si sviluppa con 5443 configurabile; prima dell'installazione sul tablet l'utente verifica le porte di Pancafè (passo 1 della guida) e, se serve, si cambia solo la configurazione.

**`implementato, in attesa di qa-engineer`** (2026-12-10, `server-engineer`). Codice in `src/Underdome.Server/Hosting/`, test in `tests/Underdome.Server.Tests/Hosting/` e `Support/UnderdomeServerFactory.cs`, guida in `docs/guides/server-install.md`. Pacchetto di test aggiunto: `Microsoft.Extensions.Diagnostics.Testing` 10.11.1 (Q01). Scostamenti dalla progettazione:
- `DataPaths.EnsureCreated` non è chiamato da `Program.cs` ma da `DataDirectoryInitializer` (`IHostedLifecycleService.StartingAsync`): gira dopo la validazione delle opzioni e prima che Kestrel apra la porta, così anche i suoi errori passano da `HostRunner` (codici di uscita) e la cartella non si crea con una configurazione non valida.
- `BoundAddressesVerifier` ferma l'host con codice **3** e log `Critical` `EventId(1003, "InsecureAddressBound")` (5.2 chiedeva solo "≠ 0"); il codice arriva a `HostRunner` tramite il singleton `HostExitState`.
- `HostRunner` restituisce i codici senza rilanciare l'eccezione, quindi `WebApplicationFactory` non la vedrebbe: `UnderdomeServerFactory.CreateHost` trasforma i log `Critical` di `HostRunner` in `HostStartupFailedException`, che i test di avvio controllano (EventId 1002 e messaggio "SC-13") al posto di `OptionsValidationException`.
- Aggiunte: `ServiceOptions` (`Service:Name` obbligatorio, validato all'avvio); `EventLogSettings.SourceName = Service:Name` solo quando il processo è un servizio (da console resta la sorgente predefinita: nessuna sorgente da creare sul PC di sviluppo); un `Url` vuoto in `Kestrel:Endpoints` non conta come endpoint (R3).

**`testato`** (2026-12-10, `qa-engineer`). Esito: **verificato**; prossimo passo `security-reviewer` (rete, SC-13).
- `./scripts/test.ps1` (Release): Domain 654/654, Agent 2/2, Server 61/61 (0 falliti, 0 saltati), Vitest 13 + 3 + 4, Pester 52/52.
- Instabilità di `UnderdomeServerFactory`: 40 esecuzioni dei test del server senza errori (15 sequenziali da 58 test, poi 5 giri da 3 processi in parallelo e 10 sequenziali da 61 test); nessuna cartella lasciata in `%TEMP%\underdome-tests`.
- Criteri 1–10: passati. Criterio 5: nessuna occorrenza di `5443`, `ProgramData`, `LOCALAPPDATA`, `UnderdomeServer` o percorsi assoluti in `src/**/*.cs`. Criterio 11: la guida contiene i passi 1–10 di 5.9.
- Prove dell'eseguibile reale sul PC di sviluppo (da console, cartella dati in `%TEMP%`, nessun servizio, nessuna sorgente dell'Event Log, nessuna regola del firewall): Development e Production → `GET https://…:5443/health` 200 `ok`; `http://localhost:5443` senza risposta; endpoint `http://` (Development e Production), nessun endpoint, `ASPNETCORE_URLS`, `DOTNET_URLS`, `--urls`, `ASPNETCORE_HTTP_PORTS`, `ASPNETCORE_HTTPS_PORTS`, `Service:Name` vuoto, `Storage:DataDirectory` relativo → codice 3, EventId 1002; seconda istanza sulla stessa porta → codice 2, EventId 1001; con configurazione non valida la cartella dei dati non viene creata; in Production con `RestrictAcl = true` `icacls` mostra solo SYSTEM, Administrators e l'utente del processo, `(OI)(CI)(F)`, nessuna voce ereditata.
- Test aggiunti: `tests/Underdome.Server.Tests/Hosting/DataDirectoryStartupTests.cs` (3 casi: cartella non creata con endpoint HTTP in Development e Production; ACL ristretta creata dall'host vero con `RestrictAcl = true`).
- Scostamenti giudicati coerenti con i criteri (vedi rapporto di qa). Nota per 008: in Production, senza certificato configurato, Kestrel usa il certificato di sviluppo se è presente nell'archivio dell'utente; sul tablet non c'è, quindi il servizio non parte finché 008 non configura il certificato in modo esplicito.
- Nota per i piani successivi (009 e seguenti): chi ha bisogno della cartella dei dati all'avvio deve venire dopo `DataDirectoryInitializer` (ordine di registrazione dei servizi ospitati) oppure usare `StartAsync`.

Esito del passo 1 della guida (porte di Pancafè sul tablet): _da annotare_.
Collaudo sul tablet (criterio 12): _da eseguire dopo il piano 008_.

## Domande decise

| # | Domanda | Decisione (proposta approvata) |
| --- | --- | --- |
| Q07 | **Porte di Pancafè sul tablet.** D-25 chiede di confrontare 5443 con le porte di Pancafè prima di M2. Non abbiamo ancora i dati. | Esegui (o fai eseguire a Max) il passo 1 della guida sul tablet con Pancafè avviato e riportaci l'elenco. Se 5443 è libera resta 5443; altrimenti proponiamo la prima libera tra 5444–5449. Lo sviluppo non si ferma: la porta cambia solo in configurazione. |
| Q08 | **Indirizzo di ascolto e firewall.** Su quali interfacce ascolta il server? | `https://0.0.0.0:5443` (tutte le interfacce IPv4, così un cambio di IP non rompe nulla) **più** regola del firewall limitata al profilo Privato e alla sottorete locale, solo per l'eseguibile del server (SV-04). Alternativa: ascolto solo sull'IP LAN del tablet (più stretto, ma si rompe se l'IP cambia). |
| Q09 | **Porta occupata all'avvio.** | Il servizio non parte: log `Critical` nell'Event Log con la porta, codice di uscita 2, e il Gestore servizi lo riprova (5 s, 30 s, 60 s). **Nessun ripiego** su un'altra porta, perché agenti e telefono hanno l'indirizzo fissato. |
| Q10 | **Nome, account e avvio del servizio.** | Nome `UnderdomeServer`, nome visualizzato "Underdome LAN – Server". Account virtuale **`NT SERVICE\UnderdomeServer`** (privilegi minimi; non `LocalSystem`): può usare DPAPI `LocalMachine`, inviare broadcast UDP e scrivere nella propria cartella dati. Avvio **automatico** (non ritardato, gli agenti devono trovarlo subito), ripristino 5 s/30 s/60 s con azzeramento dopo un giorno. Da verificare sul tablet che l'account virtuale possa scrivere sulla chiavetta del backup (Q34). |
| Q11 | **Cartelle sul tablet e in sviluppo.** | Programma in `C:\Program Files\Underdome\Server\` (scrivibile solo dagli amministratori, quindi anche `appsettings.Local.json` è protetto). Dati in `C:\ProgramData\Underdome\Server\` con sottocartelle `db\`, `media\`, `certs\`, `backups\`, ACL solo SYSTEM, Administrators e account del servizio. In sviluppo `%LOCALAPPDATA%\Underdome\Server.Dev\` (fuori dal repository, niente `.gitignore` in più). |
| Q12 | **Installazione e pubblicazione in M2.** Guida manuale o script? Runtime installato o incluso? | M2: **guida manuale** (`docs/guides/server-install.md`) eseguita con te; lo script/installer arriva in Fase 2 insieme a quello delle postazioni (NF-08). Pubblicazione **self-contained win-x64** in una cartella: sul tablet non serve installare il runtime di .NET 10 e l'aggiornamento è "ferma il servizio, sostituisci la cartella, riavvia". Alternativa: framework-dependent (più piccolo, ma richiede ASP.NET Core Runtime 10 sul tablet). |
| Q13 | **Log.** | Solo provider integrati: Event Log di Windows da servizio, console in sviluppo. Nessun file di log né Serilog in M2. Il registro delle azioni (NF-06) è nel database (`AuditEntry`, piano 009), non nei log. |

**Stato: `testato` (2026-12-10).** Verificato da `qa-engineer` (Esito: verificato). Resta la revisione unica di `security-reviewer` a fine M2 (Q02) e il collaudo sul tablet (criterio 12, dopo il piano 008).

**Correzione decisa dall'utente (2026-12-10).** Gli errori di inizializzazione che non sono di configurazione (database del piano 009, certificati del piano 008) non devono più travestirsi da `OptionsValidationException`. `HostRunner` deve rispettare il codice di uscita impostato da chi rileva l'errore (es. tramite `HostExitState`) anche quando l'avvio termina con un'eccezione, con un EventId proprio per ciascun caso invece del 1002 "configurazione non valida". Da fare insieme alla liberazione del pool SQLite quando l'avvio fallisce dopo l'inizializzazione del database (piano 009). Implementatore: `server-engineer`; poi verifica di `qa-engineer`.

**Correzioni applicate (2026-12-10, `server-engineer`), in attesa di `qa-engineer`.**
- `HostRunner`: se all'eccezione di avvio `HostExitState` ha già un codice diverso da 0, restituisce quel codice e registra solo `Error 1004 StartupAborted` (il componente ha già scritto il proprio `Critical`); poi porta occupata (1001/2), configurazione non valida (1002/3), resto (1000/1). Nuova `Hosting/StartupAbortedException` (messaggio sicuro, nessuna eccezione interna) per chi interrompe l'avvio.
- D-31: `DataPaths` riceve `IHostEnvironment`; fuori da Development una cartella dei dati esistente leggibile da gruppi ampi → `Critical 1012 DataDirectoryAclRejected`, `DataDirectoryInitializer` imposta 3 e interrompe l'avvio; in Development resta il `Warning 1011`. Il controllo si fa ora anche con `RestrictAcl=false` (ammesso solo in Development, validazione di `StorageOptions` → 1002/3).
- `UnderdomeServerFactory`: `RestrictAcl=true` fuori da Development; `HostStartupFailedException` raccoglie i `Critical` di ogni categoria e gli `Error`/`Critical` di `HostRunner`. Test: `HostRunnerTests` (codice del componente rispettato, niente 1000/1002), `DataPathsTests` (Development 1011, Production 1012, ACL dei file), `Tls/CertificateAclTests` (1012 con l'host vero).

**Ri-verifica `qa-engineer` sulle correzioni (2026-12-10): esito verificato.** Aggiunti casi in `tests/Underdome.Server.Tests/Tls/QaCorrectionsTests.cs` (`1012` su cartella dati con ACL aperta + `1004` senza `1002`; `Storage:RestrictAcl=false` rifiutato in Production e Staging). **Stato: `testato`** (resta la revisione unica di `security-reviewer` a fine M2 per Q02 e il collaudo sul tablet).

**Revisione finale `security-reviewer` M2 (2026-12-11, Q02): esito approvato.** Nessun rilievo su trasporto HTTPS, ACL (D-31), exit code/EventId (D-30), assenza User Secrets e log.

**Stato finale: `chiuso` (2026-12-11).** Collaudo fisico sul tablet e verifica porte di Pancafè (guida passi 1–10) da eseguire con l'utente.
