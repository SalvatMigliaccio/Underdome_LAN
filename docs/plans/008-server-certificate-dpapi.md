# 008 – Certificato HTTPS autogenerato e protezione dei segreti con DPAPI

## 1. Obiettivo

Il server genera da sé, al primo avvio, il certificato HTTPS di D-24, lo conserva cifrato con DPAPI e lo usa per Kestrel; esporta la parte pubblica da installare su tablet e telefono e l'impronta da fissare negli agenti. Introduce `ISecretProtector` (DPAPI `LocalMachine`), unico punto per i segreti del server.

## 2. Requisiti

- Milestone: **M2**, casella "Hub agenti con autenticazione per postazione" (parte trasporto cifrato) e "Servizio Windows…" (il servizio sul tablet parte solo con questo piano).
- **SC-13** (traffico cifrato anche in LAN), **D-24** (certificato autogenerato, impronta fissata negli agenti, installato una volta su tablet e telefono), **MN-03** e regola 5 di `CLAUDE.md` (segreti cifrati con DPAPI, mai nel repository né nei log), **NF-09**.

## 3. Lato

**Server** (`src/Underdome.Server`, `tests/Underdome.Server.Tests`). Il pinning lato agente si implementa in M4: qui si fissa cosa l'agente dovrà verificare.

## 4. Implementatore

**`server-engineer`**. Dipende da **007** (cartelle dati, regole HTTPS). Revisione dedicata di `security-reviewer` (Q02).

## 5. Progettazione

Questa progettazione segue la proposta di **Q14** (CA locale + certificato del server). Se la risposta è "un solo certificato autofirmato", cambiano solo 5.2 e i criteri 2–3.

### 5.1 Segreti: `ISecretProtector`

| File | Contenuto |
| --- | --- |
| `Security/ISecretProtector.cs` | `byte[] Protect(ReadOnlySpan<byte> plaintext, string purpose)`; `byte[] Unprotect(ReadOnlySpan<byte> protectedData, string purpose)` (lancia `CryptographicException` se manomesso o con `purpose` diverso) |
| `Security/DpapiSecretProtector.cs` | `[SupportedOSPlatform("windows")]`; `ProtectedData.Protect/Unprotect` con `DataProtectionScope.LocalMachine` ed entropia = UTF-8 di `"Underdome.Server/" + purpose`. Pacchetto `System.Security.Cryptography.ProtectedData` (Q01) |
| `Security/SecretFile.cs` | scrittura atomica (file temporaneo nella stessa cartella + `File.Move(overwrite: true)`) e lettura di file protetti; nessun segreto in chiaro su disco, neanche temporaneo |

Registrazione: `AddUnderdomeSecrets()` registra `DpapiSecretProtector` se `OperatingSystem.IsWindows()`, altrimenti lancia all'avvio (il server gira solo su Windows, Q18). User Secrets restano esclusi (piano 007).

Uso futuro (non in questo piano): credenziali degli account di sala (Fase 2, MN-03) e chiavi di Data Protection dei cookie del pannello (M3).

### 5.2 Certificati

