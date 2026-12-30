# 048 – Server: copertine e loghi da indirizzo internet (`POST /api/media/from-url`) con protezione SSRF

## 1. Obiettivo

Permettere a un `Admin` del pannello di importare una copertina o un logo indicando un indirizzo `https://` invece di caricare un file (D-35). Il server scarica l'immagine con un client HTTP blindato contro SSRF. Poi la fa passare dalle stesse verifiche dei caricamenti (`ImageInspector`, `MediaStorageService`: tipo ricavato dal contenuto, dimensione, nome uguale allo SHA-256) e la distribuisce alle postazioni come le altre immagini (FE-11).

## 2. Requisiti

- **Decisione D-35** (copertine e loghi anche da indirizzo internet, scaricati e verificati dal server).
- **PN-10**: caricare copertine e loghi dalla finestra "Aggiungi gioco".
- **FE-11**: distribuzione dal server; le postazioni non accedono mai a internet.
- **PN-14**: azione registrata con l'operatore; solo `Admin` (D-21 / piano 019).
- **NF-06**: audit di ogni importazione, riuscita o fallita.
- **NF-09**: tutti i limiti e le liste si configurano in `appsettings.json`.
- **SV-04**: il server resta solo in LAN. Apre connessioni verso internet in uscita, ma niente lo rende raggiungibile da fuori.
- **SC-13**: le postazioni non sono raggiungibili tramite il server; vale il blocco della LAN della sala.
- Milestone: estensione della **M3 – Pannello MVP**, casella 4 (catalogo e caricamento immagini, PN-10). La casella è già spuntata: la sessione principale decide se aggiungere una sotto-voce "D-35 immagini da indirizzo (piani 048, 049)" in `docs/02-piano-di-lavoro.md`.

## 3. Lato

**Server** (`src/Underdome.Server`, `tests/Underdome.Server.Tests`). Nessuna modifica a `Underdome.Contracts`, agente, shell o postazioni: le immagini importate diventano normali `MediaFile` e arrivano agli agenti con `GET /agent/media/{sha256}` (piani 019 e 039), senza cambiamenti.

## 4. Implementatore

**`server-engineer`**. Dipende dai piani 019 (chiuso) e 016 (auth e CSRF, chiuso). Va fatto **prima** del piano **049** (pannello, `frontend-engineer`).

**Serve la revisione dedicata di `security-reviewer`**: è il primo punto in cui il server apre connessioni in uscita verso indirizzi scelti dall'utente (rete, SSRF, gestione di contenuti non fidati).

## 5. Progettazione

Tutti i nuovi file stanno in `src/Underdome.Server/Catalog/Remote/`, namespace `Underdome.Server.Catalog.Remote`.

### 5.1 Configurazione `Catalog:RemoteFetch` (`RemoteFetchOptions.cs`, `RemoteFetchOptionsValidator.cs`)

Valori in `appsettings.json` (nessun valore predefinito nel codice, come `CatalogOptions`):

```json
"Catalog": {
  "MediaDirectory": "media",
  "MaxMediaBytes": 5242880,
  "MaxImageDimensionPx": 4096,
  "RemoteFetch": {
    "Enabled": true,
    "AllowedPorts": [ 443 ],
    "MaxRedirects": 3,
    "ConnectTimeoutSeconds": 5,
    "TotalTimeoutSeconds": 20,
    "MaxUrlLength": 2048,
    "MaxResponseHeadersKb": 64,
    "UserAgent": "Mozilla/5.0 (Windows NT 10.0; Win64; x64)",
    "AllowIpv6": false,
    "BlockedNetworks": [],
    "BlockedHostSuffixes": [ "localhost", "local", "lan", "home", "internal", "intranet", "corp", "localdomain", "home.arpa" ],
    "AllowedHostSuffixes": [],
    "MaxConcurrentFetches": 2,
    "RateLimit": { "PermitLimit": 10, "WindowSeconds": 60 }
  }
}
```

I valori sono la proposta di Q82 e vanno confermati dall'utente.

- La dimensione massima letta è **`Catalog:MaxMediaBytes`**, la stessa dei caricamenti: nessun limite separato.
- **`AllowedHostSuffixes`** vuota significa qualunque sito pubblico; se è valorizzata, si accettano solo quei domini e i loro sottodomini (Q81). Vale anche per ogni redirect.
- **`BlockedNetworks`** contiene CIDR **aggiuntivi** da bloccare, per esempio la LAN della sala se non fosse in un intervallo privato. Gli intervalli bloccati di §5.3 sono costanti di sicurezza nel codice, **non** disattivabili da configurazione. Non esiste un'opzione "consenti reti private" né "consenti loopback", nemmeno per i test.

Il validatore gira all'avvio, con lo stesso schema di `CatalogOptionsValidator`: in caso di errore EventId 1002 e codice di uscita 3. Controlla:

- `AllowedPorts` non vuota, ogni porta tra 1 e 65535;
- `MaxRedirects` tra 0 e 10;
- `ConnectTimeoutSeconds` tra 1 e 30;
- `TotalTimeoutSeconds` tra `ConnectTimeoutSeconds` e 120;
- `MaxUrlLength` tra 64 e 8192;
- `MaxResponseHeadersKb` tra 8 e 256;
- `UserAgent` non vuoto, ASCII stampabile, al massimo 200 caratteri, senza `\r` e `\n`;
- ogni voce di `BlockedNetworks` interpretabile con `System.Net.IPNetwork.TryParse`;
- i suffissi sono hostname validi in minuscolo senza punto iniziale;
- `MaxConcurrentFetches` tra 1 e 10;
- `RateLimit.PermitLimit` ≥ 1 e `RateLimit.WindowSeconds` ≥ 1.

### 5.2 Validazione dell'indirizzo (`RemoteUrlValidator.cs`, codice puro)

`static RemoteUrlCheck Validate(string? raw, Uri? baseUri, RemoteFetchOptions options)` serve sia per l'indirizzo iniziale sia per ogni `Location` di redirect. Nel secondo caso `baseUri` è l'indirizzo corrente e gli indirizzi relativi si risolvono rispetto a quello.

Regole, nell'ordine:

