# Installazione del server sul tablet (Surface Pro 5)

Guida manuale della M2 (Q12): lo script di installazione arriva in Fase 2 (NF-08). I passi si eseguono **solo sul tablet, dall'utente** (o da Max con l'utente), mai sul PC di sviluppo (`CLAUDE.md`, "Cose che puoi fare solo con l'utente"). PowerShell 7 **come amministratore**, salvo dove indicato.

Piani che estendono questa guida: 008 (certificato e DPAPI), 010 (registrazione agenti e CLI admin), 014 (Wake-on-LAN), 015 (backup), 016 (operatori del pannello, PIN e `<dati>\keys\`), 019 (catalogo giochi e storage media `<dati>\media\`), 020 (serving SPA del pannello e CSP). Requisiti: SV-01, SV-04, SV-05, SC-13, SC-14, PN-10, PN-12, PN-13, PN-14, FE-11, MN-03.

| Valore | Predefinito | Dove si cambia |
| --- | --- | --- |
| Nome del servizio e sorgente dell'Event Log | `UnderdomeServer` | `Service:Name` |
| Indirizzo di ascolto | `https://0.0.0.0:5443` | `Kestrel:Endpoints:Https:Url` |
| Cartella dei dati | `%ProgramData%\Underdome\Server` | `Storage:DataDirectory` |
| Cartella del programma | `C:\Program Files\Underdome\Server\` | solo in questa guida |
| IP e nome del tablet nel certificato | nessuno (**obbligatorio**) | `Tls:SubjectAlternativeNames` |
| Vincoli della CA: subnet della sala e nomi del tablet (D-32) | nessuno (**obbligatorio**) | `Tls:PermittedSubnets`, `Tls:PermittedDnsNames` (passo 3) |
| ACL ristretta delle cartelle dei dati e dei certificati (D-31) | `true` (**obbligatorio** fuori da sviluppo) | `Storage:RestrictAcl` |
| Cartella dei certificati | `certs` (dentro la cartella dei dati) | `Tls:CertificateDirectory` |
| Durata CA / certificato del server / rinnovo | 3650 / 825 / 60 giorni | `Tls:RootValidityDays`, `Tls:ServerValidityDays`, `Tls:RenewBeforeDays` |
| Avviso di scadenza della CA | 365 giorni prima | `Tls:RootExpiryWarningDays` |
| Fuso orario della sala | `Europe/Rome` | `Server:TimeZone` |
| Ora del backup giornaliero | `05:00` (ora di Roma) | `Backup:DailyAtLocalTime` |
| Destinazione del backup (chiavetta) ed etichetta del volume | nessuna (solo copia locale) | `Backup:Destination`, `Backup:ExpectedVolumeLabel` (passo 12) |
| Conservazione: chiavetta / copia locale / copie pre-migrazione | 30 (minimo) / 7 / 90 giorni | `Backup:RetentionDays`, `Backup:LocalRetentionDays`, `Backup:PreMigrationRetentionDays` |
| Codice di registrazione agenti: validità / limite per IP / globale | 10 minuti / 5 per IP e 25 globali ogni 60 s | `Agents:EnrollmentCodeLifetimeMinutes`, `Agents:EnrollRateLimit:PermitLimit`, `GlobalPermitLimit`, `WindowSeconds` |
| Presenza e token agenti: heartbeat / offline / rivalidazione | 10 s / 30 s / 30 s | `Agents:HeartbeatIntervalSeconds`, `Agents:OfflineAfterSeconds`, `Agents:TokenRevalidationSeconds` |
| Eventi degli agenti: dimensione massima lotto / tolleranza orologio nel futuro | 200 eventi / 120 s | `Agents:MaxEventsPerBatch`, `Agents:MaxClockSkewSeconds` |
| Riallineamento di "Riprova pulizia" scaduto: intervallo massimo dopo la scadenza (oltre la tolleranza dell'orologio) | 60 s (0..600) | `Agents:RetryCleanupExpiredGraceSeconds` |
| Segnalazioni agenti (`ReportAlert`): limite per postazione | 30 ogni 60 s | `Agents:AlertRateLimit:PermitLimit`, `Agents:AlertRateLimit:WindowSeconds` |
| Scadenza comandi agli agenti: interattivi / spegnimento-manutenzione / controllo | 30 s / 600 s / 5 s | `Commands:DefaultExpirySeconds`, `Commands:ExpiryOverridesSeconds`, `Commands:SweepIntervalSeconds` |
| Controllo scadenza richieste di accesso | 5 s | `AccessRequests:SweepIntervalSeconds` |
| Wake-on-LAN: porta UDP / ripetizioni / pausa tra invii | 9 / 3 / 100 ms | `Wake:Port`, `Wake:Repeat`, `Wake:RepeatDelayMilliseconds` |
| Wake-on-LAN: indirizzi broadcast di riserva | nessuno (broadcast diretto dalla sottorete, poi `255.255.255.255`) | `Wake:BroadcastAddresses` |
| Wake-on-LAN: controllo sveglie / recupero / controllo timeout | 30 s / 10 min / 5 s (timeout accensione: `Wake.TimeoutSeconds` = 180 s nel database) | `Wake:ScheduleCheckSeconds`, `Wake:ScheduleGraceMinutes`, `Wake:MonitorIntervalSeconds` |
| Chiavi del pannello (Data Protection + pepper PIN DPAPI, D-31, Q42) | `keys` (dentro la cartella dei dati, esclusa dai backup) | `Panel:Auth:KeysDirectory` |
| PIN operatore: lunghezza / iterazioni PBKDF2-SHA256 | 6–8 cifre / 600 000 iterazioni (minimo 100 000) | `Panel:Auth:MinPinLength`, `MaxPinLength`, `Pbkdf2Iterations` |
| Blocco login operatore: tentativi / passi progressivi | 5 errori / `[1, 5, 15, 60]` minuti | `Panel:Auth:MaxFailedAttempts`, `Panel:Auth:LockoutMinutesSteps` |
| Limite di frequenza login operatore: per IP / globale / finestra | 10 per IP / 30 globali ogni 60 s | `Panel:Auth:LoginRateLimit:PermitLimit`, `GlobalPermitLimit`, `WindowSeconds` |
| Catalogo media (copertine e loghi, Q49): cartella / dimensione massima / lato massimo | `media` (dentro la cartella dei dati, coerente con `Backup:MediaDirectory`) / 5 MB (`5242880` byte) / `4096` px | `Catalog:MediaDirectory`, `Catalog:MaxMediaBytes`, `Catalog:MaxImageDimensionPx` |
| Serving SPA del pannello (Q51): attivo / cartella del bundle `web/panel/dist` | `true` / `panel` (relativa alla cartella dell'eseguibile; se la cartella non esiste l'avvio prosegue senza SPA) | `Panel:ServeStaticPanel`, `Panel:StaticRoot` |

Il server **non parte** se trova un endpoint `http://`, nessun endpoint in `Kestrel:Endpoints`, oppure `urls`, `ASPNETCORE_URLS`, `DOTNET_URLS`, `ASPNETCORE_HTTP_PORTS`/`HTTPS_PORTS` valorizzati (SC-13). Non usa User Secrets: i segreti stanno cifrati con DPAPI (MN-03, piano 008).

Codici di uscita (D-30): `0` arresto normale, `1` errore non gestito (EventId 1000), `2` porta occupata (EventId 1001), `3` server non avviabile per configurazione o dati. Con il codice 3 l'Event Log indica la causa:

| EventId | Causa | Dove guardare |
| --- | --- | --- |
| 1002 | configurazione non valida (`appsettings*.json`) | messaggio dell'evento, passo 3 |
| 1003 | il server si è trovato in ascolto su un indirizzo non HTTPS | passo 3 |
| 1012 | cartella dei dati leggibile da `Users`, `Authenticated Users` o `Everyone` | passo 6 |
| 1020 | database non inizializzabile (file danneggiato, migrazione fallita, `seed.json` non valido) | piano 009, passo 12.3 |
| 1034 | file dei certificati non utilizzabili | passo 11, punto 6 |
| 1037 | cartella `certs\` o file `.dpapi` leggibili da gruppi ampi | passo 6 |
| 1039 | la CA esistente ha vincoli di nome diversi da `Tls:PermittedSubnets`/`Tls:PermittedDnsNames` | passo 11, punto 6 |
| 1400 | `keys\pin-pepper.dpapi` non decifrabile o danneggiato (non viene rigenerato, D-30) | passo 15 |
| 1401 | cartella `keys\` o file `.dpapi`/`.xml` leggibili da gruppi ampi (D-31) | passo 6 |

Con 1012, 1020, 1034, 1037, 1039, 1400 e 1401 compare subito dopo anche l'`Error` 1004 "Avvio interrotto" con il codice di uscita.

Il server **non parte** nemmeno se `Tls:SubjectAlternativeNames`, `Tls:PermittedSubnets` o `Tls:PermittedDnsNames` sono vuoti, se un SAN è fuori dai vincoli, se `Tls:Mode` è `DevelopmentCertificate` (ammesso solo in sviluppo), se `Storage:RestrictAcl` è `false` (ammesso solo in sviluppo, D-31) o se la configurazione contiene `Kestrel:Certificates`, un `Certificate` o `SslProtocols` sotto `Kestrel:Endpoints`, oppure `Kestrel:EndpointDefaults:SslProtocols` (certificato e versioni di TLS 1.2/1.3 li fissa il server, piano 008).

## 1. Verifica delle porte di Pancafè (Q07, SV-05, D-25)

Con **Pancafè avviato**, in PowerShell (anche non amministratore):

```powershell
Get-NetTCPConnection -State Listen |
    Sort-Object LocalPort |
    Select-Object LocalAddress, LocalPort, OwningProcess,
        @{ n = 'Process'; e = { (Get-Process -Id $_.OwningProcess).ProcessName } }

Get-NetUDPEndpoint |
    Sort-Object LocalPort |
    Select-Object LocalAddress, LocalPort, OwningProcess,
        @{ n = 'Process'; e = { (Get-Process -Id $_.OwningProcess).ProcessName } }
```

- Se `5443` non compare, resta `5443`.
- Altrimenti si sceglie la prima libera tra `5444` e `5449` e la si imposta in `appsettings.Local.json` (passo 3) e nella regola del firewall (passo 7). Nessuna modifica al codice.
- **Annota l'elenco e la porta scelta** nel piano `docs/plans/007-server-host-https-service.md` (§10 Stato).

## 2. Pubblicazione e copia (Q12)

Sul **PC di sviluppo**, dalla radice del repository:

```powershell
dotnet publish src/Underdome.Server -c Release -r win-x64 --self-contained true -o "$env:USERPROFILE\underdome-publish\server"
```

Pubblicazione self-contained: sul tablet non serve il runtime di .NET 10. Copia il contenuto di quella cartella (fuori dal repository) sul tablet in `C:\Program Files\Underdome\Server\` (cartella scrivibile solo dagli amministratori, quindi anche `appsettings.Local.json` è protetto).

> Nota: con `-r win-x64` il ripristino aggiunge una sezione `net10.0/win-x64` ai `packages.lock.json` di `Underdome.Server`, `Underdome.Contracts` e `Underdome.Domain`. Finché la pubblicazione per RID non è stabilizzata (installer, Fase 2) quelle modifiche non si versionano: annullale dopo la pubblicazione (`git restore src/*/packages.lock.json`).

Aggiornamento successivo: `Stop-Service UnderdomeServer`, sostituisci il contenuto della cartella (conservando `appsettings.Local.json`), `Start-Service UnderdomeServer`.

## 3. `appsettings.Local.json` (obbligatorio per il certificato)

Copia `appsettings.Local.json.example` del repository in `C:\Program Files\Underdome\Server\appsettings.Local.json` accanto all'eseguibile e togli il commento alle righe necessarie. **Nessun segreto in questo file.** Ogni endpoint deve essere `https://`.

- **Sempre**: `Tls:SubjectAlternativeNames` con l'**IP fisso** del tablet (prenotazione DHCP sul modem, Q15) e il **nome del computer** (`$env:COMPUTERNAME`), cioè gli indirizzi con cui agenti e telefono raggiungono il server (piano 008, D-24).
- **Sempre**: i **vincoli della CA** (D-32). La CA viene installata come radice sul telefono del gestore: con i vincoli può firmare solo per la rete della sala e per il tablet, quindi chi ne rubasse la chiave non potrebbe intercettare altri siti.
  - `Tls:PermittedSubnets`: la **subnet della sala** in notazione CIDR, con l'indirizzo di rete (es. `192.168.1.0/24`, non `192.168.1.10/24`). La ricavi con `Get-NetIPAddress -AddressFamily IPv4 | Where-Object PrefixOrigin -ne WellKnown` (indirizzo e `PrefixLength` della scheda della sala).
  - `Tls:PermittedDnsNames`: il **nome del tablet** (lo stesso dei SAN). Un nome vale anche per i suoi sottodomini (`sala.lan` copre `tablet.sala.lan`); non usare nomi generici come `lan` o `local`.
  - Ogni voce di `Tls:SubjectAlternativeNames` deve stare dentro i vincoli, altrimenti il servizio non parte (EventId 1002).

  Esempio:

  ```json
  {
    "Tls": {
      "SubjectAlternativeNames": [ "192.168.1.10", "UNDERDOME-TABLET" ],
      "PermittedSubnets": [ "192.168.1.0/24" ],
      "PermittedDnsNames": [ "UNDERDOME-TABLET" ]
    }
  }
  ```

  Gli agenti si collegano all'IP. Se in seguito l'IP o il nome cambiano **dentro i vincoli**, aggiorna i SAN e riavvia il servizio: il certificato del server si rinnova da solo con la **stessa CA**, quindi telefono e agenti non vanno toccati. I **vincoli** invece sono scritti nella CA quando nasce: se cambi subnet o nome fuori dai vincoli serve una **nuova CA** (passo 11, punto 6). Scegli quindi subnet e nome definitivi prima del primo avvio.
- Solo se serve: porta (passo 1) e cartella dei dati.

## 4. Sorgente dell'Event Log (Q13)

```powershell
# PowerShell 7 (New-EventLog esiste solo in Windows PowerShell 5.1)
if (-not [System.Diagnostics.EventLog]::SourceExists('UnderdomeServer')) {
    [System.Diagnostics.EventLog]::CreateEventSource('UnderdomeServer', 'Application')
}
# In alternativa, da Windows PowerShell 5.1:  New-EventLog -LogName Application -Source UnderdomeServer
```

Se hai cambiato `Service:Name`, usa lo stesso nome.

## 5. Servizio di Windows (Q10, SV-01)

```powershell
sc.exe create UnderdomeServer binPath= "\"C:\Program Files\Underdome\Server\Underdome.Server.exe\"" obj= "NT SERVICE\UnderdomeServer" start= auto DisplayName= "Underdome LAN – Server"
sc.exe description UnderdomeServer "Server di gestione della sala Underdome LAN: postazioni, sessioni e conto (solo LAN, HTTPS)."
sc.exe failure UnderdomeServer reset= 86400 actions= restart/5000/restart/30000/restart/60000
sc.exe failureflag UnderdomeServer 1
```

- Account virtuale `NT SERVICE\UnderdomeServer`: privilegi minimi, non `LocalSystem`; niente password da gestire.
- Avvio automatico, non ritardato: gli agenti devono trovarlo subito.
- Ripristino dopo 5 s, 30 s, 60 s, azzerato dopo un giorno; `failureflag 1` fa scattare il ripristino anche quando il processo esce con un codice diverso da 0 (porta occupata, configurazione non valida).
- Da verificare (Q34, piano 015): che l'account virtuale possa scrivere sulla chiavetta del backup (passo 12).

## 6. Cartella dei dati (piano 007, par. 5.4)

Non va creata a mano: la crea il servizio al primo avvio (passo 8) con un'ACL **senza ereditarietà** e controllo completo solo a `SYSTEM`, `BUILTIN\Administrators` e `NT SERVICE\UnderdomeServer`. Dopo il primo avvio verifica:

```powershell
icacls "$env:ProgramData\Underdome\Server"
```

Atteso: solo le tre identità, con `(OI)(CI)(F)`, nessuna riga `(I)` ereditata, nessun `Users`, `Authenticated Users` o `Everyone`. Stessa ACL per la sottocartella `certs\`, che il servizio crea a sua volta con l'ACL ristretta (D-31):

```powershell
icacls "$env:ProgramData\Underdome\Server\certs"
icacls "$env:ProgramData\Underdome\Server\certs\*.dpapi"
icacls "$env:ProgramData\Underdome\Server\keys"
icacls "$env:ProgramData\Underdome\Server\keys\*.dpapi"
```

Il servizio **non modifica** mai un'ACL esistente, ma a ogni avvio la controlla (D-31): se la cartella dei dati, `certs\` (o la cartella indicata in `Tls:CertificateDirectory`, anche fuori dalla cartella dei dati), `keys\` (`Panel:Auth:KeysDirectory`, che contiene `pin-pepper.dpapi` e le chiavi Data Protection per i cookie di sessione) o un file `.dpapi`/`.xml` sono leggibili da `Users`, `Authenticated Users` o `Everyone`, **il servizio non parte** (codice 3, EventId 1012 per la cartella dei dati, 1037 per i certificati, 1401 per `keys\`). Con DPAPI `LocalMachine` chiunque legga un `.dpapi` sulla macchina ha la chiave della CA o il pepper dei PIN. Per ripristinare l'ACL (PowerShell amministratore, servizio fermo):

```powershell
$data = "$env:ProgramData\Underdome\Server"
icacls $data /inheritance:r /grant:r "SYSTEM:(OI)(CI)F" "Administrators:(OI)(CI)F" "NT SERVICE\UnderdomeServer:(OI)(CI)F"
icacls $data /remove:g Users "Authenticated Users" Everyone /T
icacls "$data\certs\*.dpapi" /reset   # i file riprendono l'ACL della cartella
icacls "$data\keys\*" /reset          # anche pin-pepper.dpapi e le chiavi Data Protection
```

`Storage:RestrictAcl = false` è ammesso solo nell'ambiente di sviluppo: sul tablet il servizio non parte (EventId 1002).

## 7. Firewall (Q08, SV-04)

```powershell
New-NetFirewallRule -DisplayName "Underdome Server (HTTPS)" -Direction Inbound -Protocol TCP -LocalPort 5443 `
    -Profile Private -RemoteAddress LocalSubnet `
    -Program "C:\Program Files\Underdome\Server\Underdome.Server.exe" -Action Allow
```

- Usa la porta scelta al passo 1.
- La rete della sala deve essere di tipo **Privata** (`Get-NetConnectionProfile`); se il tablet è anche su un'altra rete (per esempio Wi-Fi di casa), quella deve restare **Pubblica**, così la regola non la apre.

## 8. Avvio

> Al primo avvio il servizio genera la CA locale e il certificato del server (piano 008) in `C:\ProgramData\Underdome\Server\certs\`: nell'Event Log compare il `Warning` 1030 "Nuova CA generata" con l'impronta SHA-256 della CA, poi l'`Information` 1032 con impronte e scadenza. Se `Tls:SubjectAlternativeNames` o i vincoli (`Tls:PermittedSubnets`, `Tls:PermittedDnsNames`) mancano il servizio non parte (codice 3, EventId 1002): torna al passo 3.

```powershell
Start-Service UnderdomeServer
Get-Service UnderdomeServer
Get-WinEvent -LogName Application -MaxEvents 20 | Where-Object ProviderName -eq 'UnderdomeServer'
```

## 9. Verifica dalla LAN

Da **un altro PC della sala**:

```powershell
Invoke-WebRequest https://<ip-tablet>:5443/health   # atteso: 200, contenuto "ok"
Invoke-WebRequest http://<ip-tablet>:5443/health    # atteso: nessuna risposta HTTP valida
```

(Finché `root.cer` non è installato sul PC di prova, passo 11, la prima riga fallisce con un errore di certificato: è il comportamento atteso. Per una prova veloce prima del passo 11 aggiungi `-SkipCertificateCheck`, mai negli script degli agenti.)

## 10. Riavvio senza accesso (SV-01, SV-05)

1. Riavvia il tablet e **non** accedere.
2. Da un altro PC ripeti il passo 9: `/health` risponde.
3. Accedi e controlla `Get-Service UnderdomeServer` → `Running`.
4. Avvia Pancafè e verifica che funzioni come prima (nessun conflitto di porte).

Annota l'esito di 1, 9 e 10 nel piano 007 (criterio 12).

## 11. Certificato HTTPS: CA da installare e impronta per gli agenti (piano 008, D-24, SC-13)

Il server usa una **CA locale** generata da lui (ECDSA P-256, 10 anni, serve solo a firmare, con i **vincoli di nome** del passo 3: può firmare solo per la subnet della sala e i nomi del tablet, D-32) e un **certificato del server** firmato dalla CA (825 giorni, rinnovato da solo al riavvio quando mancano meno di 60 giorni o cambiano i SAN). Si installa **una volta** la CA; il rinnovo del certificato del server non richiede nulla. La chiave privata della CA serve solo all'avvio, per firmare: dopo non resta in memoria.

File in `C:\ProgramData\Underdome\Server\certs\` (cartella con l'ACL del passo 6, verificata a ogni avvio):

| File | Contenuto | Segreto |
| --- | --- | --- |
| `root.pfx.dpapi` | CA con chiave privata, cifrata con DPAPI `LocalMachine` | sì: non copiarlo, non funziona su un altro PC |
| `server.pfx.dpapi` | certificato del server con chiave privata, cifrato | sì |
| `root.cer` | CA pubblica, da installare su tablet e telefono | no |
| `root.cer.sha256.txt` | impronta SHA-256 della CA, da fissare negli agenti | no |

1. **`Tls:SubjectAlternativeNames`**, **`Tls:PermittedSubnets`** e **`Tls:PermittedDnsNames`** impostati al passo 3 (IP fisso e nome del tablet, subnet della sala).
2. **Primo avvio** (passo 8), poi copia i file pubblici, da PowerShell amministratore:

   ```powershell
   $dst = "$env:USERPROFILE\Desktop\underdome-ca"
   New-Item -ItemType Directory -Force $dst | Out-Null
   Copy-Item "$env:ProgramData\Underdome\Server\certs\root.cer", "$env:ProgramData\Underdome\Server\certs\root.cer.sha256.txt" $dst
   Get-Content "$dst\root.cer.sha256.txt"   # deve coincidere con l'impronta del Warning 1030 nell'Event Log
   ```

   Copia **solo** questi due file. I `.dpapi` restano dove sono.
3. **Installazione di `root.cer`**
   - **Tablet** (archivio del **computer locale**, PowerShell amministratore):

     ```powershell
     Import-Certificate -FilePath "$env:USERPROFILE\Desktop\underdome-ca\root.cer" -CertStoreLocation Cert:\LocalMachine\Root
     ```

   - **Telefono del gestore**: copia `root.cer` sul telefono (cavo, e-mail a te stesso, chiavetta).
     - Android: Impostazioni → Sicurezza (o "Sicurezza e privacy") → Altre impostazioni di sicurezza → Crittografia e credenziali → Installa un certificato → **Certificato CA** → scegli `root.cer`.
     - iOS/iPadOS: apri `root.cer` → Impostazioni → "Profilo scaricato" → Installa; poi Impostazioni → Generali → Info → **Impostazioni attendibilità certificati** → attiva "Underdome LAN Server CA".
4. **Verifica** dal browser del telefono e del tablet: `https://<ip-tablet>:5443/health` mostra `ok` **senza avvisi** di sicurezza. Ripeti con `https://<nome-tablet>:5443/health` se usi il nome. Annota l'esito nel piano `docs/plans/008-server-certificate-dpapi.md` (§10, criterio 12).
5. **Impronta per gli agenti (M4)**: conserva il contenuto di `root.cer.sha256.txt` (64 caratteri esadecimali). L'installer delle postazioni la scrive nella configurazione dell'agente, che accetta solo un server il cui certificato è firmato da quella CA e contiene l'IP/nome a cui si collega. Non è un segreto, ma deve arrivare agli agenti da una fonte fidata (questa copia, non dalla rete).
6. **Cambio di tablet, cartella `certs\` persa o file danneggiati** (Q17: `certs\` non è nel backup, i `.dpapi` non funzionano su un altro PC).
   - Se i file ci sono ma non sono utilizzabili (copia da un altro PC, file modificati) il servizio **non parte** e **non rigenera** nulla: Event Log `Critical` 1034 "Certificati TLS … non utilizzabili" ed `Error` 1004, codice di uscita 3. Così l'impronta negli agenti non cambia di nascosto.
   - Se la CA esistente non ha i vincoli configurati (CA creata prima di D-32, oppure subnet o nomi cambiati al passo 3) il servizio **non parte**: `Critical` 1039 "La CA … non ha i vincoli di nome configurati", con i vincoli della CA e quelli della configurazione. Rimetti i vincoli di prima oppure, se il cambio è voluto, crea una nuova CA (punto successivo).
   - Per ripartire con una **nuova CA**: `Stop-Service UnderdomeServer`, poi **rinomina** la cartella **dentro** la cartella dei dati (`Rename-Item "$env:ProgramData\Underdome\Server\certs" "certs-vecchia-$(Get-Date -Format yyyyMMdd)"`) oppure cancellala, `Start-Service UnderdomeServer`. **Non spostare mai `certs\` né copiare i `.dpapi` fuori dalla cartella dei dati** (chiavetta, Desktop, altre cartelle): fuori dall'ACL ristretta la chiave della CA diventa leggibile da altri utenti del tablet. Cancella la cartella rinominata appena la nuova CA funziona. Poi ripeti i punti 2–5: reinstalla il nuovo `root.cer` su tablet e telefono (rimuovi il vecchio: `certlm.msc` → Autorità di certificazione radice attendibili → "Underdome LAN Server CA" con la data vecchia) e aggiorna l'impronta negli 11 agenti.
   - Se si perde solo `server.pfx.dpapi`, `root.cer` o `root.cer.sha256.txt`, il servizio li ricrea dalla CA esistente: nessuna reinstallazione.
   - Rinnovo della CA (dopo 10 anni): stessa procedura della nuova CA, pianificata prima della scadenza. Un anno prima (`Tls:RootExpiryWarningDays`, 365 giorni) compaiono ogni giorno un `Warning` 1040 nell'Event Log e un avviso "certificato in scadenza" nel pannello. Nell'ultimo periodo il certificato del server scade insieme alla CA e non si rinnova più al riavvio: serve la nuova CA.
7. **Scadenza**: se il servizio resta acceso per settimane senza riavvii, a 60 giorni dalla scadenza del certificato del server compaiono un `Warning` 1035 nell'Event Log e un avviso "certificato in scadenza" nel pannello: basta riavviare il servizio (`Restart-Service UnderdomeServer`).
8. **Nessuna revoca**: non esiste una lista di revoca per il certificato del server. Se sospetti che la chiave del server o della CA sia stata copiata (tablet rubato o compromesso, `.dpapi` usciti dalla cartella dei dati), l'unica difesa è una **nuova CA** (punto 6): reinstalla `root.cer` su tablet e telefono, **rimuovi la vecchia CA** da entrambi e aggiorna l'impronta negli 11 agenti. Finché la vecchia CA resta installata o fissata, un certificato firmato con la chiave rubata viene accettato (solo per la subnet e i nomi dei vincoli, D-32).
9. **Controllo delle chiavi del servizio** (collaudo e dopo qualche settimana): il certificato del server è caricato con i flag predefiniti, quindi Windows tiene la sua chiave in un contenitore del profilo dell'account `NT SERVICE\UnderdomeServer`, che si cancella alla chiusura. Dopo 3–4 riavvii del servizio controlla che i file non si accumulino (PowerShell amministratore):

   ```powershell
   Get-ChildItem "$env:SystemRoot\ServiceProfiles\UnderdomeServer\AppData\Roaming\Microsoft\Crypto\Keys" -Force -ErrorAction SilentlyContinue | Measure-Object
   ```

   Atteso: numero di file stabile (0 o 1) tra un riavvio e l'altro. Se cresce a ogni riavvio, annotalo nel piano 008 (§10).

## 12. Backup giornaliero e ripristino (piano 015, SV-03, Q33–Q35)

Ogni giorno alle `Backup:DailyAtLocalTime` (ora di Roma) il servizio copia il database con `VACUUM INTO` in `C:\ProgramData\Underdome\Server\backups\underdome-<aaaaMMgg-hhmmss>.db` (ora di Roma nel nome), lo verifica (`integrity_check`, conteggi di sessioni ed eventi, SHA-256 in `<nome>.db.sha256`) e, se la chiavetta è quella giusta, lo copia e lo riverifica su `Backup:Destination` insieme alla cartella `media\` (solo i file nuovi). All'avvio, se l'ultimo backup riuscito ha più di 24 ore (o non ce n'è nessuno), ne fa uno dopo 120 secondi. La cartella `certs\` e la cartella `keys\` (`pin-pepper.dpapi` e chiavi Data Protection) **non** sono mai nel backup (Q17, Q42, passi 11.6 e 15).

- Conservazione: 30 giorni sulla chiavetta, 7 nella copia locale (un file più vecchio si cancella solo se restano almeno altrettanti backup più recenti, così con la chiavetta assente per giorni lo storico non si perde); 90 giorni per le copie `pre-migration-*`, tenendo sempre almeno l'ultima. I file con un nome diverso non vengono mai toccati.
- Chiavetta assente, con un'altra etichetta o con la cartella mancante: solo copia locale, **nessun file scritto altrove**, avviso `BackupDestinationMissing` (al più uno al giorno). Spazio insufficiente (meno del doppio del file) o errore di copia: avviso `BackupFailed` (al più uno al giorno). Ogni esito è nel registro (`AuditEntries`, `BackupSucceeded`/`BackupFailed`) e nell'Event Log (EventId 1150 riuscito, 1151 fallito, 1152 destinazione non disponibile).
- **La chiavetta non è cifrata (Q35)**: va tenuta al sicuro come la cassa.

### 12.1 Preparazione della chiavetta (una volta)

1. Chiavetta dedicata, formattata exFAT (o NTFS), con **etichetta** `UNDERDOME-BK`: Esplora file → tasto destro sull'unità → Rinomina, oppure `Set-Volume -DriveLetter E -NewFileSystemLabel UNDERDOME-BK`.
2. Crea la cartella `E:\UnderdomeBackup` (con la lettera assegnata alla chiavetta).
3. In `appsettings.Local.json` (passo 3):

   ```json
   { "Backup": { "Destination": "E:\\UnderdomeBackup", "ExpectedVolumeLabel": "UNDERDOME-BK" } }
   ```

   Se Windows assegna un'altra lettera, aggiorna `Destination`: con l'etichetta impostata il server non scrive mai su una chiavetta diversa.
4. **Permessi (Q10)**: exFAT e FAT32 non hanno ACL, quindi l'account `NT SERVICE\UnderdomeServer` può scrivere. Su NTFS concedi la scrittura sulla cartella:

   ```powershell
   icacls "E:\UnderdomeBackup" /grant "NT SERVICE\UnderdomeServer:(OI)(CI)M"
   ```

### 12.2 Collaudo sul tablet (con l'utente, piano 015 par. 5.6)

1. Chiavetta inserita, etichetta e `appsettings.Local.json` come in 12.1.
2. Verifica i permessi dell'account del servizio (12.1 punto 4).
3. Imposta temporaneamente `Backup:DailyAtLocalTime` a qualche minuto dopo l'ora attuale, `Restart-Service UnderdomeServer`, attendi l'orario e controlla:

   ```powershell
   Get-ChildItem "$env:ProgramData\Underdome\Server\backups", "E:\UnderdomeBackup" | Sort-Object LastWriteTime | Select-Object -Last 4
   Get-WinEvent -LogName Application -MaxEvents 30 | Where-Object { $_.ProviderName -eq 'UnderdomeServer' -and $_.Id -in 1150, 1151, 1152 }
   ```

4. Togli la chiavetta e ripeti: la copia locale c'è, sulla chiavetta (reinserita) non è comparso nulla di nuovo, nell'Event Log c'è il 1152 e nel database l'avviso `BackupDestinationMissing`.
5. Prova di ripristino **su una copia** (12.3, con una cartella dati di prova, mai sul database vero).
6. Rimetti `DailyAtLocalTime` a `05:00` (o togli la riga) e riavvia. Annota l'esito nel piano `docs/plans/015-daily-backup.md` (§10, criterio 9).

### 12.3 Ripristino manuale (par. 5.5)

1. Ferma il servizio: `Stop-Service UnderdomeServer`.
2. Sposta il database attuale (con i file `-wal` e `-shm`) in una cartella di riserva, **non cancellarlo**:

   ```powershell
   $data = "$env:ProgramData\Underdome\Server"
   $riserva = "$data\db-riserva-$(Get-Date -Format yyyyMMdd-HHmmss)"
   New-Item -ItemType Directory $riserva | Out-Null
   Move-Item "$data\db\underdome.db*" $riserva
   ```

3. Scegli il backup (dalla chiavetta o da `backups\`) e verifica lo SHA-256:

   ```powershell
   $backup = "E:\UnderdomeBackup\underdome-20261210-050000.db"
   (Get-FileHash $backup -Algorithm SHA256).Hash -eq (Get-Content "$backup.sha256").Trim()   # deve dare True
   ```

   Se dà `False`, scegli un altro backup.
4. Copialo come database: `Copy-Item $backup "$data\db\underdome.db"`.
5. Avvia il servizio: `Start-Service UnderdomeServer`. Le migrazioni mancanti si applicano da sole (piano 009), con una copia `pre-migration-*` in `backups\`.
6. Controlla `https://<ip-tablet>:5443/health` (200 `ok`) e l'ultimo `AuditEntry` (o l'Event Log 1024 "Database pronto").
7. Dopo un ripristino gli agenti possono avere eventi già confermati che il server non ha più: il piano 013 lo rileva (`sequence-ahead`) e lo segnala nel pannello. Controlla le sessioni aperte prima di riaprire la sala.

La prova del collaudo (12.2 punto 5) si fa allo stesso modo ma su una copia: servizio fermo, cartella dati di prova indicata con `Storage:DataDirectory` in un `appsettings.Local.json` temporaneo, oppure aprendo il backup con un visualizzatore SQLite in sola lettura.

## 13. Registrazione delle postazioni e gestione token (piano 010, SC-13, D-29)

Finché non c'è il pannello di gestione (M3), la generazione dei codici monouso di registrazione e la revoca dei token si eseguono sul tablet dalla riga di comando di amministrazione (`Underdome.Server.exe admin …`), **solo da PowerShell o prompt aperto come amministratore** (altrimenti esce con codice `5`). Il comando legge la stessa configurazione del servizio e accede al database in modalità WAL senza migrare lo schema (il servizio deve essere stato avviato almeno una volta).

```powershell
$server = "C:\Program Files\Underdome\Server\Underdome.Server.exe"

# Genera un codice monouso XXXX-XXXX (valido 10 minuti, stampato solo su console, mai nei log):
& $server admin enrollment-code --station 1

# Revoca il token della postazione (il servizio chiude l'eventuale connessione entro 30 s):
& $server admin revoke-token --station 1

# Elenco delle postazioni con stato e connettività stimata dal database:
& $server admin stations

# Accensione Wake-on-LAN (postazione registrata oppure MAC diretto per collaudo):
& $server admin wake --station 1
& $server admin wake --mac AA-BB-CC-DD-EE-FF
& $server admin wake --mac AA-BB-CC-DD-EE-FF --broadcast 192.168.1.255

# Guida ai comandi:
& $server admin help
```

Codici di uscita della CLI: `0` riuscito, `1` operazione non riuscita (es. MAC mancante, postazione disabilitata o errore di rete), `3` database non trovato o non aggiornato (avvia prima il servizio), `4` postazione inesistente, `5` processo non elevato, `64` argomenti non validi.

### 13.1 Collaudo sul tablet e sul PC pilota (criterio 14 del piano 010)

Prima dell'agente reale (M4) è possibile provare registrazione, pinning della CA, `Hello` e `Heartbeat` con lo strumento di sviluppo `tools/Underdome.FakeAgent`:

1. Sul tablet (PowerShell amministratore, con il servizio `UnderdomeServer` avviato): genera il codice per la postazione di prova con `& $server admin enrollment-code --station 1`.
2. Copia `root.cer` (passo 11, punto 2) sul PC pilota.
3. Sul PC pilota avvia `Underdome.FakeAgent` puntando all'IP del tablet e alla CA pubblica (mai `--trust-dev-certificate` fuori da `localhost`):

   ```powershell
   .\Underdome.FakeAgent.exe --server https://<ip-tablet>:5443 --code XXXX-XXXX --ca .\root.cer
   ```

4. Atteso: registrazione riuscita (`Token ricevuto (non mostrato)`), `Online` con tariffa e minimo della postazione, heartbeat ogni 10 s; sul tablet `& $server admin stations` mostra la postazione `online` con IP, MAC e versione; revocando con `admin revoke-token --station 1`, la connessione si chiude entro `Agents:TokenRevalidationSeconds` (30 s). Annota l'esito nel piano `docs/plans/010-agent-enrollment-hub-auth.md` (§10, criterio 14).

## 14. Wake-on-LAN e collaudo sul PC pilota (piano 014, WL-01..04, Q30–Q32)

Il server invia il magic packet (102 byte) in UDP sulla LAN (predefinito: porta `9`, `3` invii a distanza di `100 ms`). Per una postazione registrata calcola il broadcast diretto della sottorete dalla scheda di rete attiva del tablet che corrisponde a `LastIp` (es. `192.168.1.255`); se nessuna scheda corrisponde o `LastIp` manca, usa `Wake:BroadcastAddresses`; se vuota, `255.255.255.255`. Il server non apre nessuna porta in ascolto per il Wake-on-LAN.

Le sveglie programmate (`WakeSchedules`) usano l'ora della sala (`Server:TimeZone`, `Europe/Rome`): se il server era spento all'ora prevista, recupera la sveglia solo entro `Wake:ScheduleGraceMinutes` (`10` minuti), altrimenti la salta.

### 14.1 Collaudo sul PC pilota (con l'utente, criterio 10 del piano 014)

Esegui questi passi sul **PC pilota** e sul **tablet** (PowerShell amministratore sul tablet):

1. **Prerequisiti WL-04 sul PC pilota**: attiva Wake-on-LAN nel BIOS/UEFI (es. "Wake on PCI-E/LAN", disattiva ErP/Deep Sleep se spegne la scheda di rete); in Windows → Gestione dispositivi → scheda di rete Ethernet → Proprietà → Avanzate attiva **Wake on Magic Packet** e in Risparmio energia attiva **Consenti al dispositivo di riattivare il computer** (solo magic packet); **disattiva Avvio rapido** (`powercfg /h off` da PowerShell amministratore, oppure Pannello di controllo → Opzioni risparmio energia → Specifica comportamento pulsanti di alimentazione).
2. **Annota MAC e IP del PC pilota**:

   ```powershell
   Get-NetAdapter | Select-Object Name, MacAddress
   Get-NetIPAddress -AddressFamily IPv4 | Where-Object PrefixOrigin -ne WellKnown | Select-Object InterfaceAlias, IPAddress, PrefixLength
   ```

3. **Spegni il PC pilota** da Start → Arresta il sistema (non sospensione).
4. **Sul tablet** (prompt o PowerShell aperto come amministratore, con il servizio avviato almeno una volta così il database esiste):

   ```powershell
   & "C:\Program Files\Underdome\Server\Underdome.Server.exe" admin wake --mac <AA-BB-CC-DD-EE-FF>
   ```

   Il comando invia il pacchetto senza modificare la tabella `Stations` e registra una voce `WakeSent` (`via = "cli"`) in `AuditEntries`.
5. **Atteso**: il PC pilota si accende entro ~10 s. Se con `255.255.255.255` non si accende, ripeti passando il broadcast diretto della sottorete (es. `--broadcast 192.168.1.255`) e, se serve in seguito, aggiungi quell'indirizzo in `Wake:BroadcastAddresses` dentro `appsettings.Local.json`.
6. **Prova dopo mancanza di corrente**: con il PC pilota spento, stacca la spina (o l'interruttore dell'alimentatore) per qualche secondo, riattaccala e ripeti il passo 4. Alcune schede madri perdono il WoL finché il PC non viene acceso una volta; annota l'esito e le voci del BIOS usate nel piano `docs/plans/014-wake-on-lan.md` (§10) e nella checklist del pilota (`pilot-pc-checklist`).
7. **In M4, con l'agente installato**: verifica l'accensione da `WakeAsync` (o `admin wake --station <n>` / pannello): con l'agente attivo la postazione passa a `Online` entro 3 minuti (`WakeSucceeded`); con il servizio agente fermo, dopo 3 minuti (`Wake.TimeoutSeconds`) torna `Offline` con avviso `WakeFailed`.

## 15. Operatori del pannello e bootstrap del primo Admin (piano 016, PN-14, SC-14, Q42–Q44)

Il server non ha alcun operatore né PIN predefinito nel codice o in `seed.json` (Q44). I PIN sono solo cifre (6–8 cifre) e vengono salvati come hash PBKDF2-SHA256 (600 000 iterazioni) preceduto da un pepper casuale di 32 byte cifrato con DPAPI `LocalMachine` in `C:\ProgramData\Underdome\Server\keys\pin-pepper.dpapi` (Q42). La cartella `keys\` ospita anche il keyring XML di ASP.NET Core Data Protection (anch'esso protetto con DPAPI `LocalMachine`), ha la stessa ACL ristretta di `certs\` (D-31, passo 6) e **non viene mai copiata nei backup**: senza il tablet gli hash presenti su una chiavetta di backup non sono attaccabili offline.

### 15.1 Creazione del primo amministratore sul tablet

Dopo il primo avvio del servizio (passo 8, così il database e `keys\pin-pepper.dpapi` esistono), da PowerShell aperto **come amministratore**:

```powershell
$server = "C:\Program Files\Underdome\Server\Underdome.Server.exe"

# Crea il primo amministratore (il PIN viene richiesto due volte senza echo; mai --pin negli argomenti):
& $server admin create-operator --name "Max" --role Admin

# Elenca gli operatori registrati (nome, ruolo, stato, eventuale blocco; mai PIN o hash):
& $server admin operators

# Reimposta il PIN di un operatore, azzera eventuali blocchi e invalida subito i cookie attivi:
& $server admin reset-pin --name "Max"
```

- L'opzione `--pin-stdin` legge il PIN da standard input (utile per script/test); l'argomento `--pin <valore>` è sempre rifiutato (codice `64`, SC-13) per evitare che il PIN compaia nella riga di comando dei processi.
- Fuori da `Development` i comandi richiedono un prompt elevato (altrimenti codice `5`); sul PC di sviluppo (`ASPNETCORE_ENVIRONMENT=Development`) `create-operator`, `reset-pin` e `operators` funzionano anche senza elevazione UAC (Q44).
- Se `keys\pin-pepper.dpapi` è danneggiato o copiato da un altro PC, il servizio non parte (EventId `1400`, codice `3`, D-30) e non lo rigenera da solo. In caso di cambio tablet con ripristino del database (passo 12.3), avvia il servizio sul nuovo tablet (che genera un nuovo pepper) e reimposta i PIN degli operatori con `admin reset-pin --name <nome>`.

## 16. Pannello in tempo reale e avviso orario di sessione (piano 017, PN-01..05, Q47)

- L'hub SignalR del pannello è esposto su `/hubs/panel` (solo HTTPS con cookie di sessione operatore; trasporti WebSockets e ServerSentEvents; nessun metodo mutativo sull'hub).
- La chiave `Sessions:HourlyAlertCheckSeconds` in `appsettings.json` (predefinito `60`, ammesso `1..3600`, validata all'avvio con EventId `1002` / codice `3`) regola la frequenza del monitor `SessionHourlyMonitor`, che emette un avviso `SessionHourly` per ogni ora intera di tempo effettivo fatturabile compiuta (escludendo attesa pre-gioco e pause) solo se l'impostazione in database `Alerts.SessionHourly` è `true`.
- Il server serve la SPA del pannello (`web/panel/dist`) dalla cartella configurata in `Panel:StaticRoot` (validata all'avvio con EventId `1002` / codice `3` quando `Panel:ServeStaticPanel` è `true`; se la cartella non esiste su disco il server registra un evento `Information` e si avvia comunque). Il fallback su `index.html` (`Cache-Control: no-cache`) vale solo per le rotte client `GET`/`HEAD`, mai su `/api/*`, `/hubs/*`, `/agent/*`, `/health` né su path con estensione file; gli asset in `/assets/*` vengono serviti con `Cache-Control: public, max-age=31536000, immutable`.
- Tutte le risposte HTTP includono gli header di sicurezza `X-Content-Type-Options: nosniff`, `X-Frame-Options: DENY`, `Referrer-Policy: no-referrer`, `Permissions-Policy: camera=(), microphone=(), geolocation=(), payment=()` e una Content-Security-Policy rigorosa senza `'unsafe-inline'` (`default-src 'self'; script-src 'self'; style-src 'self'; img-src 'self' data: blob:; font-src 'self'; connect-src 'self' wss:; frame-ancestors 'none'; base-uri 'self'; form-action 'self'; object-src 'none'`; gli endpoint `/api/media/*` mantengono `default-src 'none'`).