Opzioni `Tls` (`Tls/TlsOptions.cs`, validate all'avvio):

| Chiave | Default in `appsettings.json` | Note |
| --- | --- | --- |
| `Tls:Mode` | `SelfSigned` | `Development` usa `DevelopmentCertificate` (in `appsettings.Development.json`); in ogni altro ambiente `DevelopmentCertificate` è un errore di avvio |
| `Tls:CertificateDirectory` | `certs` | relativo a `Storage:DataDirectory` |
| `Tls:CommonName` | `Underdome LAN Server` | |
| `Tls:SubjectAlternativeNames` | `[]` | elenco di IP e nomi DNS del tablet (Q15); vuoto in `SelfSigned` → errore di avvio |
| `Tls:RootValidityDays` | `3650` | |
| `Tls:ServerValidityDays` | `825` | limite accettato da iOS/macOS per i certificati installati a mano |
| `Tls:RenewBeforeDays` | `60` | |

File in `CertificateDirectory`:

| File | Contenuto | Segreto |
| --- | --- | --- |
| `root.pfx.dpapi` | PFX della CA locale (chiave privata inclusa) cifrato con `ISecretProtector`, purpose `tls-root` | sì |
| `server.pfx.dpapi` | PFX del certificato del server cifrato, purpose `tls-server` | sì |
| `root.cer` | certificato pubblico della CA (DER) da installare su tablet e telefono | no |
| `root.cer.sha256.txt` | impronta SHA-256 (esadecimale) della CA: è il valore da fissare negli agenti | no |

Componenti:
- `Tls/CertificateFactory.cs` (riceve `TimeProvider`): `CreateRoot(commonName)` → ECDSA P-256, `BasicConstraints(CA=true, pathLen=0, critical)`, `KeyUsage(KeyCertSign | CrlSign, critical)`, validità `RootValidityDays`, `NotBefore = now − 1 h`; `CreateServer(root, sans)` → ECDSA P-256, `BasicConstraints(CA=false)`, `KeyUsage(DigitalSignature, critical)`, `EKU serverAuth (1.3.6.1.5.5.7.3.1)`, SAN da `Tls:SubjectAlternativeNames` (IP e DNS distinti con `SubjectAlternativeNameBuilder`), numero di serie casuale da 16 byte, validità `ServerValidityDays`. Esportazione PFX senza password (la protezione è DPAPI) e caricamento con `X509CertificateLoader.LoadPkcs12`.
- `Tls/ServerCertificateProvider.cs` (singleton), metodo `X509Certificate2 GetServerCertificate()` chiamato una volta all'avvio:
  1. nessun file → genera CA e certificato, scrive i quattro file, log `Warning` "nuova CA generata: installare root.cer e aggiornare l'impronta negli agenti" con l'impronta;
  2. CA presente, certificato del server mancante, scaduto, in scadenza entro `RenewBeforeDays` o con SAN diversi dalla configurazione → **rigenera solo il certificato del server** con la CA esistente (trasparente per agenti e telefono);
  3. file presenti ma non decifrabili o non validi (manomissione, copia da un'altra macchina) → **non rigenera**: log `Critical` e avvio rifiutato (codice 3 di `HostRunner`). Rigenerare in silenzio romperebbe l'impronta negli agenti senza che nessuno se ne accorga. La guida spiega come ripartire cancellando la cartella `certs\`;
  4. log `Information` all'avvio con impronta della CA, impronta e scadenza del certificato del server (valori pubblici).
- Kestrel: in `Tls:Mode = SelfSigned`, `builder.WebHost.ConfigureKestrel(k => k.ConfigureHttpsDefaults(h => { h.ServerCertificate = provider.GetServerCertificate(); h.SslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13; }))`.
- `TransportSecurityRules` (piano 007) aggiunge la regola **R4**: in `SelfSigned` sono vietate le sezioni `Kestrel:Certificates` e `Kestrel:Endpoints:*:Certificate` (eviterebbero il certificato generato e porterebbero password in configurazione).
- `Tls/CertificateExpiryMonitor.cs` (`BackgroundService`, controllo ogni 24 h): se il certificato del server scade entro `RenewBeforeDays`, log `Warning` e `Alert` di tipo `CertificateExpiring` (quando esiste la tabella del piano 009; prima di 009 solo log). Il rinnovo avviene al riavvio successivo del servizio (punto 2).

### 5.3 Cosa verificherà l'agente (per M4, da riportare in §4)

L'agente non usa l'archivio di certificati di Windows: costruisce la catena con `X509ChainPolicy.TrustMode = CustomRootTrust` e `CustomTrustStore = { CA con impronta = valore configurato }`, verifica scadenza e nome/IP del server (SAN), rifiuta tutto il resto. Il rinnovo del certificato del server non richiede di toccare gli agenti; la sostituzione della CA sì.

### 5.4 Guida di installazione

Estendere `docs/guides/server-install.md` (piano 007) con:
1. impostare `Tls:SubjectAlternativeNames` in `appsettings.Local.json` (IP fisso del tablet e nome, Q15);
2. primo avvio del servizio → copia di `root.cer` e `root.cer.sha256.txt` da `C:\ProgramData\Underdome\Server\certs\`;
3. installazione di `root.cer` sul tablet in "Autorità di certificazione radice attendibili" del **computer locale** (`Import-Certificate -FilePath root.cer -CertStoreLocation Cert:\LocalMachine\Root`) e sul telefono del gestore (Android: Impostazioni → Sicurezza → Installa certificato CA; iOS: profilo + "Impostazioni attendibilità certificati");
4. verifica dal browser del telefono: `https://<ip-tablet>:5443/health` senza avvisi;
5. annotare l'impronta per l'installazione degli agenti (M4);
6. cosa fare se si cambia tablet o si perde la cartella `certs\` (Q17).

## 6. Criteri di accettazione

1. Primo avvio in `SelfSigned` con cartella vuota: vengono creati i quattro file di 5.2; i `.dpapi` non sono PFX leggibili senza DPAPI. [SC-13, MN-03]
2. La CA ha `CA=true`, `pathLen=0`, `KeyCertSign`; il certificato del server ha `CA=false`, `serverAuth`, i SAN della configurazione, validità `ServerValidityDays`, ed è firmato dalla CA. [D-24]
3. Una catena costruita con la sola CA come radice attendibile (`CustomRootTrust`) valida il certificato del server. [D-24, SC-13]
4. Secondo avvio: stessi certificati (stesse impronte). [D-24]
5. Certificato del server in scadenza entro `RenewBeforeDays` o con SAN cambiati → nuovo certificato, **stessa CA**. [D-24]
6. File cifrati manomessi o non decifrabili → avvio rifiutato con codice 3, nessuna rigenerazione. [SC-13]
7. `ISecretProtector`: andata e ritorno corretti; dati manomessi o `purpose` diverso → `CryptographicException`. [MN-03]
8. Con Kestrel vero, un client che fissa la CA ottiene `GET /health` = 200 su TLS 1.2/1.3; un client che fissa un'altra CA fallisce l'handshake. [SC-13]
9. In `SelfSigned` le sezioni `Kestrel:Certificates` e `Kestrel:Endpoints:*:Certificate` impediscono l'avvio; `DevelopmentCertificate` fuori da `Development` impedisce l'avvio. [SC-13, NF-09]
10. Nessuna chiave privata, password o byte di PFX nei log; nel repository nessun `.pfx`, `.cer` o `.dpapi`. [regola 5 CLAUDE.md]
11. Guida aggiornata con i passi di 5.4. [D-24]
12. Collaudo sul tablet (utente): telefono e tablet aprono `/health` senza avvisi dopo l'installazione di `root.cer`. [D-24]

## 7. Casi di test

| Criterio | Tipo | Input | Atteso |
| --- | --- | --- | --- |
| 1 | xUnit `ServerCertificateProviderTests` | cartella temporanea vuota, `FakeTimeProvider`, SAN `192.168.1.10`, `tablet-sala` | 4 file; `X509CertificateLoader.LoadPkcs12(File.ReadAllBytes("server.pfx.dpapi"), null)` lancia. Trait `SC-13`, `MN-03` |
| 2 | xUnit `CertificateFactoryTests` | `CreateRoot`, `CreateServer` | estensioni e validità come in 5.2; `server.Issuer == root.Subject`. Trait `D-24` |
| 3 | xUnit | `X509Chain` con `CustomRootTrust` e la sola CA | `Build` = true, nessun errore di catena. Trait `D-24` |
| 4 | xUnit | due chiamate con la stessa cartella (istanze diverse del provider) | stesse impronte. Trait `D-24` |
| 5 | xUnit | `FakeTimeProvider` avanzato a scadenza − 59 giorni; poi SAN cambiati | nuovo certificato del server, impronta della CA invariata. Trait `D-24` |
| 6 | xUnit | un byte modificato in `server.pfx.dpapi`; `root.pfx.dpapi` sostituito da file casuale | eccezione di avvio; file non sovrascritti (stesso SHA-256 prima e dopo). Trait `SC-13` |
| 7 | xUnit `DpapiSecretProtectorTests` | `Protect("ciao", "a")` → `Unprotect(…, "a")`; `Unprotect(…, "b")`; un byte alterato | uguale; `CryptographicException` ×2. Trait `MN-03` |
| 8 | xUnit `TlsEndToEndTests` | `UnderdomeServerFactory` con `UseKestrel()` (disponibile in `WebApplicationFactory` da .NET 10) su `https://127.0.0.1:0`, `Tls:Mode=SelfSigned`; `HttpClient` con `ServerCertificateCustomValidationCallback` che applica la verifica di 5.3 | 200 `ok`; con un'altra CA → `HttpRequestException` (handshake). Trait `SC-13` |
| 9 | xUnit `TransportSecurityRulesTests` (estensione) | `SelfSigned` + `Kestrel:Certificates:Default:Path`; `Production` + `DevelopmentCertificate` | errori R4 e di modalità. Trait `SC-13` |
| 10 | xUnit + ispezione | `FakeLogger` durante il primo avvio; `git ls-files "*.pfx" "*.cer" "*.dpapi"` | nessun messaggio con byte del PFX o "PRIVATE KEY"; nessun file tracciato. Trait `SC-13` |
| 11 | Ispezione (qa) | guida | passi presenti |
| 12 | Collaudo sul tablet (utente) | passi di 5.4 | nessun avviso del browser; esito annotato nel piano |

Casi obbligatori di `billing-rules`: non applicabili.

## 8. Vincoli e rischi

- **DPAPI `LocalMachine`**: qualunque processo della macchina può decifrare; la protezione reale è l'ACL della cartella dati (piano 007: solo SYSTEM, Administrators, account del servizio). Un amministratore del tablet può leggere la chiave: accettato (è il gestore).
- **Legato alla macchina**: i `.dpapi` non si decifrano su un altro PC. Un ripristino su un tablet nuovo richiede una nuova CA e quindi la reinstallazione su telefono e agenti (Q17).
- **Test DPAPI**: girano solo su Windows (i test del progetto girano già solo su Windows); usare cartelle temporanee, mai `%ProgramData%`.
- **Archivio certificati**: i test non installano certificati in nessun archivio di Windows. Il passo `Import-Certificate` lo esegue l'utente sul tablet.
- **Chiave caricata da PFX**: con SChannel su Windows `X509KeyStorageFlags.EphemeralKeySet` non funziona per TLS lato server; usare i flag predefiniti e verificarlo con il test 8.
- **iOS**: oltre 825 giorni di validità il certificato del server viene rifiutato; la CA può durare di più.
- **Chiave del server nel profilo dell'account (correzione 6).** Con i flag predefiniti Windows importa la chiave del certificato del server in un contenitore CNG temporaneo del profilo dell'account virtuale (`%SystemRoot%\ServiceProfiles\UnderdomeServer\AppData\Roaming\Microsoft\Crypto\Keys`), cancellato al `Dispose`; con un arresto brusco il file può restare. La guida (passo 11, punto 9) chiede di controllare sul tablet che non si accumulino chiavi dopo alcuni riavvii. La CA è caricata con `EphemeralKeySet` e, dopo l'avvio, in memoria resta solo la sua parte pubblica (correzione 5).
- **Nessuna revoca (correzione 8).** Non ci sono CRL né OCSP: un certificato del server la cui chiave fosse copiata resta valido fino alla scadenza (825 giorni) per chi si fida della CA. Procedura di emergenza (guida, passo 11, punto 8): nuova CA, rimozione della vecchia da tablet e telefono, nuova impronta negli agenti. I vincoli di nome (D-32) limitano il danno alla subnet e ai nomi della sala. Da valutare in M4: un `NotBefore` minimo distribuito dal server agli agenti, per rifiutare i certificati del server emessi prima di una data (rinnovo forzato senza cambiare CA).
- **Vincoli di nome (D-32).** Windows (`CustomRootTrust`) applica `NameConstraints` anche alla radice (provato dai test). Che Android e iOS li applichino a una CA installata a mano si verifica nel collaudo sul tablet (criterio 12): un certificato dentro i vincoli deve aprirsi senza avvisi.
- Nessun impatto su anticheat.

## 9. Fuori ambito

- Pinning lato agente (M4), installazione automatica della CA (Fase 2, installer).
- Chiavi di Data Protection per i cookie del pannello (M3, useranno `ISecretProtector` o `ProtectKeysWithDpapi(protectToLocalMachine: true)`).
- Credenziali degli account di sala (Fase 2).
- Rinnovo della CA (tra 10 anni; procedura manuale nella guida).

## 10. Stato

`approvato` (2026-12-10). L'utente ha approvato in blocco tutte le proposte delle domande aperte (Q01–Q35), comprese le correzioni alla progettazione Q06 (`AgentRestarted`, D-26), Q28 (`BeginCleanup`, D-27) e Q26 (`Lock`, D-28). Q15: IP fisso e nome del tablet si decidono all'installazione; in M2 restano configurazione (`Tls:SubjectAlternativeNames`).

**`implementato, in attesa di qa-engineer`** (2026-12-10, `server-engineer`). Codice in `src/Underdome.Server/Security/` (`ISecretProtector`, `DpapiSecretProtector`, `SecretFile`, `AddUnderdomeSecrets`) e `src/Underdome.Server/Tls/` (`TlsOptions` + `TlsOptionsValidator`, `CertificateFactory`, `ServerCertificateProvider`, `ServerCertificateInitializer`, `CertificateExpiryMonitor`, `TlsCertificateException`, `TlsLog`, `AddUnderdomeTls`), regola R4 in `Hosting/TransportSecurityRules.cs`, sezione `Tls` in `appsettings.json` (`DevelopmentCertificate` in `appsettings.Development.json`), una riga in `Program.cs` (`AddUnderdomeTls`). Test in `tests/Underdome.Server.Tests/Security/`, `Tls/`, estensione di `Hosting/TransportSecurityRulesTests.cs`, `Support/` (`TempDirectory`, `ManualTimeProvider`, `PinnedCaValidator`; la fabbrica aggiunge i SAN di prova `127.0.0.1`, `localhost`). Pacchetto (Q01): `System.Security.Cryptography.ProtectedData` 10.0.16, lock file rigenerati. `.gitignore`: aggiunto `*.dpapi`. Guida: passi 3, 8, 9 aggiornati e nuovo passo 11 in `docs/guides/server-install.md`; §4 di `docs/04-progettazione-tecnica.md` aggiornata con 5.3. `./scripts/ci.ps1`: OK (Domain 654, Agent 2, Server 193, Vitest 13 + 3 + 4, Pester 52; 0 falliti). Scostamenti dalla progettazione:
- Codice 3 per file non utilizzabili: stesso schema del 009 (nessuna modifica a `HostRunner`). `ServerCertificateInitializer` (`IHostedLifecycleService.StartingAsync`) chiama il provider, registra `Critical` `EventId 1034 TlsCertificatesUnusable` e rilancia `OptionsValidationException` "SC-13: certificati TLS non utilizzabili (…)"; `HostRunner` scrive il `Critical 1002` ed esce con 3. Se si sceglie l'alternativa ancora aperta del 009 (`HostExitState` per le eccezioni), va cambiato anche qui.
- Ordine in `Program.cs`: `AddUnderdomeTls` è registrato **prima** di `AddUnderdomePersistence` (dopo `AddUnderdomeHosting`): con certificati non utilizzabili il server si ferma prima di aprire e migrare il database. Con l'ordine opposto un errore TLS lasciava aperto il pool di SQLite (`DatabaseInitializer.StoppedAsync` non viene chiamato se l'avvio fallisce dopo di lui): innocuo per il servizio, che esce, ma i test non riuscivano a cancellare la cartella. Nota per 009/qa: lo stesso vale per ogni errore di avvio successivo al database (per esempio porta occupata).
- Kestrel: la configurazione HTTPS legge opzioni e certificato **solo quando Kestrel apre gli endpoint** (`ConfigureHttpsDefaults` con `IServiceProvider`), non alla creazione delle opzioni: con Kestrel vero `WebApplication.Build()` crea già `KestrelServerOptions`, e una configurazione `Tls` non valida faceva fallire `Build()` con eccezione non gestita (fuori da `HostRunner`, niente codice 3). Trovato provando l'eseguibile; coperto da `TlsStartupTests.HostRunner_RealKestrelRejectedTlsConfiguration_ReturnsExitCode3` (TestServer non lo mostrava).
- R4 vieta anche i certificati SNI (`Kestrel:Endpoints:*:Sni:*:Certificate`), che sostituirebbero il certificato generato come `Kestrel:Endpoints:*:Certificate`. Da confermare con `security-reviewer`.
- Validazione di `Tls` oltre al piano: ogni SAN deve essere un IP o un nome DNS valido; `RenewBeforeDays < ServerValidityDays`; `ServerValidityDays ≤ RootValidityDays`; `ServerValidityDays ≤ 825`. Il certificato del server non supera mai la scadenza della CA.
- Nome della CA: `"<Tls:CommonName> CA"` (diverso dal soggetto del server, altrimenti il certificato del server sembrerebbe autofirmato). Estensioni in più: Subject/Authority Key Identifier (aiutano i telefoni a costruire la catena). `NotBefore = now − 1 h` anche per il certificato del server; validità misurata da `NotBefore` (`NotAfter − NotBefore = ServerValidityDays`, il vincolo di iOS).
- Casi non elencati in 5.2, tutti senza rigenerazione della CA: `root.pfx.dpapi` mancante ma altri file presenti → avvio rifiutato (la CA fissata negli agenti sarebbe persa in silenzio); certificato del server non firmato dalla CA o senza chiave → rifiutato; CA scaduta o non CA → rifiutata; `root.cer`/`root.cer.sha256.txt` mancanti o diversi → riscritti dalla CA cifrata con `Warning 1033` (sono pubblici e derivati).
- DPAPI nei test: ambito `LocalMachine` come in produzione (non richiede privilegi di amministratore); nessun certificato in archivi di Windows. La chiave del certificato del server è caricata con i flag predefiniti (par. 8): Windows la tiene in un contenitore temporaneo del profilo dell'account, cancellato al `Dispose`; la CA è caricata con `EphemeralKeySet`.
- `CertificateExpiryMonitor` scrive l'avviso `CertificateExpiring` con `IAlertWriter` del 009 (se registrato) ogni 24 h finché il servizio non viene riavviato.
- Assembly dei test marcato `[assembly: SupportedOSPlatform("windows")]` (`WindowsOnly.cs`): con `TreatWarningsAsErrors` CA1416 bloccava l'uso di `DpapiSecretProtector` nei test (Q18).
- Prove dell'eseguibile reale sul PC di sviluppo (console, Production, cartella dati in `%TEMP%`, porta 5450, poi cancellata): primo avvio → 4 file, `Warning 1030` con l'impronta; secondo avvio → stesse impronte; `curl` (Schannel) con la sola CA → 200 `ok` su TLS 1.2 e 1.3, handshake TLS 1.1 non riuscito, senza la CA errore di certificato (60); SAN vuoti, `DevelopmentCertificate` in Production, `Kestrel:Certificates` → codice 3 con `1002`; un byte cambiato in `server.pfx.dpapi` → codice 3, `1034` + `1002`, file invariato.

Collaudo sul tablet (criterio 12): _da eseguire_ (guida, passo 11).

## Domande decise

| # | Domanda | Decisione (proposta approvata) |
| --- | --- | --- |
| Q14 | **Forma del certificato.** D-24 dice "certificato autogenerato". Un singolo certificato autofirmato va reinstallato su telefono e agenti a ogni rinnovo (iOS accetta al massimo 825 giorni) e alcuni telefoni Android non accettano come "CA" un certificato con `CA=false`. | **CA locale** generata dal server (10 anni, usata solo per firmare) + **certificato del server** firmato dalla CA (825 giorni, rinnovato da solo). Si installa una volta la CA su tablet e telefono; gli agenti fissano l'impronta della CA. Algoritmo ECDSA P-256 (supportato da tutti i browser e telefoni recenti). È coerente con D-24 (autogenerato, impronta fissata, installato una volta). Alternativa: singolo autofirmato RSA 2048, più semplice ma con reinstallazione ogni ~2 anni. |
| Q15 | **Indirizzo del tablet nei SAN.** Il certificato deve contenere l'indirizzo con cui agenti e telefono raggiungono il server. | IP **fisso** del tablet (prenotazione DHCP sul modem Optima, poi sul router di D-16) più il nome del computer. Ci servono: IP scelto, nome del tablet, e se il modem permette la prenotazione DHCP. Gli agenti si collegano all'IP. |
| Q16 | **Dove sta la chiave privata.** | File PFX cifrato per intero con DPAPI `LocalMachine` nella cartella dati con ACL ristretta (coerente con "i segreti passano da DPAPI"). Alternativa: archivio certificati `LocalMachine\My` con chiave non esportabile e permessi di lettura dati all'account del servizio (più "Windows", ma più passi manuali e test più difficili). |
| Q17 | **Certificati nel backup e cambio di tablet.** | **Non** includere `certs\` nel backup (i `.dpapi` non funzionano su un'altra macchina). Se il tablet si rompe: nuovo server, nuova CA, reinstallazione di `root.cer` sul telefono e nuova impronta negli 11 agenti (procedura nella guida). Alternativa: esportazione manuale della CA in un PFX protetto da password che conservi tu offline (in Fase 2). |
| Q18 | **Progetto `net10.0` e API solo Windows.** DPAPI, ACL e Event Log sono solo Windows; con `TreatWarningsAsErrors` gli avvisi di piattaforma (CA1416) diventano errori. | Restare su `net10.0` (come §1) e marcare le classi Windows con `[SupportedOSPlatform("windows")]`, con controllo `OperatingSystem.IsWindows()` alla registrazione. Alternativa: portare server e test a `net10.0-windows` (più semplice, ma cambia §1). |

**Revisione di `security-reviewer` (2026-12-10): da correggere, nessun bloccante.** Correzioni decise dall'utente, da fare in un unico giro con la correzione dei codici di uscita (D-30):
1. **ACL obbligatoria (D-31).** Il provider crea `certs\` con `DataDirectoryAcl.CreateRestricted`; a ogni avvio verifica l'ACL effettiva della cartella dei certificati e di ogni `.dpapi`: se è leggibile da gruppi ampi, avvio rifiutato con codice 3 ed EventId dedicato (fuori da Development). `Storage:RestrictAcl=false` rifiutato fuori da Development. Stesso controllo per `Tls:CertificateDirectory` assoluto. Test con cartella preesistente leggibile da `Users`. Cambia il comportamento del piano 007 (oggi solo Warning 1011).
2. **NameConstraints sulla CA (D-32).** Estensione critica `NameConstraints` in `CreateRoot` con `permittedSubtrees` da configurazione (subnet della sala e nomi DNS del tablet, es. `Tls:PermittedSubnets`/`Tls:PermittedDnsNames`), codificata con `AsnWriter`. I SAN del server devono stare dentro i vincoli (validatore). Test che un certificato fuori vincolo non viene accettato dalla catena.
3. R4 vieta anche `SslProtocols` in `Kestrel:EndpointDefaults` e `Kestrel:Endpoints:*`, con test.
4. Avviso e `Alert` quando alla CA resta meno di un tempo configurabile (proposta 365 giorni); nessun rinnovo del server se l'unico motivo è la CA vicina alla scadenza.
5. Chiave privata della CA liberata dopo `LoadOrCreate`: in memoria solo la parte pubblica.
6. Documentare nel §8 la chiave del server nel contenitore CNG del profilo dell'account virtuale; nella checklist del tablet controllare che non si accumulino chiavi in `Crypto\Keys` dopo alcuni riavvii.
7. Guida: mai spostare `certs\` fuori dalla cartella dati (solo cancellare o rinominare dentro), i `.dpapi` non si copiano mai.
8. Documentare nel §8 l'assenza di revoca del certificato del server e la procedura di emergenza; valutare in M4 un `NotBefore` minimo distribuito dal server.

**Correzioni applicate (2026-12-10, `server-engineer`), in attesa di `qa-engineer`.** Giro unico con D-30 (piani 007 e 009):
- **D-30.** `ServerCertificateInitializer` non rilancia più `OptionsValidationException`: registra il `Critical` del caso (1034 file non utilizzabili, 1037 ACL troppo aperta, 1039 CA con vincoli diversi), imposta il codice 3 in `HostExitState` e lancia `StartupAbortedException` (messaggio senza eccezione interna); `HostRunner` aggiunge l'`Error 1004 StartupAborted`. Niente 1002.
- **1 (D-31).** `ServerCertificateProvider` riceve `CertificateAclPolicy` (da `DataPaths`: `RestrictAcl`, `EnforceAcl` = fuori da Development): crea `certs\` con `DataDirectoryAcl.CreateRestricted` e a ogni avvio, prima di decifrare o scrivere, controlla la cartella e ogni `*.dpapi` (`DataDirectoryAcl.GrantsReadToBroadGroups` ora vale anche per i file). Fuori da Development → `TlsCertificateException` (`AclTooOpen`), `Critical 1037`, codice 3; in Development `Warning 1038`. Vale per qualunque `Tls:CertificateDirectory`, anche assoluto. `Storage:RestrictAcl=false` fuori da Development → 1002/3 (validazione di `StorageOptions`). Il `Warning 1011` del 007 resta solo in Development; altrove `Critical 1012 DataDirectoryAclRejected` e codice 3.
- **2 (D-32).** `Tls/PermittedNames.cs`: estensione `NameConstraints` critica con i soli `permittedSubtrees` (iPAddress indirizzo+maschera, dNSName), codificata con `AsnWriter` e riletta con `AsnReader`; `CreateRoot` la aggiunge se `Tls:PermittedSubnets`/`Tls:PermittedDnsNames` non sono vuoti. `TlsOptionsValidator`: fuori da Development entrambe le liste obbligatorie (un tipo di nome assente resterebbe libero per RFC 5280), subnet CIDR senza bit dell'host, nomi DNS validi, ogni SAN dentro i vincoli (un nome copre i sottodomini). CA esistente senza vincoli o con vincoli diversi (confronto come insiemi, senza distinzione di maiuscole) → `Critical 1039`, codice 3, nessun file toccato, nessuna rigenerazione.
- **3.** R4 vieta `Kestrel:EndpointDefaults:SslProtocols`, `Kestrel:Endpoints:*:SslProtocols` e `…:Sni:*:SslProtocols`.
- **4.** `Tls:RootExpiryWarningDays` (365, `< RootValidityDays`): `CertificateExpiryMonitor` scrive `Warning 1040 TlsRootExpiring` e l'avviso `CertificateExpiring` (dettagli con `Certificate = "root"`). Un certificato del server già limitato alla scadenza della CA non si rinnova al riavvio e non genera il 1035 (lo copre l'avviso della CA).
- **5.** Dopo `LoadOrCreate` la CA in memoria è una copia pubblica (`X509CertificateLoader.LoadCertificate(RawData)`); la copia con chiave è liberata subito.
- **6, 8.** Note nel §8 qui sopra; **7.** guida, passo 11 punto 6 (rinominare o cancellare `certs\` dentro la cartella dei dati, mai spostarla né copiare i `.dpapi`), punto 8 (revoca), punto 9 (`Crypto\Keys`).
- Configurazione: `Tls:PermittedSubnets`, `Tls:PermittedDnsNames` (vuoti in `appsettings.json`, obbligatori in `appsettings.Local.json` sul tablet), `Tls:RootExpiryWarningDays`; guida passi 3, 6, 8, 11 e tabella degli EventId.
- Test: `Tls/NameConstraintsTests.cs` (DER, catena `CustomRootTrust` che accetta i SAN dentro i vincoli e rifiuta `192.168.2.10`, `10.0.0.1`, `www.example.com`, `tablet-sala.example.com`; CA esistente senza vincoli o con vincoli diversi), `Tls/CertificateAclTests.cs` (cartella e `.dpapi` leggibili da `Users` in `%TEMP%`, cartella assoluta, host vero 1037/1012, Development con Warning), `Tls/CertificateLifetimeTests.cs` (CA senza chiave in memoria, nessun rinnovo del server limitato alla CA, 1040), casi nuovi in `TlsOptionsValidatorTests`, `TransportSecurityRulesTests`, `TlsStartupTests`. La fabbrica di test usa `RestrictAcl=true` fuori da Development e i vincoli `127.0.0.0/8`, `localhost`. `TempDirectory` nasce con l'ACL ristretta: con `ci.ps1` TEMP è `<radice>\.tmp` su D:, dove l'ACL ereditata concede lettura a `Authenticated Users` e i controlli D-31 (giustamente) fermerebbero l'avvio. `./scripts/ci.ps1`: OK (Domain 654, Agent 2, Server 309, Vitest 13 + 3 + 4, Pester 78; 0 falliti).
- Da verificare sul tablet (criterio 12): telefono Android/iOS con la CA vincolata apre `/health` senza avvisi; `Crypto\Keys` stabile dopo alcuni riavvii.

**Verifica `qa-engineer` (2026-12-10): esito verificato.** Coperti D-30 (`1034`/`1037`/`1039` + `1004` senza `1002`), D-31 (`1037` su `certs\` relativa e assoluta e `.dpapi`), D-32 (`NameConstraints` critica su CA, rifiuto SAN fuori vincoli e CA difforme), R4 su `SslProtocols`, `1040` scadenza CA e chiave privata CA rilasciata; aggiunti 7 casi in `tests/Underdome.Server.Tests/Tls/QaCorrectionsTests.cs`.

**Conferma `security-reviewer` sulle 8 correzioni (2026-12-10): esito approvato.** Tutti gli 8 rilievi della revisione precedente confermati risolti senza buchi residui.

**Stato finale: `chiuso` (2026-12-10).** Collaudo fisico sul tablet (criterio 12, guida passo 11) da eseguire con l'utente.