1. Indirizzo non vuoto dopo `Trim`, lunghezza ≤ `MaxUrlLength` e nessun carattere di controllo. Altrimenti `invalid-url`.
2. `Uri.TryCreate(..., UriKind.Absolute)` deve riuscire. Altrimenti `invalid-url`.
3. Lo schema deve essere esattamente `https`. Per un redirect, anche `https` → `http` è vietato. Altrimenti `https-required`.
4. `UserInfo` deve essere vuoto: niente `user:pass@`. Altrimenti `credentials-in-url`.
5. La porta (`Uri.Port`) deve essere in `AllowedPorts`. Altrimenti `port-not-allowed`.
6. L'host si normalizza con `Uri.IdnHost` in minuscolo, senza punto finale. È vietato se:
   - vale `localhost`;
   - termina con un suffisso di `BlockedHostSuffixes`, cioè `host == s` oppure `host.EndsWith("." + s)`;
   - è un nome senza punti (nome NetBIOS o di rete locale);
   - `AllowedHostSuffixes` non è vuota e l'host non vi corrisponde.

   In questi casi `host-not-allowed`.
7. Un host che è un IP letterale, anche in forma non canonica normalizzata da `Uri`, si controlla subito con `EgressAddressPolicy` (§5.3). Se è vietato: `address-not-allowed`.
8. Il frammento (`#…`) si toglie. La query resta nella richiesta, ma **non** compare mai in log né in audit (§5.7).

### 5.3 Politica degli indirizzi di destinazione (`EgressAddressPolicy.cs`, codice puro)

`bool IsAllowed(IPAddress address)` usa tre fonti: gli intervalli costanti, `BlockedNetworks` della configurazione e le reti locali del server (`ILocalNetworkAddresses`, §5.4).

**Intervalli IPv4 sempre bloccati (costanti):**

| Intervallo | Uso |
| --- | --- |
| `0.0.0.0/8` | rete "questa" |
| `10.0.0.0/8`, `172.16.0.0/12`, `192.168.0.0/16` | reti private, quindi anche la LAN della sala |
| `100.64.0.0/10` | NAT del provider (CGNAT) |
| `127.0.0.0/8` | loopback |
| `169.254.0.0/16` | link-local |
| `192.0.0.0/24` | assegnazioni IETF |
| `192.0.2.0/24`, `198.51.100.0/24`, `203.0.113.0/24` | documentazione |
| `192.88.99.0/24` | relay 6to4 |
| `198.18.0.0/15` | benchmark |
| `224.0.0.0/4` | multicast |
| `240.0.0.0/4` | riservati |
| `255.255.255.255/32` | broadcast |

**IPv6**, solo se `AllowIpv6 = true`. Con il valore predefinito `false` si usano esclusivamente indirizzi IPv4 (Q82). Sono bloccati:

- `::/128` e `::1/128`;
- `::ffff:0:0/96`, gli IPv4 mappati: si convertono in IPv4 e si ricontrollano;
- `64:ff9b::/96` e `64:ff9b:1::/48` (NAT64);
- `100::/64`;
- `2001::/32` (Teredo);
- `2001:db8::/32`;
- `2002::/16` (6to4);
- `fc00::/7` (ULA);
- `fe80::/10` (link-local);
- `fec0::/10`;
- `ff00::/8` (multicast).

Con `AllowIpv6 = true` sono bloccati anche i prefissi IPv6 globali delle schede del server: altrimenti, se il router assegna IPv6 pubblici, si raggiungerebbero le postazioni.

**Sempre bloccati, in aggiunta:**

- ogni rete di `BlockedNetworks`;
- ogni sottorete attiva delle schede di rete del server, IPv4 e IPv6, da `ILocalNetworkAddresses`;
- gli indirizzi del server stesso.

### 5.4 Risoluzione DNS e connessione vincolata (`IDnsResolver.cs`, `SystemDnsResolver.cs`, `ILocalNetworkAddresses.cs`, `SystemLocalNetworkAddresses.cs`, `GuardedConnectCallback.cs`)

- **`IDnsResolver`**: `Task<IPAddress[]> ResolveAsync(string host, bool allowIpv6, CancellationToken ct)`. L'implementazione di sistema usa `Dns.GetHostAddressesAsync(host, AddressFamily.InterNetwork, ct)` se `allowIpv6` è falso, altrimenti `AddressFamily.Unspecified`. Nei test si sostituisce con un finto.
- **`ILocalNetworkAddresses`**: `IReadOnlyList<IPNetwork> GetLocalNetworks()` e `bool IsNetworkAvailable()`, che avvolge `NetworkInterface.GetIsNetworkAvailable()` così i test possono simularlo. `GetLocalNetworks()` Legge `NetworkInterface.GetAllNetworkInterfaces()` (schede `Up`, unicast con `PrefixLength`, v4 e v6) e restituisce sia le reti sia gli host `/32` e `/128` del server. Si ricalcola a ogni importazione: è economico e segue i cambi di rete. Non si riusa `Wake.INetworkInterfaceProvider` perché gestisce solo IPv4; quel file non si tocca.
- **`GuardedConnectCallback`**: è la logica del `SocketsHttpHandler.ConnectCallback`, il cuore della protezione dal DNS rebinding. Per ogni nuova connessione:
  1. se l'host è un IP letterale lo usa direttamente, altrimenti chiama `IDnsResolver.ResolveAsync`;
  2. se la risoluzione restituisce **anche un solo** indirizzo vietato da `EgressAddressPolicy`, rifiuta tutta la connessione (`RemoteFetchException(address-not-allowed)`), senza filtrare: una risposta mista è un segnale di attacco;
  3. si connette all'indirizzo **già validato**, con `Socket.ConnectAsync(IPEndPoint)` e timeout `ConnectTimeoutSeconds`; se fallisce, prova gli altri indirizzi validati. L'IP di destinazione non viene mai risolto una seconda volta;
  4. restituisce un `NetworkStream`. Il TLS lo fa poi `SocketsHttpHandler` con SNI e validazione del certificato sull'hostname originale.

  Il connettore socket sta dietro un'interfaccia interna (`ISocketConnector`), così i test verificano che con un indirizzo vietato **non** si tenti alcuna connessione.

### 5.5 Client HTTP dedicato (`CatalogServiceCollectionExtensions.cs`)

Si registra un `HttpClient` nominato `"RemoteMedia"` con `IHttpClientFactory` e `ConfigurePrimaryHttpMessageHandler`, che restituisce un `SocketsHttpHandler` configurato così:

- `ConnectCallback` = `GuardedConnectCallback`;
- `UseProxy = false`: un proxy di sistema scavalcherebbe il controllo degli IP (Q82);
- `AllowAutoRedirect = false`: i redirect si seguono a mano (§5.6);
- `UseCookies = false`, `Credentials = null`, `PreAuthenticate = false`, `DefaultProxyCredentials = null`, nessun certificato client;
- `AutomaticDecompression = DecompressionMethods.None`, contro le bombe di decompressione;
- `MaxResponseHeadersLength = MaxResponseHeadersKb`, `MaxConnectionsPerServer = 2`, `PooledConnectionLifetime = 1 min`, `ConnectTimeout = ConnectTimeoutSeconds`;
- `SslOptions` predefinite: validazione del certificato **attiva**, nessuna `RemoteCertificateValidationCallback` permissiva, TLS scelto dal sistema operativo.

