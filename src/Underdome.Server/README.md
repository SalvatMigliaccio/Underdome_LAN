# Underdome.Server — SERVER (tablet Surface Pro 5)

**Lato:** server. Gira come servizio di Windows sul tablet (SV-01), solo in LAN (SV-04).

Responsabilità:
- API REST e hub SignalR per il pannello (PN-*) e per gli agenti (SC-13);
- persistenza EF Core + SQLite: postazioni, profili, tariffe, sessioni, eventi, catalogo, operatori, registro (SV-02, NF-06);
- calcolo del conto tramite `Underdome.Domain` (TR-02);
- Wake-on-LAN in broadcast (WL-01..03), backup giornaliero (SV-03), porta configurabile (SV-05);
- serve i file statici compilati di `web/panel` e le immagini del catalogo (FE-11).

Il server non apre mai connessioni verso le postazioni: le riceve dagli agenti e invia solo il magic packet.
Dipende da: `Underdome.Contracts`, `Underdome.Domain`.

Host (piano 007): `Program.cs` → `Hosting/ServerHostBuilder.cs` (servizio di Windows, regole "solo HTTPS", cartella dei dati) → `Hosting/HostRunner.cs` (codici di uscita 0/1/2/3).
Configurazione: `Service:Name`, `Kestrel:Endpoints` (solo `https://`), `Storage:DataDirectory`, `Storage:RestrictAcl` (`false` solo in Development, D-31); override locali in `appsettings.Local.json` (vedi `.example`, mai segreti). Niente User Secrets (MN-03).
Installazione sul tablet: `docs/guides/server-install.md`.

Certificati e segreti (piano 008): `Security/ISecretProtector.cs` (unico punto per i segreti, `DpapiSecretProtector` con DPAPI `LocalMachine`, `SecretFile` per la scrittura atomica); `Tls/ServerCertificateProvider.cs` genera o carica CA e certificato del server in `<Storage:DataDirectory>\<Tls:CertificateDirectory>` (`root.pfx.dpapi`, `server.pfx.dpapi`, `root.cer`, `root.cer.sha256.txt`), `Tls/ServerCertificateInitializer.cs` lo chiama all'avvio (file non utilizzabili 1034, ACL troppo aperta 1037, CA con vincoli diversi 1039: codice di uscita 3, nessuna rigenerazione), `Tls/PermittedNames.cs` codifica l'estensione `NameConstraints` della CA (`Tls:PermittedSubnets`, `Tls:PermittedDnsNames`, D-32), `Tls/CertificateExpiryMonitor.cs` avvisa ogni 24 h se il certificato del server o la CA (`Tls:RootExpiryWarningDays`) stanno per scadere.
Configurazione: `Tls:Mode` (`SelfSigned`; `DevelopmentCertificate` solo in Development), `Tls:SubjectAlternativeNames` (obbligatorio in `SelfSigned`), `Tls:CommonName`, `Tls:RootValidityDays`, `Tls:ServerValidityDays` (max 825), `Tls:RenewBeforeDays`, `Tls:CertificateDirectory`. In `SelfSigned` le sezioni `Kestrel:Certificates` e `Kestrel:Endpoints:*:Certificate` impediscono l'avvio.