Sul client: `Timeout = Timeout.InfiniteTimeSpan` (il timeout totale lo governa §5.6) e `DefaultRequestHeaders` vuoti.

Ogni richiesta è `GET` con soli tre header:

- `User-Agent: <UserAgent>`, generico, senza riferimenti a Underdome o alla sala;
- `Accept: image/webp,image/png,image/jpeg;q=0.9`, senza `image/avif` né `*/*`, così i CDN che negoziano il formato rispondono con un formato supportato;
- `Accept-Encoding: identity`.

Mai `Referer`, `Cookie`, `Authorization` o header del pannello.

### 5.6 Importatore (`RemoteMediaImporter.cs`, `IRemoteMediaImporter`, scoped)

`Task<RemoteImportResult> ImportAsync(string url, Guid operatorId, CancellationToken requestAborted)`:

1. Se `Enabled = false`, esito `remote-fetch-disabled`.
2. Prende un posto dal semaforo singleton `MaxConcurrentFetches` senza attendere. Se è pieno, esito `busy`.
3. Se `ILocalNetworkAddresses.IsNetworkAvailable()` è falso, esito `no-internet`.
4. Valida l'indirizzo (§5.2).
5. Crea un `CancellationTokenSource` collegato a `requestAborted` con `CancelAfter(TotalTimeoutSeconds)`, che copre DNS, connessione, redirect e lettura del corpo.
6. Ciclo dei redirect, al massimo `MaxRedirects` salti:
   - invia con `HttpCompletionOption.ResponseHeadersRead`;
   - se lo stato è 301, 302, 303, 307 o 308: legge `Location`. Se manca, esito `http-error`. Altrimenti ri-valida con `RemoteUrlValidator` rispetto all'indirizzo corrente, chiude la risposta e incrementa il contatore; oltre `MaxRedirects`, esito `too-many-redirects`. La connessione verso il nuovo host ripassa da `GuardedConnectCallback`, quindi DNS e IP si ricontrollano a ogni salto;
   - accetta solo lo stato **200**; ogni altro stato dà `http-error`, con il codice HTTP nel messaggio.
7. Controlli sugli header, prima di leggere il corpo:
   - `Content-Length` > `MaxMediaBytes`: esito `too-large`;
   - `Content-Type`, se presente, che inizia con `text/` oppure vale `application/json`, `application/xml` o `application/xhtml+xml`: esito `not-an-image`. È il caso tipico dell'indirizzo di una pagina incollato al posto di quello dell'immagine;
   - `Content-Type` tra `image/svg+xml`, `image/gif`, `image/avif`, `image/bmp`, `image/x-icon`, `image/vnd.microsoft.icon`, `image/heic`, `image/heif` o `image/tiff`: esito `unsupported-format`, senza leggere il corpo (Q80);
   - ogni altro `Content-Type`, compresi `application/octet-stream` e l'header assente, va avanti: decide `ImageInspector`.
8. Passa il flusso della risposta a `IMediaStorageService.SaveAsync`, con `declaredLength = Content-Length` e la nuova origine `MediaSource.Remote(provenance)` (§5.7). `SaveAsync` legge al massimo `MaxMediaBytes + 1` byte in streaming (logica esistente) e poi applica `ImageInspector`: tipo dal contenuto, dimensioni, SHA-256 e deduplica. L'esito `Invalid` diventa `unsupported-format`, `PayloadTooLarge` diventa `too-large`.
9. Converte le eccezioni in codici:

   | Eccezione | Codice |
   | --- | --- |
   | `RemoteFetchException` | il suo codice |
   | `OperationCanceledException` per il timeout, non per `requestAborted` | `timeout` |
   | `HttpRequestException` con `SocketException` `HostNotFound` / `NoData` | `dns-failed` |
   | `SocketException` `TryAgain`, `NetworkUnreachable`, `NetworkDown`, `HostUnreachable` | `no-internet` |
   | `AuthenticationException`, cioè TLS o certificato non valido | `tls-failed` |
   | `ConnectionRefused`, `ConnectionReset`, `TimedOut` e altri errori di connessione | `connection-failed` |

   Una richiesta annullata dal client non produce audit di fallimento.
10. Scrive l'audit (§5.7) e rilascia il semaforo.

### 5.7 `MediaStorageService`, audit e log

- **Nuovo record `MediaSource`** in `Catalog/MediaSource.cs`: `MediaSource.Upload` (singleton) e `MediaSource.Remote(RemoteMediaProvenance p)`. `RemoteMediaProvenance` contiene:
  - `string SourceHost`;
  - `string SourcePath`: solo il percorso, senza query né frammento, troncato a 256 caratteri;
  - `string FinalHost`;
  - `int RedirectCount`;
  - `string RemoteAddress`: l'IP connesso, raccolto dal `GuardedConnectCallback` tramite `HttpRequestMessage.Options`.
- **Nuovo overload** `SaveAsync(Stream, long?, Guid operatorId, MediaSource source, CancellationToken)`. Quello esistente delega con `MediaSource.Upload` e mantiene **identico** il comportamento attuale, compreso l'audit `MediaUploaded`.
  - Con `MediaSource.Remote` e un file nuovo, l'audit si scrive nella stessa transazione del `MediaFile`, con azione **`MediaFetchedFromUrl`** e dettagli `{ sha256, contentType, sizeBytes, width, height, sourceHost, sourcePath, finalHost, redirectCount, remoteAddress, deduplicated: false }`.
  - Togliere da `SaveAsync` la dimensione iniziale del buffer fissata a 5 MB (`5 * 1024 * 1024`) e usare `MaxMediaBytes` (NF-09).