Persistenza (piano 009): `Persistence/UnderdomeDbContext.cs`, entità in `Persistence/Entities/`, configurazioni in `Persistence/Configurations/`, migrazioni in `Persistence/Migrations/`.
All'avvio `Persistence/DatabaseInitializer.cs` crea la cartella del database, fa una copia `VACUUM INTO` in `Backup:LocalDirectory` (`pre-migration-<ultima>-<yyyyMMddHHmmss>.db`) se un file esistente ha migrazioni da applicare, applica le migrazioni (mai `EnsureCreated`), attiva WAL e applica `seed.json` solo se non esiste alcuna postazione. Qualunque errore ferma l'avvio (Critical 1020, codice di uscita 3, D-30); il pool delle connessioni si svuota anche se l'avvio fallisce dopo (porta occupata).
Configurazione: `Storage:DatabaseFile` (relativo a `Storage:DataDirectory`), `Storage:SeedFile` (relativo alla cartella dell'eseguibile), `Backup:LocalDirectory`. Eventi di sessione, cambi di stato e registro sono in sola aggiunta (intercettore EF + trigger SQLite).

Backup giornaliero (piano 015): `Backup/BackupScheduler.cs` (ogni giorno a `Backup:DailyAtLocalTime` nel fuso `Server:TimeZone`, recupero all'avvio), `Backup/BackupRunner.cs` (`VACUUM INTO` verificato in `Backup:LocalDirectory`, copia su `Backup:Destination` solo con l'etichetta `Backup:ExpectedVolumeLabel`, `media\` incrementale, mai `certs\`), `Backup/BackupRetention.cs`. Configurazione: `Backup:*` (vedi `appsettings.json`; `RetentionDays` minimo 30) e `Server:TimeZone` (`Time/ServerTimeZone.cs`). Ripristino: `docs/guides/server-install.md`, passo 12.3.

Nuova migrazione (strumento locale `dotnet-ef`, stessa versione di EF Core):

```powershell
dotnet tool restore
dotnet ef migrations add <Nome> --project src/Underdome.Server --output-dir Persistence/Migrations
```

Senza `--namespace`: con quell'opzione lo strumento scrive lo snapshot in una cartella ricavata dallo spazio dei nomi.

Immagini da indirizzo internet (piano 048, D-35): `POST /api/media/from-url` (`Catalog/CatalogEndpoints.cs`) → `Catalog/Remote/RemoteMediaImporter.cs`, che valida l'indirizzo (`RemoteUrlValidator`), segue a mano i redirect, scarica con il client nominato `RemoteMedia` e salva con `MediaStorageService` (stesse verifiche dei caricamenti, audit `MediaFetchedFromUrl` / `MediaFetchFailed`). La protezione SSRF sta in `GuardedConnectCallback` (`ConnectCallback` del `SocketsHttpHandler`): una sola risoluzione DNS per connessione, rifiuto se anche un solo IP è vietato da `EgressAddressPolicy` (intervalli costanti non disattivabili, `BlockedNetworks`, sottoreti del server), connessione solo all'IP validato. È l'unica connessione in uscita del server.
Configurazione `Catalog:RemoteFetch` (validata all'avvio, errore 1002 / codice 3): `Enabled`, `AllowedPorts` (443), `MaxRedirects`, `ConnectTimeoutSeconds`, `TotalTimeoutSeconds`, `MaxUrlLength`, `MaxResponseHeadersKb`, `UserAgent` (generico), `AllowIpv6` (`false`), `BlockedNetworks` (CIDR aggiuntivi), `BlockedHostSuffixes`, `AllowedHostSuffixes` (vuota = qualunque sito pubblico), `MaxConcurrentFetches`, `RateLimit` (`PermitLimit`, `WindowSeconds`, per operatore). La dimensione massima è `Catalog:MaxMediaBytes`. Nei log solo l'host (EventId 1505..1512), mai percorso, query o indirizzo completo. Il rifiuto `429 rate-limited` scrive `MediaFetchFailed` (`TargetId = "(rate-limited)"`, senza indirizzo) al massimo una volta per operatore per finestra di `RateLimit:WindowSeconds` (`RemoteFetchRateLimitAudit`, piano 050). Fra gli intervalli IPv6 costanti ci sono anche `::/96` (IPv4-compatibili) e `::ffff:0:0:0/96` (SIIT); gli IPv4 mappati `::ffff:a.b.c.d` si controllano come IPv4. Sul tablet il firewall e l'account del servizio devono permettere l'uscita su 443.

Riallineamento di "Riprova pulizia" (piani 050 e 056): un `CleanupStarted` ricevuto con la postazione `Bloccata` si collega al `RetryCleanup` del gestore scelto da `Commands/RetryCleanupCorrelation.cs`. Un comando `Expired` vale solo se era stato consegnato prima della scadenza (`Commands.DeliveredAt`, scritta da `CommandService.MarkDeliveredAsync` alla prima consegna riuscita) e se l'evento arriva entro `ExpiresAt + Agents:MaxClockSkewSeconds + Agents:RetryCleanupExpiredGraceSeconds` (predefinita 60, ammessa 0..600, valore non valido: avvio rifiutato con codice 3). Senza collegamento il log `CleanupStartedWhileBlocked` (1364) riporta il motivo: `no-candidate`, `expired-not-delivered` o `expired-too-late`.

"Riprova pulizia" senza controllo dei reindirizzamenti (piano 076, I-3): `POST /api/stations/{id}/commands` con `type = "RetryCleanup"` accetta il payload facoltativo `{ "skipRedirectionCheck": true|false }` (booleano obbligatorio se l'oggetto c'e', altrimenti 400). Con `false` o senza payload il comando parte senza payload come prima; con `true` il server invia `RetryCleanupPayload(true)` (kind `RetryCleanup`) solo se la postazione e' `Bloccata` (altrimenti 409 `state_not_allowed`) e l'ultimo avviso `CleanupFailed` ha `errorCode = profile-redirected` (altrimenti 409 `skip_not_applicable`), e scrive nell'audit `CommandIssued` con `skipRedirectionCheck: true` e `RetryCleanupRedirectionCheckSkipped`. La correlazione con `CleanupStarted` non guarda il payload.