- **Deduplica remota**: se `SaveAsync` restituisce `WasDeduplicated = true`, `RemoteMediaImporter` scrive `MediaFetchedFromUrl` con `deduplicated: true` e il `MediaFile.Id` esistente.
- **Fallimento**: `RemoteMediaImporter` scrive `MediaFetchFailed`, con `Actor.Operator`, `TargetType = "RemoteMedia"`, `TargetId = sourceHost`, oppure `"(invalid)"` se l'indirizzo non si interpreta. Dettagli: `{ code, sourceHost, sourcePath, finalHost?, redirectCount, httpStatus? }`. Mai il corpo della risposta, mai la query.
- **`AuditActions`**: aggiungere `MediaFetchedFromUrl` e `MediaFetchFailed`.
- **`CatalogLog`**, nuovi EventId:

  | EventId | Nome | Livello | Contenuto |
  | --- | --- | --- | --- |
  | 1505 | `RemoteMediaFetched` | Information | host, sha256, byte, salti |
  | 1506 | `RemoteMediaRejected` | Warning | host, codice |
  | 1507 | `RemoteMediaBlockedAddress` | Warning | host, IP vietato, salto |
  | 1508 | `RemoteMediaUpstreamError` | Warning | host, codice, stato HTTP |
  | 1509 | `RemoteFetchBusy` | Information | |

  Nei log mai percorso, query o indirizzo completo, ma solo l'host (segreti: gli indirizzi firmati dei CDN hanno token nella query).

### 5.8 Endpoint `POST /api/media/from-url` (`CatalogEndpoints.cs`)

- Si mappa nel gruppo `/media` esistente: `media.MapPost("/from-url", ImportFromUrlAsync).RequireAuthorization(PanelAuthentication.AdminPolicy)`. Il filtro CSRF del gruppo `/api` si applica in automatico (piano 016).
- Il corpo JSON è `{ "url": "https://…" }`, letto con `ReadJsonAsync` (limite 64 KB). Se `url` manca: `400 invalid-url`.
- Rate limit per operatore: si aggiunge la policy `CatalogEndpoints.RemoteFetchRateLimitPolicy` al `GlobalLimiter` concatenato già presente in `AgentsServiceCollectionExtensions`, con lo stesso schema di `Enroll` e `Login`. È una finestra fissa con partizione `OperatorId`, da `Catalog:RemoteFetch:RateLimit`. Se scatta: `429` con `code = "rate-limited"` e `Retry-After`.
- Se l'importazione riesce: **`201 Created`**, `Location: /api/media/<sha256>`, con un corpo **identico** a quello di `POST /api/media` (`{ id, sha256, contentType, width, height, url }`), così il pannello riusa `MediaUploadResponse`.
- Se fallisce, il corpo è `{ "error": "<messaggio in italiano>", "code": "<codice>" }`. Codici, stati e messaggi stanno in un'unica tabella in `RemoteFetchErrors.cs`:

| Codice | HTTP | Messaggio (`error`) |
| --- | --- | --- |
| `invalid-url` | 400 | L'indirizzo non è valido. Incolla l'indirizzo completo dell'immagine, che inizia con https://. |
| `https-required` | 400 | Sono ammessi solo indirizzi sicuri (https://), anche dopo un reindirizzamento. |
| `credentials-in-url` | 400 | L'indirizzo non può contenere nome utente o password. |
| `port-not-allowed` | 400 | L'indirizzo usa una porta non ammessa. |
| `host-not-allowed` | 400 | Questo sito non è ammesso per scaricare immagini. |
| `address-not-allowed` | 400 | L'indirizzo porta a un computer della rete locale o a un indirizzo riservato: non è ammesso. |
| `remote-fetch-disabled` | 403 | Lo scaricamento di immagini da internet è disattivato nella configurazione del server. Carica l'immagine da file. |
| `too-large` | 413 | L'immagine supera la dimensione massima consentita di {MaxMediaBytes in MB} MB. |
| `not-an-image` | 422 | L'indirizzo porta a una pagina web, non a un'immagine. Apri l'immagine, tieni premuto (o tasto destro) e scegli "Copia indirizzo immagine". |
| `unsupported-format` | 422 | Il file scaricato non è un'immagine PNG, JPEG o WebP valida. Scegli un'altra immagine o salvala e convertila. |
| `rate-limited` | 429 | Troppi scaricamenti in poco tempo. Riprova tra qualche secondo. |
| `busy` | 429 | È già in corso un altro scaricamento. Riprova tra qualche secondo. |
| `http-error` | 502 | Il sito ha risposto con un errore ({status}). Controlla l'indirizzo o scegli un'altra immagine. |
| `too-many-redirects` | 502 | Il sito ha fatto troppi reindirizzamenti. Prova con l'indirizzo diretto dell'immagine. |
| `dns-failed` | 502 | Il nome del sito non è stato trovato. Controlla l'indirizzo; se è corretto, il tablet potrebbe non essere collegato a internet. |
| `tls-failed` | 502 | La connessione sicura con il sito non è riuscita (certificato non valido). |
| `connection-failed` | 502 | Non è stato possibile collegarsi al sito. Riprova più tardi. |
| `no-internet` | 503 | Il tablet non riesce a collegarsi a internet. Controlla la connessione oppure carica l'immagine da file. |
| `timeout` | 504 | Il sito non ha risposto in tempo. Riprova o carica l'immagine da file. |

I messaggi non riportano mai l'IP risolto né dettagli interni. Il codice `address-not-allowed` non distingue un IP vietato raggiunto direttamente da uno raggiunto dopo un redirect: non diventa un oracolo per sondare la rete.

### 5.9 File da creare e modificare

- **Creare** in `src/Underdome.Server/Catalog/Remote/`:
  - `RemoteFetchOptions.cs`, `RemoteFetchOptionsValidator.cs`;
  - `RemoteUrlValidator.cs`, `EgressAddressPolicy.cs`;
  - `IDnsResolver.cs`, `SystemDnsResolver.cs`, `ILocalNetworkAddresses.cs`, `SystemLocalNetworkAddresses.cs`;
  - `ISocketConnector.cs`, `GuardedConnectCallback.cs`;
  - `RemoteFetchException.cs`, `RemoteFetchErrors.cs` (enum dei codici, stato HTTP e messaggio);
  - `IRemoteMediaImporter.cs`, `RemoteMediaImporter.cs`.
- **Creare** `src/Underdome.Server/Catalog/MediaSource.cs`.
- **Modificare**:
  - `Catalog/MediaStorageService.cs`: overload `MediaSource` e buffer;
  - `Catalog/CatalogEndpoints.cs`: endpoint;
  - `Catalog/CatalogServiceCollectionExtensions.cs`: opzioni, validatore, `HttpClient` nominato, servizi, semaforo singleton;
  - `Catalog/CatalogLog.cs`;
  - `Persistence/AuditActions.cs`;
  - `Agents/AgentsServiceCollectionExtensions.cs`: partizione del rate limit;
  - `appsettings.json`;
  - `src/Underdome.Server/README.md`: sezione `Catalog:RemoteFetch`.
- **Nessuna migrazione EF Core**: la provenienza sta nell'audit, non in `MediaFile`.
- Dopo la chiusura, la sessione principale aggiorna `docs/04-progettazione-tecnica.md`:
  - §6, riga "Catalogo": aggiungere `POST /api/media/from-url`;
  - una nota "unica connessione in uscita del server: importazione immagini, D-35".

## 6. Criteri di accettazione

1. `POST /api/media/from-url` con un indirizzo `https` valido che restituisce un PNG, JPEG o WebP valido risponde `201`, con lo stesso corpo di `POST /api/media`. Il file è salvato come `<sha256>.<ext>` in `Catalog:MediaDirectory`, deduplicato per SHA-256, e si può usare come `CoverMediaId`/`LogoMediaId`; arriva agli agenti con `GET /agent/media/{sha256}`, senza modifiche. [D-35, PN-10, FE-11]
2. Solo `Admin` con token CSRF: `Operator` riceve `403`, una richiesta senza CSRF viene rifiutata, una senza sessione riceve `401`. [PN-14, SC-14]
3. Indirizzi non `https`, con credenziali, con porta non ammessa, con host `localhost`, nomi senza punti o suffissi bloccati, oppure oltre `MaxUrlLength`, vengono rifiutati **senza alcuna risoluzione DNS né connessione**, con il codice di §5.8. [D-35, SC-13]
4. Ogni destinazione che risolve, o è letterale, in un intervallo bloccato (§5.3), in `BlockedNetworks`, nelle sottoreti locali del server o in un IP del server viene rifiutata con `address-not-allowed` **prima** di aprire il socket. Una risposta DNS con anche un solo IP vietato rifiuta tutta la connessione. [D-35, SC-13, SV-04]
5. I redirect: si seguono al massimo `MaxRedirects` salti. Ogni salto ri-applica §5.2 e §5.4: uno verso `http`, verso un IP privato o verso un host bloccato viene rifiutato; oltre il limite si ottiene `too-many-redirects`. [D-35, SC-13]
6. Le richieste in uscita non contengono `Cookie`, `Authorization`, `Referer` né header del pannello. Il proxy di sistema non si usa, la decompressione è disattivata, `User-Agent` e `Accept` sono quelli configurati, il certificato TLS si valida sempre. [D-35, SC-13]
7. Limiti: il corpo si legge in streaming fino a `MaxMediaBytes + 1` byte, con `413 too-large` sia da `Content-Length` sia da corpo senza lunghezza dichiarata. Il timeout totale `TotalTimeoutSeconds` copre anche un server che invia byte lentamente e restituisce `504 timeout`. Oltre `MaxConcurrentFetches` si ottiene `429 busy`, oltre il rate limit dell'operatore `429 rate-limited`. [D-35, NF-09]
8. I contenuti non validi vengono rifiutati con lo stesso esito dei caricamenti: HTML, JSON, SVG, GIF e AVIF, oppure un eseguibile servito come `image/png`, danno `422` con codice `not-an-image` o `unsupported-format`, e nessun file viene scritto in `media/`. [D-35, FE-11, PN-10]
9. Se il tablet non ha internet, l'errore è chiaro in italiano: `no-internet` (503) o `dns-failed` (502), entrambi con l'invito a caricare da file; `remote-fetch-disabled` (403) quando `Enabled = false`. [D-35, NF-10]
10. Audit: ogni importazione riuscita scrive `MediaFetchedFromUrl`, anche se deduplicata. Ogni fallimento dopo la validazione dell'autorizzazione scrive `MediaFetchFailed` con il codice. Ogni voce ha l'operatore. Né audit né log contengono query, frammento, corpo della risposta o indirizzo completo. Il caricamento da file continua a scrivere `MediaUploaded`, come oggi. [NF-06, PN-14]
11. Configurazione: tutti i parametri vengono da `Catalog:RemoteFetch`. Valori fuori intervallo bloccano l'avvio con EventId 1002 e codice 3. Gli intervalli di §5.3 non sono disattivabili. [NF-09]
12. Nessuna regressione: tutti i test esistenti di catalogo e media (piano 019) restano verdi; la build è senza warning. [PN-10]

## 7. Casi di test

Tutti xUnit in `tests/Underdome.Server.Tests/Catalog/Remote/`, con `[Trait("Req", …)]`. Il percorso di successo si prova con un `HttpMessageHandler` finto. Il blocco reale si prova anche con il `SocketsHttpHandler` vero contro un Kestrel di test su `127.0.0.1`, che **deve** essere rifiutato. Nessun test chiama internet.

| Criterio | Classe | Input | Atteso |
| --- | --- | --- | --- |
| 1 | `RemoteMediaImporterTests` | Il gestore finto restituisce un PNG 1280×720 valido con `Content-Type: image/png` | `201`; il corpo ha `sha256`, `width = 1280`, `height = 720`; il file è su disco; la seconda importazione dello stesso PNG restituisce lo stesso `id` e nessun secondo file. Trait `D-35`, `PN-10` |
| 1 | `RemoteMediaEndToEndTests` (WebApplicationFactory) | Importazione riuscita (gestore finto), poi `POST /api/catalog` con `coverMediaId`, poi `GET /agent/media/{sha}` con il token della postazione assegnata | `200` con l'immagine. Trait `FE-11` |
| 2 | `RemoteMediaAuthTests` | `Operator`; `Admin` senza CSRF; nessun cookie | `403`; rifiuto CSRF; `401`. Trait `PN-14`, `SC-14` |
| 3 | `RemoteUrlValidatorTests` (teoria) | `http://a.com/x.png`, `ftp://…`, `https://user:pw@a.com/x.png`, `https://a.com:8443/x.png`, `https://localhost/x.png`, `https://nas/x.png`, `https://pc01.lan/x.png`, `https://router.home.arpa/x`, indirizzo di 3000 caratteri, `https://a.com/%0d%0a`, stringa vuota | Codici rispettivi: `https-required` ×2, `credentials-in-url`, `port-not-allowed`, `host-not-allowed` ×4, `invalid-url` ×3. `IDnsResolver` finto con **zero** chiamate. Trait `SC-13` |
| 3 | `RemoteUrlValidatorTests` | `AllowedHostSuffixes = ["steamstatic.com"]`: `https://cdn.steamstatic.com/x.jpg` e `https://evilsteamstatic.com/x.jpg` | Il primo è accettato, il secondo dà `host-not-allowed`. Trait `NF-09` |
| 4 | `EgressAddressPolicyTests` (teoria) | `127.0.0.1`, `127.255.255.254`, `10.0.0.5`, `172.16.0.1`, `172.31.255.255`, `192.168.1.11`, `169.254.169.254`, `100.64.0.1`, `0.0.0.0`, `224.0.0.1`, `255.255.255.255`, `198.18.0.1` | Tutti vietati. Trait `SC-13` |
| 4 | `EgressAddressPolicyTests` | `93.184.215.14`, `8.8.8.8`, `172.15.255.255`, `172.32.0.0` | Ammessi. Trait `SC-13` |
| 4 | `EgressAddressPolicyTests` | `AllowIpv6 = true`: `::1`, `fe80::1`, `fd00::1`, `::ffff:127.0.0.1`, `::ffff:192.168.1.5`, `64:ff9b::7f00:1`, `2002:7f00:1::`, `2001:0:1::`; `2606:4700::1` | Primo gruppo vietato, `2606:4700::1` ammesso. Trait `SC-13` |
| 4 | `EgressAddressPolicyTests` | `ILocalNetworkAddresses` finto con `203.0.114.0/24` (pubblica, LAN simulata) e `BlockedNetworks = ["198.100.0.0/16"]`; IP `203.0.114.7` e `198.100.3.3` | Entrambi vietati. Trait `SC-13`, `NF-09` |
| 4 | `GuardedConnectCallbackTests` | Il DNS finto per `img.example.com` risponde `[93.184.215.14, 10.0.0.1]` | `address-not-allowed`; `ISocketConnector` finto con **zero** connessioni. Trait `SC-13` |
| 4 | `GuardedConnectCallbackTests` | `AllowIpv6 = false`, il DNS risponde solo con AAAA | Nessuna connessione IPv6; esito `dns-failed`. Trait `SC-13` |
| 4 | `GuardedConnectCallbackTests` (DNS rebinding) | Il DNS finto risponde con un IP pubblico alla prima chiamata e con `127.0.0.1` alla seconda | Una sola risoluzione per connessione; la connessione va all'IP validato, mai al secondo valore. Trait `SC-13` |
| 4 | `RealHandlerLoopbackTests` | Kestrel di test HTTPS su `127.0.0.1:<porta>` e `AllowedPorts` con quella porta; `https://127.0.0.1:<porta>/x.png` e `https://<nome che risolve a 127.0.0.1>` (DNS finto) | `address-not-allowed`; Kestrel non riceve alcuna richiesta. Trait `SC-13` |
| 5 | `RemoteMediaImporterTests` | Catene di redirect: (a) 302 verso `https://cdn.example.com/x.png`, poi 200 PNG; (b) 301 verso `http://…`; (c) 302 verso `https://10.0.0.1/x.png`; (d) 302 verso `https://pc01.lan/`; (e) 4 redirect con `MaxRedirects = 3`; (f) 302 senza `Location`; (g) `Location` relativa `/img/x.png` | (a) `201` con `redirectCount = 1` nell'audit; (b) `https-required`; (c) `address-not-allowed`; (d) `host-not-allowed`; (e) `too-many-redirects`; (f) `http-error`; (g) risolta sullo stesso host, `201`. Trait `SC-13` |
| 6 | `RemoteMediaRequestHeadersTests` | Il gestore finto cattura la richiesta; nella richiesta al pannello ci sono cookie, CSRF e `Referer` | Nella richiesta in uscita: `User-Agent` uguale a quello configurato, `Accept` senza `avif`, `Accept-Encoding: identity`, nessun `Cookie`/`Authorization`/`Referer`/`X-CSRF-TOKEN`. Il gestore primario ha `UseProxy = false`, `UseCookies = false`, `AllowAutoRedirect = false`, `AutomaticDecompression = None`, `ConnectCallback` non nullo. Trait `SC-13` |
| 7 | `RemoteMediaLimitsTests` | (a) `Content-Length: 6000000`; (b) nessun `Content-Length` e corpo di 6 MB a pezzi; (c) corpo che invia 1 byte al secondo con `TotalTimeoutSeconds = 2` (`TimeProvider`/stream finto); (d) 3 importazioni parallele con `MaxConcurrentFetches = 2`; (e) 11 richieste in 60 s dello stesso operatore | (a) `413` senza leggere il corpo; (b) `413` dopo aver letto al massimo `MaxMediaBytes + 1` byte; (c) `504 timeout`; (d) una dà `429 busy`; (e) l'undicesima dà `429 rate-limited` con `Retry-After`. Trait `NF-09` |
| 8 | `RemoteMediaContentTests` | `text/html` con una pagina; `application/json`; `image/svg+xml`; `image/gif`; `image/avif`; un `.exe` (MZ) con `Content-Type: image/png`; `application/octet-stream` con un JPEG valido | `not-an-image` ×2, `unsupported-format` ×4 (gli ultimi tre senza scrittura su disco); il JPEG è accettato con `201`. Trait `FE-11` |
| 9 | `RemoteMediaNetworkErrorTests` | Resolver finto che lancia `SocketException(HostNotFound)`; `SocketException(NetworkUnreachable)`; `GetIsNetworkAvailable` falso (astratto in `ILocalNetworkAddresses.IsNetworkAvailable`); `AuthenticationException`; `Enabled = false` | `502 dns-failed`; `503 no-internet`; `503 no-internet`; `502 tls-failed`; `403 remote-fetch-disabled`. Il messaggio in italiano corrisponde alla tabella di §5.8. Trait `D-35`, `NF-10` |
| 10 | `RemoteMediaAuditTests` | Successo con un indirizzo che ha la query `?token=SEGRETO#frag`; successo deduplicato; fallimento `address-not-allowed`; richiesta annullata dal client; caricamento da file | `MediaFetchedFromUrl` con `sourceHost`, `sourcePath` senza query, `deduplicated` false/true; `MediaFetchFailed` con `code`; nessun audit per la richiesta annullata; il caricamento da file scrive ancora `MediaUploaded`. Né audit né log catturati contengono `SEGRETO`. Trait `NF-06`, `PN-14` |
| 11 | `RemoteFetchOptionsValidatorTests` | `AllowedPorts = []`, `MaxRedirects = 20`, `TotalTimeoutSeconds < ConnectTimeoutSeconds`, `BlockedNetworks = ["not-a-cidr"]`, `UserAgent` con `\n`, sezione mancante | Fallimento; un test di avvio con un valore errato dà EventId 1002 e codice 3. Trait `NF-09` |
| 12 | Suite completa | `./scripts/test.ps1` | Tutto verde, 0 warning. Trait `PN-10` |

**Collaudo sul tablet (con l'utente, dopo `security-reviewer`):**

1. Copertina da `https://shared.cloudflare.steamstatic.com/store_item_assets/steam/apps/<appid>/header.jpg`: importata, visibile nel pannello e, dopo il salvataggio, sulla postazione pilota.
2. Tablet con il Wi-Fi spento: messaggio `no-internet` o `dns-failed` entro pochi secondi, senza blocchi del pannello.
3. Indirizzo `https://192.168.x.y/` di una postazione e indirizzo del router: rifiutati.
4. Verificare che il firewall di Windows e l'account del servizio permettano l'uscita su 443.

Casi obbligatori di `billing-rules`: non applicabili.

## 8. Vincoli e rischi

- **SSRF e DNS rebinding.** La difesa sta nel `ConnectCallback`: l'IP controllato è quello a cui ci si connette, e ogni nuova connessione (anche dopo un redirect) ripassa dal controllo. Validare solo l'indirizzo testuale non basta: bisogna ricontrollare dopo i redirect e dopo la risoluzione DNS. Nessuna opzione di configurazione deve poter ammettere reti private o loopback.
- **Proxy.** `UseProxy = false`. Se un giorno la sala avesse un proxy obbligatorio, l'importazione non funzionerebbe e servirebbe una nuova decisione: con un proxy il controllo degli IP di destinazione non si può fare sul server.
- **LanCache (D-16, futuro).** Se il DNS della sala facesse risolvere domini di CDN su un IP della LAN, quelle immagini sarebbero rifiutate (`address-not-allowed`). Di solito LanCache intercetta i domini di download dei giochi, non quelli delle immagini dello store. Da ricontrollare quando si attiva LanCache.
- **Contenuti non fidati.** Il parsing si limita a `ImageInspector`, già revisionato (piano 019); niente librerie native e niente decompressione. Non si segue mai un `Content-Disposition`; il nome su disco resta lo SHA-256.
- **Segreti e privacy.** Gli indirizzi firmati dei CDN possono avere token nella query: query e frammento non vanno né in log né in audit. Il `User-Agent` non identifica la sala.
- **Esposizione.** Il server non diventa raggiungibile da internet (SV-04): apre solo connessioni in uscita su richiesta di un `Admin` autenticato. Il rate limit e il semaforo impediscono di usarlo per scaricare a raffica.
- **Siti che bloccano i client generici.** Alcuni siti (per esempio Wikimedia) potrebbero rifiutare un `User-Agent` generico (`http-error 403`): il messaggio invita a scegliere un'altra immagine o a caricarla da file. Lo `UserAgent` si cambia da configurazione.
- **Immagini orfane.** Un'immagine importata e mai salvata nel catalogo resta in `media/`, come succede già con i caricamenti. Pulizia fuori ambito.
- **Anticheat (AG-11..13).** Nessun impatto: il codice gira solo sul server.
- **Privilegi (SC-01).** Nessun impatto sulle postazioni.

## 9. Fuori ambito

- Interfaccia del pannello: piano **049** (`frontend-engineer`).
- Ricerca di copertine su servizi esterni (SteamGridDB, IGDB) o proposta automatica da AppID Steam (Q78, eventuale piano successivo).
- Conversione di formati non supportati (AVIF, GIF, SVG…) (Q80).
- Salvataggio dell'indirizzo di origine su `MediaFile` (colonna e migrazione) e riscaricamento periodico.
- Pulizia delle immagini orfane in `media/`.
- Supporto a un proxy HTTP in uscita.

## 10. Domande decise

Da portare all'utente prima di approvare il piano. Le risposte vanno scritte qui.

| # | Domanda | Proposta consigliata | Alternative |
| --- | --- | --- | --- |
| Q78 | **Fin dove arriva la funzione?** Max incolla solo il link di un'immagine, oppure il pannello cerca anche le copertine al posto suo? | **(A) Solo "incolla un link"**: semplice, nessuna chiave API, nessun servizio esterno da cui dipendere. | **(B)** In più un pulsante "Usa immagine Steam" che, se il comando è `steam://rungameid/<id>`, prepara da solo il link del CDN Steam (comodo, ma le immagini Steam non sono 16:9 e funziona solo per Steam). **(C)** Ricerca per nome su un servizio di copertine (SteamGridDB o IGDB): serve una chiave API da custodire cifrata, più lavoro e una dipendenza esterna; da rimandare alla Fase 2. |
| Q79 | **Anteprima prima di salvare.** Quando Max preme "Scarica", l'immagine va salvata subito sul server o solo dopo una conferma? | **(A) Il server la scarica, la verifica e la salva subito come immagine del catalogo**, esattamente come un file caricato. Il pannello la mostra come anteprima nel riquadro (con "Sostituisci" e "Rimuovi"), ma la voce del catalogo e le postazioni la usano solo dopo "Salva nel catalogo". Un solo endpoint, nessun file temporaneo. | **(B)** Anteprima temporanea non salvata più una conferma esplicita: due endpoint, file temporanei da ripulire, più codice senza un vero vantaggio per Max. **(C)** Anteprima caricata dal browser direttamente dal sito esterno: scartata, perché la vieta la politica di sicurezza del pannello (CSP `img-src 'self'`), rivela al sito l'indirizzo del tablet e mostrerebbe un'immagine non ancora verificata. |
| Q80 | **Immagini in formato non supportato** (AVIF, GIF, SVG, BMP, ICO), sempre più comuni sui siti. | **(A) Rifiuto con un messaggio chiaro** ("non è un'immagine PNG, JPEG o WebP valida…"). In più il server chiede ai siti solo PNG, JPEG o WebP (header `Accept`), cosa che risolve gran parte dei casi con i CDN moderni. Nessuna nuova libreria. | **(B)** Conversione automatica sul server con una libreria di immagini (per esempio ImageSharp): più comodo per Max, ma aggiunge una dipendenza con licenza da valutare e molta superficie d'attacco nel parsing; cambia Q36/Q49 e richiede una nuova revisione di sicurezza. **(C)** Accettare anche GIF o AVIF senza conversione: va esteso `ImageInspector` (AVIF è complesso da analizzare in sicurezza) e le postazioni mostrerebbero GIF animate. |
| Q81 | **Da quali siti si può scaricare?** | **(A) Da qualunque sito pubblico in https**, con tutte le protezioni di §5. L'elenco `AllowedHostSuffixes` resta vuoto, ma si può riempire in seguito senza ricompilare. | **(B)** Solo da un elenco di siti fissato in configurazione (CDN di Steam, Epic, Riot, Blizzard, SteamGridDB, Wikipedia…): più restrittivo, ma Max si troverebbe spesso un "sito non ammesso". |
| Q82 | **Valori predefiniti e rete in uscita.** | Solo porta 443; massimo 3 redirect; 5 s per la connessione e 20 s in totale; immagine massima uguale ai caricamenti (5 MB); al massimo 10 scaricamenti al minuto per operatore e 2 contemporanei; **solo IPv4** (IPv6 disattivato per non rischiare di raggiungere le postazioni con indirizzi IPv6 pubblici); `User-Agent` generico da browser; **nessun proxy**; funzione attiva (`Enabled = true`). | Valori diversi a scelta dell'utente, per esempio un timeout più lungo se la linea del locale è lenta. In alternativa, funzione disattivata finché non si fa il collaudo sul tablet. Attivare IPv6 è possibile (`AllowIpv6`), con il blocco dei prefissi locali. |

## 11. Stato

`approvato` (2026-12-15). L'utente ha approvato tutte le proposte consigliate: Q78 = A (solo incolla un link), Q79 = A (salva subito, usata al salvataggio della voce), Q80 = A (rifiuto formati non supportati), Q81 = A (qualunque sito https pubblico con protezioni), Q82 = valori consigliati, Q83 = A (pulsante "Da indirizzo web" più trascinamento).

`implementato` (2026-12-15, `server-engineer`). Note di implementazione:

- Codice in `src/Underdome.Server/Catalog/Remote/` come da §5.9 (in più `RemoteFetchGate.cs`, il semaforo singleton, e `SystemSocketConnector` dentro `ISocketConnector.cs`), `Catalog/MediaSource.cs`; modificati `MediaStorageService.cs`, `CatalogEndpoints.cs`, `CatalogServiceCollectionExtensions.cs`, `CatalogLog.cs`, `Persistence/AuditActions.cs`, `Agents/AgentsServiceCollectionExtensions.cs`, `appsettings.json`, `src/Underdome.Server/README.md`; `docs/04-progettazione-tecnica.md` §6 (riga Catalogo e nota sull'unica connessione in uscita). Nessuna migrazione.
- `RemoteUrlValidator.Validate` ha un sovraccarico con un quarto parametro `EgressAddressPolicy?` per controllare gli IP letterali anche contro le reti locali del server; la firma a tre parametri del piano resta.
- Il client `RemoteMedia` usa `RemoveAllLoggers()`: i logger predefiniti di `IHttpClientFactory` scriverebbero l'indirizzo completo con la query.
- `MediaStorageService`: due correzioni emerse dal test di concorrenza (criterio 7, due importazioni parallele della stessa immagine): lo spostamento atomico verso un file con lo stesso SHA-256 già presente non va più in errore 500 su Windows, e nel ramo di deduplica concorrente si scarta anche la voce di audit rimasta in sospeso.
- `remoteAddress` nell'audit: per una connessione riusata dal pool si registra l'ultimo IP validato per lo stesso host e porta.
- `rate-limited` (429) lo produce il middleware di rate limit prima dell'endpoint: non scrive `MediaFetchFailed` (gli altri fallimenti sì, compresi `busy` e `remote-fetch-disabled`).
- Corpo assente, vuoto o JSON malformato: `400 invalid-url` con audit (l'importatore riceve un indirizzo nullo); solo una richiesta oltre 64 KB resta `413`.
- `RealHandlerLoopbackTests` usa un `TcpListener` su `127.0.0.1` al posto di Kestrel HTTPS: prova che non si apre nemmeno la connessione TCP.
- Test: `tests/Underdome.Server.Tests/Catalog/Remote/` (130 casi), tutti senza rete reale (DNS, connettore e gestore HTTP finti).

`testato` (2026-12-18, `qa-engineer`). Verifica indipendente dal piano: criteri 1 `RemoteMediaImporterTests`, `RemoteMediaEndToEndTests.ImportedCover_…`; 2 `RemoteMediaEndToEndTests.FromUrl_RequiresAdminCsrfAndSession` (il caso `RemoteMediaAuthTests` del piano è coperto qui); 3 `RemoteUrlValidatorTests` (nessuna risoluzione DNS); 4 `EgressAddressPolicyTests`, `GuardedConnectCallbackTests`, `RealHandlerLoopbackTests`; 5 `Import_RedirectChains_…`; 6 `RemoteMediaRequestHeadersTests`; 7 `RemoteMediaLimitsTests`; 8 `RemoteMediaContentTests`; 9 `RemoteMediaNetworkErrorTests`; 10 `RemoteMediaAuditTests`; 11 `RemoteFetchOptionsValidatorTests` (avvio rifiutato con codice 3); 12 suite verde. Nessun test chiama internet.

- Scostamento da segnalare all'utente: `rate-limited` (429) non scrive `MediaFetchFailed` perché lo produce il limitatore in middleware (`src/Underdome.Server/Catalog/CatalogEndpoints.cs:51`, `RequireRateLimiting`), come previsto dalla progettazione del piano (§5, limitatore concatenato come Enroll e Login); il testo del criterio 10 ("ogni fallimento") è più largo. Coerente con D-35 e utile contro il riempimento del registro; da confermare.
- Suite: `./scripts/ci.ps1` verde (build Release 0 avvisi; xUnit 2 450 passati, 0 falliti, 1 saltato [`PublishedStation_HasOnlyAllowedNativeBinaries_AndNoDrivers`, senza `artifacts/station`]: Domain 740, Agent 303, Agent.IntegrationTests 19, Shell 126, Server 1 262; Vitest 400 [design-system 90, client-ui 65, panel 245]; Pester 202, 0 falliti; PSScriptAnalyzer pulito); `dotnet test Underdome.sln` ripetuto 5 volte di fila: 5 su 5 verdi, ognuna con 2 450 passati, 0 falliti, 1 saltato.
- Da collaudare sul PC pilota: guida `docs/guides/pilot-m4-agent-shell.md` §12 (esiti in `docs/06-collaudo-pilota.md`): sezione "Copertine da internet" di `pilot-pc-checklist` (sul tablet: importazione reale, Wi-Fi spento, indirizzi LAN rifiutati, uscita su 443).

**Decisione dell'utente (2026-12-18):** anche il rifiuto `rate-limited` (429) deve scrivere `MediaFetchFailed` (criterio 10 alla lettera). Lo scostamento non è accettato: torna a `server-engineer` per la correzione, che deve evitare di riempire il registro (per esempio una sola voce per operatore e finestra del limitatore), e poi a `qa-engineer`.

**Stato finale: `chiuso` (2026-12-29).** M4 chiusa: QA verificato, revisione di sicurezza approvata con riserve (rilievi rimandati a M6 in `docs/02-piano-di-lavoro.md`), prova generale tablet + PC di Max riuscita (`docs/06-collaudo-pilota.md`).
