# Progettazione tecnica (M0)

Stato: **approvato dall'utente il 2026-12-09**. Le modifiche architetturali successive vanno riportate qui.
Le scelte che interpretavano o completavano la specifica sono segnate con **[interpretazione]**: sono state decise nella §8 e registrate in `03-decisioni.md` (D-19..D-25).

Convenzioni valide in tutto il documento:
- orari salvati in UTC (`DateTimeOffset`), mostrati in Europe/Rome;
- importi in centesimi interi (`long`), tariffe in centesimi all'ora (`long`), mai `double`;
- identificatori `Guid` (v7, ordinabili nel tempo) salvo dove indicato;
- tutti i parametri (porte, percorsi, minimo, timeout, intervalli) vengono da configurazione o dalla tabella `Settings` (NF-09).

---

## 1. Struttura della soluzione: divisione client/server

Il sistema ha due lati fisici e uno strato condiviso. Il server non apre connessioni verso le postazioni: è l'agente a collegarsi (SignalR cifrato, SC-13); il server invia solo il magic packet di Wake-on-LAN (WL-01).

| Lato | Dove gira | Cartelle | Privilegi |
| --- | --- | --- | --- |
| **Server** | Tablet Surface Pro 5, servizio di Windows | `src/Underdome.Server`, `web/panel` | Servizio di Windows, solo LAN (SV-01, SV-04) |
| **Client (postazione)** | Ognuno degli 11 PC | `src/Underdome.Agent`, `src/Underdome.Shell`, `web/client-ui`, `scripts/lockdown`, `installer` | Agente = SYSTEM; shell e frontend = utente standard (SC-01) |
| **Condiviso** | Compilato in entrambi | `src/Underdome.Contracts`, `src/Underdome.Domain`, `web/design-system` | Nessuna dipendenza da infrastruttura |

### Progetti .NET

| Progetto | Target | Dipende da | Note |
| --- | --- | --- | --- |
| `Underdome.Contracts` | `net10.0` | — | DTO, messaggi, enum di protocollo. Nessuna logica |
| `Underdome.Domain` | `net10.0` | `Contracts` | Macchina a stati, eventi di sessione, calcolo importo. Codice puro |
| `Underdome.Server` | `net10.0` | `Contracts`, `Domain` | ASP.NET Core, SignalR, EF Core + SQLite, servizio di Windows |
| `Underdome.Agent` | `net10.0-windows` | `Contracts`, `Domain` | Worker Service, servizio SYSTEM, P/Invoke solo API ammesse (AG-12) |
| `Underdome.Shell` | `net10.0-windows` (WPF) | `Contracts` | Host WebView2 a schermo intero |
| `Underdome.SessionHost` | `net10.0-windows` | — | Segnaposto senza finestra né P/Invoke, shell di Winlogon dell'utente cliente (piano 069, Q112); la shell vera la avvia sempre l'agente |
| `Underdome.*.Tests` | come il progetto testato | — | xUnit, `[Trait("Req", "XX-NN")]` |

### Dipendenze ammesse

```mermaid
flowchart LR
    subgraph Condiviso
        Contracts[Underdome.Contracts]
        Domain[Underdome.Domain]
        DS[web/design-system]
    end
    subgraph Server["Server (tablet)"]
        Srv[Underdome.Server] --> Contracts
        Srv --> Domain
        Panel[web/panel] --> DS
        Srv -. serve i file statici .-> Panel
    end
    subgraph Client["Client (postazione)"]
        Agent[Underdome.Agent] --> Contracts
        Agent --> Domain
        Shell[Underdome.Shell] --> Contracts
        UI[web/client-ui] --> DS
        Shell -. ospita in WebView2 .-> UI
    end
    Agent <-- "SignalR su HTTPS, aperto dall'agente" --> Srv
    Shell <-- "named pipe locale" --> Agent
```

Regole:
- Server e client non si referenziano mai a vicenda: comunicano solo tramite i tipi di `Underdome.Contracts`.
- `Underdome.Domain` serve al server come fonte di verità (SV-02, TR-02) e all'agente per contare in locale senza server (AG-02, TR-04). Il conto definitivo lo calcola solo il server; quello dell'agente è una stima da mostrare (TR-07).
- `web/client-ui` non chiama il server direttamente: passa da shell → agente → server. La postazione ha un solo canale autenticato.
- La shell non ha privilegi: ogni azione privilegiata è un comando a elenco chiuso validato dall'agente (SC-01).

---

## 2. Modello dei dati (SQLite, EF Core)

Database unico `underdome.db` sul tablet, percorso da configurazione, migrazioni EF Core versionate (mai `EnsureCreated`). Modalità WAL per resistere ai crash (NF-04). Principio: **gli eventi non si modificano né si cancellano**, le correzioni sono nuovi eventi (CV-01, PN-09, NF-06).

```mermaid
erDiagram
    StationProfile ||--o{ Station : "profilo"
    Station ||--o{ StationRate : "tariffe nel tempo"
    Station ||--o{ StationStateEvent : "cambi di stato"
    Station ||--o{ AccessRequest : "richieste"
    Station ||--o{ Session : "sessioni"
    Session ||--o{ SessionEvent : "eventi"
    Station ||--o{ Command : "comandi"
    Station ||--o{ StationInstalledItem : "installati"
    CatalogItem ||--o{ CatalogAssignment : ""
    Station ||--o{ CatalogAssignment : ""
    CatalogItem ||--o{ StationInstalledItem : ""
    MediaFile ||--o{ CatalogItem : "copertina/logo"
    Operator ||--o{ AuditEntry : "autore"
    Station ||--o{ Alert : "avvisi"
```

### Configurazione

| Tabella | Colonne principali | Requisiti |
| --- | --- | --- |
| `Settings` | `Key` (PK), `Value`, `UpdatedAt`, `UpdatedBy` | NF-09. Chiavi iniziali: `Billing.MinimumMinutes` = 30, `AccessRequest.TimeoutSeconds` = 300, `Panel.InactivityMinutes`, `Alerts.SessionHourly` = true, `Wake.TimeoutSeconds` = 180 |
| `StationProfile` | `Id`, `Name` (`Normale`, `Simulatore`), `OverlayCombo`, `ExcludedInputDevicesJson` | PN-13, FE-07, FE-08 |
| `Station` | `Id`, `Number` (unico), `DisplayName`, `ProfileId`, `MacAddress`, `LastIp`, `AgentTokenHash`, `TokenIssuedAt`, `IsEnabled`, `CurrentState`, `StateVersion`, `LastSeenAt`, `AgentVersion` | D-01, WL-01, SC-13, CV-01 |
| `StationRate` | `Id`, `StationId`, `CentsPerHour`, `EffectiveFrom`, `CreatedBy` | TR-01, PN-12. La tariffa corrente è l'ultima con `EffectiveFrom ≤ ora` |
| `WakeSchedule` | `Id`, `StationIdsJson` (vuoto = tutte), `LocalTime`, `DaysOfWeek`, `IsEnabled`, `ThenMaintenance` | WL-02 |

Numero di postazioni, tariffe e profili vivono solo qui: 11 postazioni e 3,00/4,00 €/h sono **dati di seed**, non costanti nel codice (NF-09, D-06).

### Postazioni, stato e richieste

| Tabella | Colonne principali | Requisiti |
| --- | --- | --- |
| `StationStateEvent` | `Id`, `StationId`, `FromState`, `ToState`, `Trigger`, `OccurredAt`, `ActorType` (`Operator`/`Agent`/`System`/`Client`), `ActorId`, `Reason` | CV-01, NF-06 |
| `AccessRequest` | `Id`, `StationId`, `RequestedAt`, `ExpiresAt`, `Status` (`Pending`/`Accepted`/`Rejected`/`Expired`/`Cancelled`), `HandledBy`, `HandledAt`, `SessionId` | CV-03, PN-02 |
| `Command` | `Id`, `StationId`, `Type`, `PayloadJson`, `IssuedAt`, `ExpiresAt`, `IssuedBy`, `Status` (`Pending`/`Delivered`/`Succeeded`/`Failed`/`Expired`), `CompletedAt`, `ErrorCode` | AG-03, NF-02, NF-06 |
| `Alert` | `Id`, `StationId?`, `SessionId?`, `Type`, `CreatedAt`, `AcknowledgedBy`, `AcknowledgedAt`, `DetailsJson` | PN-05, SC-10, TR-06, WL-03 |

### Sessioni e conto

| Tabella | Colonne principali | Requisiti |
| --- | --- | --- |
| `Session` | `Id`, `StationId`, `OpenedAt`, `OpenedVia` (`AccessRequest`/`Panel`), `OpenedBy`, `RateCentsPerHourSnapshot`, `MinimumMinutesSnapshot`, `Status` (`Open`/`Closed`), `ClosedAt`, `AmountCents` (cache del calcolo alla chiusura), `PaymentStatus` (`Unpaid`/`Paid`), `PaidAt`, `PaidBy` | TR-01, TR-02, PN-06, PN-07 |
| `SessionEvent` | `Id` (generato da chi crea l'evento), `SessionId`, `StationId`, `Type`, `OccurredAt`, `Source` (`Server`/`Agent`), `AgentSequence?`, `ActorId?`, `PayloadJson`, `RecordedAt` | TR-03..06, PN-09 |

Tipi di `SessionEvent`: `Opened`, `FirstGameStarted` (payload: `CatalogItemId`, processo), `GameStarted`/`GameStopped` (solo statistiche, non incidono sul conto), `Paused`, `Resumed`, `GapDetected` (payload: `From`, `To`), `GapResolved` (payload: `GapEventId`, `Billable`), `Adjusted` (payload: `Reason` obbligatorio, `NewStart?`, `NewEnd?`, `AmountOverrideCents?`), `CloseRequested`, `Closed`.

Vincoli di idempotenza (TR-04, NF-04):
- `SessionEvent.Id` è chiave primaria: un evento ripetuto con lo stesso `Id` viene ignorato.
- Indice unico su (`StationId`, `AgentSequence`) per gli eventi dell'agente: la riconsegna dopo una riconnessione non crea duplicati.

`MinimumMinutesSnapshot` **[interpretazione]**: come la tariffa (TR-01), anche il minimo in vigore all'apertura si congela nella sessione, così una modifica dal pannello non cambia i conti aperti.

### Catalogo

| Tabella | Colonne principali | Requisiti |
| --- | --- | --- |
| `CatalogItem` | `Id`, `Name`, `Kind` (`Game`/`Launcher`/`App`), `Launcher` (`Steam`/`Epic`/`Riot`/`BattleNet`/`None`), `LaunchCommand`, `LaunchArguments`, `ExecutableMatchersJson` (nomi/percorsi dei processi del gioco), `Description`, `CoverMediaId`, `LogoMediaId`, `Row`, `SortOrder`, `IsEnabled`, `Version` | FE-09, AG-07, AG-09, PN-10 |
| `CatalogAssignment` | `CatalogItemId`, `StationId` (PK composta) | PN-10 |
| `StationInstalledItem` | `StationId`, `CatalogItemId`, `IsInstalled`, `CheckedAt` | FE-10, AG-04 |
| `MediaFile` | `Id`, `Sha256` (unico), `ContentType`, `RelativePath`, `Width`, `Height`, `UploadedAt` | FE-11 |

`CatalogVersion` (in `Settings`) cresce a ogni modifica: l'agente confronta la versione e scarica solo se cambia.

### Operatori e registro

| Tabella | Colonne principali | Requisiti |
| --- | --- | --- |
| `Operator` | `Id`, `Name`, `PinHash` (PBKDF2-SHA256 con sale, ≥ 100 000 iterazioni), `Role` (`Admin`/`Operator`), `IsEnabled`, `FailedAttempts`, `LockedUntil` | PN-14, SC-14 |
| `PanelSession` | `Id` (claim `panel_session_id` nel cookie), `OperatorId`, `CreatedAt`, `LastSeenAt` (ultima richiesta interattiva) | SC-14, PN-14 (piano 029): creata al login, cancellata al logout, alla scadenza per inattività e quando cambia il `SecurityStamp` dell'operatore |
| `AuditEntry` | `Id`, `OccurredAt`, `ActorType`, `ActorId`, `Action`, `TargetType`, `TargetId`, `DetailsJson` | NF-06: conservazione ≥ 12 mesi, nessuna cancellazione prima |

`AuditEntry` registra ogni comando e ogni modifica di configurazione; `StationStateEvent` e `SessionEvent` registrano stati e conteggio. Mai PIN, token o credenziali nei dettagli.

### Fase 2 (solo previste, non nell'MVP)

`MaintenanceAccount` (credenziali di sala cifrate con DPAPI `LocalMachine`, MN-02, MN-03), `UpdateCheck`, `UpdateJob`, `UpdateJobItem` (MN-08..11), `DiscoveredGame` (DL-01..03, PN-11), `AgentRelease` (NF-07).

### Backup (SV-03)

Ogni giorno, a orario configurabile, `VACUUM INTO` su un file con data nella cartella di backup configurata (chiavetta o cartella esterna), più la cartella `media/`. Rotazione con almeno 30 giorni (configurabile). Esito del backup nel registro e avviso se fallisce o se la destinazione manca.

Implementazione (piano 015): `Backup/BackupScheduler.cs` (`BackgroundService`, orario `Backup:DailyAtLocalTime` nel fuso `Server:TimeZone` = `Europe/Rome`, recupero all'avvio se l'ultimo `BackupSucceeded` ha più di `Backup:CatchUpAfterHours`), `Backup/BackupRunner.cs` (`VACUUM INTO` su connessione dedicata senza pool verso un `.tmp` nella copia locale `Backup:LocalDirectory`, verifica `integrity_check` + conteggi di `Sessions`/`SessionEvents` + SHA-256, rinomina; copia verificata su `Backup:Destination` solo se la cartella esiste e il volume ha l'etichetta `Backup:ExpectedVolumeLabel`; `media\` incrementale; mai `certs\`), `Backup/BackupRetention.cs` (rotazione pura sui nomi), `Backup/IFileSystem.cs`. `VACUUM INTO` non si può eseguire dentro una transazione: i conteggi della copia devono stare fra quelli letti subito prima e subito dopo sulla stessa connessione. Il fuso della sala è in `Time/ServerTimeZone.cs` (`Server:TimeZone`), condiviso con le sveglie del piano 014. Ripristino manuale: `docs/guides/server-install.md`, passo 12.3.

---

## 3. Macchina a stati della postazione

Implementata in `Underdome.Domain` come funzione pura `StationStateMachine.Apply(state, trigger) → Result<newState, error>`, usata dal server (autorità) e dall'agente (funzionamento offline). Gli stati sono quelli della specifica, più `Avvio` **[interpretazione]**.

```mermaid
stateDiagram-v2
    [*] --> Spenta
    Spenta --> Avvio: accensione (WoL o manuale)
    Avvio --> Pulizia: nessuna sessione aperta
    Avvio --> SessioneAperta: sessione aperta, nessun gioco (TR-06)
    Avvio --> InGioco: sessione aperta, tempo partito (TR-06)
    Avvio --> Manutenzione: manutenzione richiesta
    Manutenzione --> Pulizia: aggiornamenti finiti
    Pronta --> Manutenzione: entra in manutenzione (gestore)
    Pronta --> RichiestaAccesso: cliente preme "Richiedi accesso"
    RichiestaAccesso --> Pronta: rifiutata / scaduta (5 min) / annullata
    RichiestaAccesso --> SessioneAperta: gestore accetta
    Pronta --> SessioneAperta: gestore apre dal pannello
    SessioneAperta --> InGioco: primo gioco avviato (parte il tempo)
    InGioco --> Chiusura: termina (cliente o gestore)
    SessioneAperta --> Chiusura: termina (si paga il minimo)
    Chiusura --> Pulizia: conto chiuso (vedi D1)
    Pulizia --> Pronta: pulizia riuscita
    Pulizia --> Bloccata: pulizia fallita (avviso)
    Bloccata --> Pulizia: riprova (gestore)
    Bloccata --> Manutenzione: manutenzione (gestore)
    Pronta --> Spenta: spegni
    Manutenzione --> Spenta: spegni
    Bloccata --> Spenta: spegni
    note right of Avvio: AgentRestarted (D-26) da ogni stato tranne Spenta porta in Avvio
```

### Transizioni

| Da | Trigger | A | Chi | Condizioni ed effetti |
| --- | --- | --- | --- | --- |
| Spenta | `AgentStarted` | Avvio | Agente | L'agente decide dal suo journal locale (sotto) |
| Avvio | `BootCompleted(noSession)` | Pulizia | Agente | CV-02: si pulisce sempre prima di Pronta, anche dopo un crash |
| Avvio | `BootCompleted(session)` | SessioneAperta / InGioco | Agente | TR-06: ripresa sessione, evento `GapDetected` |
| Avvio | `BootCompleted(maintenance)` | Manutenzione | Agente | Se c'era un comando di manutenzione pendente o una sveglia programmata con manutenzione |
| Pronta | `AccessRequested` | RichiestaAccesso | Cliente | Crea `AccessRequest` con scadenza (CV-03) |
| RichiestaAccesso | `AccessRejected` / `AccessExpired` / `AccessCancelled` | Pronta | Gestore / Sistema / Cliente | La postazione mostra l'esito (CV-03) |
| RichiestaAccesso | `AccessAccepted` | SessioneAperta | Gestore | Crea `Session` con snapshot di tariffa e minimo |
| Pronta | `SessionOpened` | SessioneAperta | Gestore | Come sopra, `OpenedVia = Panel` |
| SessioneAperta | `FirstGameStarted` | InGioco | Agente | Solo voci `Kind = Game` abilitate e assegnate alla postazione, verificate dal server all'ingestione (TR-03, Q29, Q63; piano 035). Le altre (launcher, app, voce nulla, sconosciuta, disabilitata, non assegnata) si salvano come `GameStarted` senza trigger né rifiuto, con voce di registro `SessionGameStartedNotBillable` e motivo (Q74) |
| SessioneAperta / InGioco | `Paused` / `Resumed` | invariato | Gestore | Pausa come attributo della sessione, non come stato (TR-05) |
| SessioneAperta / InGioco | `SessionEnded` | Chiusura | Cliente / Gestore | Calcolo del conto sul server (PN-06) |
| Chiusura | `BillSettled` | Pulizia | Gestore / Sistema | Vedi domanda D1 |
| Pulizia | `CleanupSucceeded` / `CleanupFailed` | Pronta / Bloccata | Agente | SC-10: fallimento = avviso, niente Pronta |
| Bloccata | `RetryCleanup` / `EnterMaintenance` | Pulizia / Manutenzione | Gestore | **[interpretazione]** la specifica non dice come si esce da Bloccata |
| Pronta / Manutenzione / Bloccata | `Shutdown` | Spenta | Gestore / Sistema | WL-05: chiusura ordinata |
| Manutenzione | `MaintenanceCompleted` | Pulizia | Agente | MN-05: uscita dagli account di sala, poi pulizia |
| Qualunque stato tranne Spenta | `AgentRestarted` | Avvio | Agente | D-26: riavvio imprevisto (crash, blackout); poi `BootDecision` sceglie Pulizia, ripresa della sessione o Manutenzione, con la sessione aperta che vince sulla manutenzione. Tabella completa: 37 transizioni ammesse, con le fonti ammesse per singola transizione (piano 006) |

Ogni transizione rifiutata dalla macchina a stati restituisce un errore tipizzato, non viene applicata ed è registrata. Ogni transizione applicata produce uno `StationStateEvent` (CV-01).

**Connettività** (`Online`, `Offline`, `WakingUp`) è un'informazione separata dallo stato del ciclo di vita: una postazione `InGioco` senza rete resta `InGioco` e conta il tempo in locale (AG-02). `WakingUp` dura dall'invio del magic packet al primo `Hello` o allo scadere di `Wake.TimeoutSeconds` (WL-03).

### Riconciliazione dopo crash e disconnessioni (CV-02, TR-06, NF-04)

L'agente tiene un **journal locale** (SQLite in `%ProgramData%\Underdome\agent.db`, ACL solo SYSTEM e Administrators) con: stato corrente, sessione aperta, eventi non ancora confermati dal server con il loro numero di sequenza, ultimo `CommandId` eseguito, flag `CleanupPending`, `LastAliveAt` aggiornato ogni 30 s (configurabile).

| Guasto | Comportamento |
| --- | --- |
| Crash della **shell** | L'agente la riavvia entro 3 s (AG-08). Stato e tempo non cambiano: stanno nell'agente. |
| Crash o riavvio del **servizio agente** | Al riavvio legge il journal e riprende dallo stesso stato. Se il processo è rimasto giù meno del timeout di heartbeat, nessun buco. |
| **Spegnimento o mancanza di corrente** durante una sessione | Al riavvio: `GapDetected` con `From = LastAliveAt`, `To = avvio`. La sessione riprende (TR-06). Il gestore riceve un avviso e decide con `GapResolved`; di default il buco si fattura (skill `billing-rules`, regola 9). |
| Spegnimento durante **Pulizia** o con `CleanupPending` | Al riavvio la pulizia si ripete prima di Pronta (CV-02). |
| Crash del **server** | Lo stato è nel database. Al riavvio tutte le postazioni sono `Offline` finché non mandano `Hello`; le sessioni continuano perché il tempo si ricava dagli eventi, non da un contatore (TR-04). |
| **Rete persa** | L'agente resta nello stato corrente, accoda gli eventi e si ricollega con backoff (1, 2, 5, 10, 30 s). Al `Hello` comunica l'ultima sequenza confermata e rimanda il resto. |
| Comandi del pannello a postazione offline | Restano `Pending` fino a `ExpiresAt`, poi `Expired`. Il pannello disattiva i comandi che richiedono l'agente e lascia solo Wake-on-LAN. |
| Sessione chiusa dal pannello mentre la postazione è offline | Il server registra `Closed` all'ora della chiusura. Gli eventi dell'agente con orario precedente si applicano; quelli successivi si scartano con avviso. Alla riconnessione l'agente riceve `EndSession`. |

**Orologi.** Nel `Hello` il server restituisce la propria ora; l'agente calcola lo scarto e marca gli eventi con l'ora corretta. Il server rifiuta, con avviso, eventi con orari nel futuro oltre una tolleranza configurabile. Consigliata la sincronizzazione `w32time` delle postazioni sul tablet (da annotare nella checklist del pilota).

---

## 4. Protocollo agente ↔ server

### Trasporto e sicurezza (SC-13)

- **HTTPS** con Kestrel sulla porta configurata (default proposto `5443`, da confrontare con le porte di Pancafè sul tablet, SV-05). Niente HTTP in chiaro, neanche in LAN.
- **Certificato (D-24, piano 008).** Al primo avvio il server genera una **CA locale** (ECDSA P-256, 10 anni, solo per firmare) e un **certificato del server** firmato dalla CA (ECDSA P-256, 825 giorni, SAN da `Tls:SubjectAlternativeNames`), entrambi in PFX cifrati con DPAPI `LocalMachine` (`ISecretProtector`) in `<dati>\certs\`, insieme a `root.cer` (CA pubblica) e `root.cer.sha256.txt` (impronta). Il certificato del server si rinnova da solo al riavvio quando mancano meno di `Tls:RenewBeforeDays` giorni o cambiano i SAN, con la stessa CA; file non decifrabili fermano l'avvio senza rigenerare. La CA ha l'estensione critica `NameConstraints` (D-32) con la subnet della sala e i nomi del tablet (`Tls:PermittedSubnets`, `Tls:PermittedDnsNames`, obbligatori fuori da `Development`); cambiare i vincoli richiede una nuova CA e una CA con vincoli diversi ferma l'avvio. Cartella `certs\` e `.dpapi` con ACL ristretta, verificata a ogni avvio: se leggibili da gruppi ampi il server non parte (D-31). Gli errori di avvio non di configurazione (database, certificati, ACL) hanno un EventId proprio e codice di uscita 3 (D-30). TLS 1.2 e 1.3 (versioni non configurabili). Fuori da `Development` il certificato di sviluppo non si usa mai e i certificati in `Kestrel:*` sono vietati. `root.cer` si installa una volta su tablet e telefono del gestore.
- **Verifica dell'agente (M4).** L'agente non usa l'archivio di certificati di Windows: costruisce la catena con `X509ChainPolicy.TrustMode = CustomRootTrust` e `CustomTrustStore` = la sola CA con l'impronta SHA-256 della propria configurazione (scritta dall'installer), verifica scadenza, uso `serverAuth` e nome/IP del server (SAN), rifiuta tutto il resto. Il rinnovo del certificato del server non tocca gli agenti; la sostituzione della CA (cambio di tablet, cartella `certs\` persa) sì.
- **Registrazione della postazione (piano 010, Q22, D-29).** Dal pannello (M3) o dalla riga di comando amministrativa `Underdome.Server.exe admin enrollment-code --station <n>` (M2, solo da processo elevato, codice stampato solo su console e mai nei log) l'amministratore genera un codice monouso da 8 caratteri Crockford Base32 (`XXXX-XXXX`, validità 10 minuti, sostituisce il precedente). L'agente lo presenta una volta a `POST /agent/enroll` (anonimo, solo HTTPS, `Cache-Control: no-store`, limite 5 tentativi/minuto per IP → `429`; codice errato e scaduto danno la stessa risposta `401` con corpo vuoto) con MAC e versione e riceve un token casuale da 256 bit (Base64url senza `=`). Una nuova registrazione della stessa postazione revoca il token precedente e chiude subito la sua connessione. Il server salva solo l'hash SHA-256 del token; l'agente salva il token cifrato con DPAPI `LocalMachine` nel journal (leggibile solo da SYSTEM).
- **Autenticazione (piano 010, Q23, Q24).** Ogni richiesta e la connessione WebSocket all'hub `/hubs/agent` (solo WebSockets, `EnableDetailedErrors = false`) portano `Authorization: Bearer <token>`; il token in query string (`?access_token=`) viene ignorato per non finirlo nei log di accesso. Il server ricava la postazione esclusivamente dai claim del token (`station_id`, `station_number`): nessun metodo dell'hub accetta un identificativo di postazione come parametro. Una sola connessione attiva per postazione (una seconda connessione con lo stesso token sostituisce la precedente con avviso `AgentConnectionReplaced`). Il token si revoca dal pannello (M3) o da `Underdome.Server.exe admin revoke-token --station <n>` (M2); un servizio in background rivalida gli hash delle connessioni aperte ogni `Agents:TokenRevalidationSeconds` (30 s) e chiude quelle revocate o disabilitate.
- Il server non si fida dei calcoli del client: riceve fatti (eventi) e ricalcola stato e importi.

### Hub `/hubs/agent`

Contratti in `Underdome.Contracts.Agents` (`AgentProtocol.Version = 1`). Prima di un `Hello` valido tutti gli altri metodi rispondono `HubException("hello-required")`; una `ProtocolVersion` diversa da `AgentProtocol.Version` restituisce `HubException("unsupported-protocol")` e chiude la connessione.

**Agente → server**

| Metodo | Contenuto | Risposta |
| --- | --- | --- |
| `Hello(AgentHello)` | `ProtocolVersion`, `AgentVersion`, `MacAddress`, `LocalState`, `OpenSessionId?`, `LastAckedSequence`, `LastExecutedCommandId`, `CatalogVersion`, `BootedAt` | `HelloResponse`: `ServerTime`, `StationConfig` (`StationNumber`, `DisplayName`, `ProfileName`, `OverlayCombo`, `RateCentsPerHour`, `MinimumMinutes`, `HeartbeatIntervalSeconds`, `ExcludedInputDevices?` — in coda, piano 057, FE-07), `CatalogVersion`, `ServerLastSequence`, `PendingCommands`, `ServerState` (stato autorevole della postazione), `OpenSession` (`SessionView?` della sessione aperta) — ultimi due aggiunti in coda (piano 034, Q72) |
| `ReportEvents(EventBatch)` | Eventi `AgentEvent` (`EventId`, `Sequence`, `Type`, `OccurredAt`, `AgentEventPayload?`) | `EventAck(LastSequence, Rejected)` con `RejectedEvent(EventId, Sequence, Reason)` |
| `CommandResult(CommandResultMessage)` | `CommandId`, `Outcome` (`Succeeded`/`Failed`/`Rejected`/`Expired`), `ErrorCode` | — |
| `Heartbeat(StationStatus)` | Stato, app in primo piano, voce del catalogo in esecuzione, uso CPU/RAM dell'agente | — (ogni 10 s, configurabile; senza messaggi per `Agents:OfflineAfterSeconds` = 30 s la postazione passa a `Offline` con avviso `StationOffline` se non era `Off`, Q25) |
| `ReportInstalled(InstalledItems)` | Elenco `CatalogItemId` → installato sì/no | — (FE-10) |
| `ReportAlert(AgentAlert)` | Chiamata staff, pulizia fallita, errori | — (PN-05, AG-04) |

Tipi di evento dell'agente (`AgentEventType`): `StateChanged`, `AccessRequested`, `AccessCancelled`, `FirstGameStarted`, `GameStarted`, `GameStopped`, `CloseRequested`, `CleanupStarted`, `CleanupSucceeded`, `CleanupFailed`, `GapDetected`, `MaintenanceCompleted`.

Payload polimorfici degli eventi (`AgentEventPayload`, elenco chiuso con discriminatore JSON `"kind"`, discriminatore sconosciuto → errore di deserializzazione):
- `StateChangedPayload(AgentStateTrigger Trigger)` (`AgentStarted`, `AgentRestarted`, `BootCompletedNoSession`, `BootCompletedSessionOpen`, `BootCompletedInGame`, `BootCompletedMaintenance`),
- `SessionRefPayload(Guid SessionId)`,
- `GamePayload(Guid SessionId, Guid? CatalogItemId, string ProcessName)`,
- `GapPayload(Guid SessionId, DateTimeOffset From, DateTimeOffset To)`,
- `CleanupFailedPayload(string ErrorCode)`.

**Server → agente**

| Metodo | Contenuto |
| --- | --- |
| `ExecuteCommand(CommandEnvelope)` | `CommandId`, `Type`, `Payload` (`CommandPayload?`), `IssuedAt`, `ExpiresAt` |
| `CatalogChanged(version)` | L'agente scarica `GET /agent/catalog` e le immagini mancanti da `GET /agent/media/{sha256}` |
| `ConfigChanged(StationConfig)` | Tariffa, profilo, combinazione overlay, dispositivi di input esclusi (`ExcludedInputDevices`, in coda, piano 057): inviato a ogni postazione online con il profilo modificato e alla postazione a cui si cambia profilo |
| `SessionUpdated(SessionView)` | Stato della sessione, inizio del tempo, pausa, importo calcolato dal server (per TR-07); in coda `RateCentsPerHourSnapshot` e `MinimumMinutesSnapshot`, tariffa e minimo congelati della sessione, usati dall'agente solo per la stima tra un aggiornamento e l'altro (TR-01, D-23; piano 034, Q72) |

Le aggiunte di Q72 sono in coda ai record posizionali, senza cambio di `AgentProtocol.Version` (nessun agente era installato). Gli enum dell'hub (`StationState`, `CatalogItemKind`, `CatalogLauncher`, …) viaggiano **come numeri**: il formato a stringhe della pipe (§5) si applica sulle proprietà dei contratti della shell, mai sui tipi.

Tipi di comando (`CommandType`, elenco chiuso, AG-03, più `BeginCleanup` secondo D-27): `GrantAccess`, `DenyAccess`, `OpenSession`, `EndSession`, `PauseSession`, `ResumeSession`, `Lock`, `ShowMessage`, `CloseApp`, `Shutdown`, `Restart`, `EnterMaintenance`, `ExitMaintenance`, `RetryCleanup`, `BeginCleanup`.

Payload polimorfici dei comandi (`CommandPayload`, elenco chiuso con discriminatore JSON `"kind"`, discriminatore sconosciuto → errore di deserializzazione):
- `GrantAccessPayload(Guid AccessRequestId, Guid SessionId)`,
- `DenyAccessPayload(Guid AccessRequestId, AccessDenialReason Reason)` (`Rejected`, `Expired`),
- `SessionPayload(Guid SessionId)` (per `OpenSession`, `EndSession`, `PauseSession`, `ResumeSession`, `BeginCleanup`),
- `ShowMessagePayload(string Text)`,
- `CloseAppPayload(Guid CatalogItemId)`.

### Regole di consegna

- **Comandi idempotenti**: l'agente ricorda gli ultimi `CommandId` eseguiti; un comando ripetuto restituisce lo stesso esito senza rieseguirlo. Un comando oltre `ExpiresAt` non si esegue (`Expired`). Scadenze predefinite configurabili: 30 s per i comandi interattivi, 10 minuti per `Shutdown`/`EnterMaintenance`.
- **Eventi idempotenti**: numerati dall'agente con sequenza crescente persistita nel journal; il server li applica in ordine e scarta i duplicati (indice unico); l'agente li toglie dal journal solo dopo l'`Ack`.
- **Reattività** (NF-02): i comandi viaggiano sulla connessione già aperta; obiettivo < 2 s, misurato in M7.

---

## 5. Protocollo shell ↔ agente

Contratti in `Underdome.Contracts.Shell` (piano 034): `ShellProtocol` (`Version = 1`, `MaxMessageBytes = 65536`, codici d'errore), `ShellMessages`, `ShellViews`, `ShellMessageRouting`. Fixture d'oro di ogni messaggio in `tests/fixtures/shell-protocol/<type>.json`, usate da agente, shell e frontend.

- **Trasporto**: named pipe creata dall'agente (SYSTEM); il nome (proposto `Underdome.Shell`) è configurazione (NF-09), non sta nei contratti.
- **Sicurezza della pipe**: ACL esplicita con SYSTEM (controllo completo) e il **SID dell'utente cliente** (lettura/scrittura); accesso negato a `NT AUTHORITY\NETWORK`; nessun altro gruppo. L'agente controlla anche il processo chiamante (`GetNamedPipeClientProcessId`): deve essere l'eseguibile della shell, dal percorso di installazione, nella sessione del cliente. Una sola connessione alla volta.
- **Formato**: messaggi JSON UTF-8 (`System.Text.Json`, `JsonSerializerDefaults.Web`, camelCase) con prefisso di lunghezza a 4 byte, dimensione massima 64 KB, campo discriminatore `type` da un elenco chiuso: un `type` sconosciuto o assente è un errore di deserializzazione, il messaggio viene rifiutato e registrato.
- **Enum come stringhe** sulla pipe (`"outcome":"Rejected"`, `"state":"InGame"`): gli enum nuovi della pipe hanno `JsonStringEnumConverter` sul tipo; quelli condivisi con l'hub (`StationState`, `CatalogItemKind`, `CatalogLauncher`) lo hanno **sulla proprietà** dei record della shell, così sull'hub agente restano numerici (§4).
- **Nessun comando o percorso** dalla shell (AG-07): `LaunchItem` e `CloseItem` portano solo l'id del catalogo; `ShellCatalogItem` non ha comando, argomenti né matcher, e le immagini sono nomi `<sha256>.<ext>` da comporre con `ShellInfo.MediaBaseUrl` (FE-11).

| `type` | Messaggio | Direzione | Inoltrato tra frontend e agente |
| --- | --- | --- | --- |
| `shellHello` | `ShellHello(RequestId, ProtocolVersion, ShellVersion)` | shell → agente | no (solo shell) |
| `getSnapshot` | `GetSnapshot(RequestId)`: stato, sessione, configurazione, catalogo filtrato per installati (FE-09, FE-10) | shell → agente | sì |
| `requestAccess` | `RequestAccess(RequestId)`: evento verso il server (CV-03, D-08) | shell → agente | sì |
| `cancelAccessRequest` | `CancelAccessRequest(RequestId)` | shell → agente | sì |
| `launchItem` | `LaunchItem(RequestId, CatalogItemId)`: l'agente cerca il comando nel **proprio** catalogo e lo avvia nella sessione del cliente con `CreateProcessAsUser` (AG-07) | shell → agente | sì |
| `closeItem` | `CloseItem(RequestId, CatalogItemId)`: chiusura dell'applicazione (AG-10) | shell → agente | sì |
| `endSession` | `EndSession(RequestId)`: il cliente termina la sessione | shell → agente | sì |
| `callStaff` | `CallStaff(RequestId)`: avviso al pannello (PN-05) | shell → agente | sì |
| `foregroundReport` | `ForegroundReport(ProcessId?)`: processo della finestra in primo piano, letto dalla shell (Q61) | shell → agente | no (solo shell) |
| `closeWindowsDone` | `CloseWindowsDone(OperationId, WindowsSignalled)` (Q73) | shell → agente | no (solo shell) |
| `result` | `RequestResult(RequestId, Outcome, ErrorCode?)`: `Accepted`/`Rejected`/`Failed`, codici in `ShellProtocol.ErrorCodes` (CV-03) | agente → shell | sì |
| `snapshot` | `SnapshotResult(RequestId, StationSnapshot)` | agente → shell | sì |
| `stateChanged` | `StateChanged(State, SessionId?)`: cambio di schermata (Blocco, Home, Avvio, Fine sessione, Manutenzione) | agente → shell | sì |
| `sessionTick` | `SessionTickNotification(SessionTick)`: tempo e importo stimato, solo visualizzazione (TR-07) | agente → shell | sì |
| `catalogChanged` | `CatalogChangedNotification(CatalogVersion)`: ricarica del catalogo, immagini da disco locale (FE-11) | agente → shell | sì |
| `launchProgress` | `LaunchProgress(CatalogItemId, Step, ErrorCode?)`: passaggi della schermata Avvio | agente → shell | sì |
| `foregroundChanged` | `ForegroundChanged(ShellInForeground, GameInForeground, CatalogItemId?)`: il frontend sospende animazioni e polling (FE-04, NF-03) | agente → shell | sì |
| `showMessage` | `ShowMessage(Text, ReceivedAt)`: messaggio del gestore | agente → shell | sì |
| `accessRequestChanged` | `AccessRequestChanged(Status)`: `None`/`Pending`/`Rejected`/`Expired`/`Cancelled`/`Accepted` (CV-03) | agente → shell | sì |
| `connectivityChanged` | `ConnectivityChanged(ServerOnline)` | agente → shell | sì |
| `closeWindows` | `CloseWindows(OperationId, ProcessIds)`: chiusura ordinata (Q73) | agente → shell | no (solo shell) |
| `shellInfo` | `ShellInfo(MediaBaseUrl, ProtocolVersion)` | shell → frontend | solo shell → frontend |
| `agentLinkChanged` | `AgentLinkChanged(Connected)` | shell → frontend | solo shell → frontend (piano 066) |

Tipi di supporto: `StationSnapshot(StationNumber, DisplayName, State, ServerOnline, Session?, RateCentsPerHour, MinimumMinutes, AccessRequest, CatalogVersion, Catalog, PendingMessage?, ExcludedInputDevices?)` (`ExcludedInputDevices` in coda, piano 058: dispositivi di input esclusi del profilo, vuoto senza configurazione, FE-07), `SessionTick(SessionId, TimeStarted, IsPaused, EffectiveSeconds, EstimatedAmountCents, IsEstimate, AsOf, IsFinal = false)` (`IsFinal` in coda, piano 058), `ShellCatalogItem(Id, Name, Kind, Launcher, Description, CoverFileName?, LogoFileName?, Row, SortOrder)`, `LaunchStep` (`Requested`, `ProcessStarted`, `LauncherDetected`, `GameDetected`, `Failed`, `TimedOut`). La stima di `SessionTick` usa `Underdome.Domain.Billing.SessionEstimator` con tariffa e minimo congelati di `SessionView` (TR-07, D-23). In `Closing` (piano 058) il tick continua: con la `SessionView` chiusa del server è finale (`IsFinal = true`, `IsEstimate = false`) e copia `EffectiveSeconds` e `AmountCents` del server senza calcoli (TR-02, PN-06); finché il conto non arriva è la stima ferma all'ingresso in `Closing`, con `IsEstimate = true`. In `Closing` si invia solo quando cambia (NF-03); `Cleaning`, `Ready` e gli altri stati non hanno tick. Una `ConfigChanged` che cambia un dato della fotografia (numero, nome, tariffa, minimo, dispositivi esclusi) produce un `catalogChanged` con la versione corrente, così il frontend rilegge la fotografia; `ShellProtocol.Version` invariato.

**Primo piano (Q61, AG-04, FE-04).** L'agente nella sessione 0 non può leggere la finestra in primo piano del cliente: la legge la **shell** (`GetForegroundWindow` + `GetWindowThreadProcessId`, API standard, ogni secondo, inviata solo quando cambia) e la manda con `foregroundReport`; l'agente associa il processo al catalogo, lo mette nell'heartbeat e rimanda `foregroundChanged` al frontend. Il conteggio del tempo (TR-03) non dipende mai dal primo piano.

**Chiusura ordinata (Q73, AG-10, WL-05).** L'agente manda `closeWindows(processIds)`; la shell invia `WM_CLOSE` alle finestre di quei processi e risponde `closeWindowsDone`; dopo `Agent:Close:GraceSeconds` (10 s) l'agente termina quelli ancora aperti.

**Riconoscimento dei processi (Q65, AG-09, TR-03).** I matcher del catalogo hanno tre forme, senza caratteri jolly, confrontate senza distinzione di maiuscole da `Underdome.Domain.Catalog.ExecutableMatcher`: nome del file (`gioco.exe`), percorso completo assoluto locale (`D:\Games\…\gioco.exe`) e cartella terminata da `\` (qualunque `.exe` sotto, con confine di segmento). Massimo 260 caratteri.

**Shell ↔ frontend**: `window.chrome.webview.postMessage` con lo stesso elenco chiuso; la shell inoltra all'agente solo `ShellMessageRouting.FrontendToAgentTypes` e al frontend solo `AgentToFrontendTypes`; `ShellOnlyTypes` non attraversano mai il ponte (tranne `shellInfo` e `agentLinkChanged`, generati dalla shell). `agentLinkChanged` (piano 066) dice al frontend quando la pipe con l'agente cade (`connected: false`) e quando la stretta di mano riesce di nuovo (`connected: true`); la pipe non lo accetta e la shell non lo inoltra mai all'agente. Lo accoda il gestore di `ConnectionChanged` in modo sincrono, sul thread della pipe, quindi `connected: true` precede ogni messaggio della nuova connessione e `connected: false` segue l'ultimo della vecchia; a ogni caricamento della pagina la shell manda `shellInfo` e subito dopo lo stato della pipe registrato dall'ultimo `ConnectionChanged` (un'unica fonte sotto lock, mai `IsConnected` letto a parte; `IFrontendPort.Post` non deve mai bloccare). Con WebView2 sospeso la coda (`FrontendQueue`) tiene solo l'ultimo `sessionTick` e solo l'ultimo `agentLinkChanged` (spostati in fondo; gli stati intermedi si perdono, il frontend si riallinea con la fotografia) e, oltre la capacità, toglie il messaggio più vecchio che non sia un `agentLinkChanged` (piano 066 §12). Alla riconnessione la shell non chiede più la fotografia per conto del frontend (Q107): la chiede il frontend quando riceve `connected: true`. Il frontend si carica da file locali (nessuna navigazione esterna; `NavigationStarting` bloccato fuori dalla cartella dell'app; DevTools e menu contestuale disattivati).

**Overlay** (FE-08, AG-11): il frontend legge Select+Start con la Gamepad API mentre la shell è in secondo piano solo se WebView2 lo consente; altrimenti l'agente legge lo stato del controller con XInput in polling (API standard, nessun hook) e porta la shell in primo piano. Da verificare sul PC pilota (Fase 2).

---

### Protezioni della postazione (piani 050–056)

- **Ambiente dei processi avviati dall'agente.** In modalità `Wts`, dal blocco dell'utente passano solo le variabili di `Agent:ChildEnvironment:UserVariables`; le altre si prendono dall'ambiente della macchina. Un divieto fisso nel codice (`DOTNET_*`, `CORECLR_*`, `COR_*`, `COMPlus_*`, `COREHOST_*`, `ASPNETCORE_*`, `WEBVIEW2_*`, `NODE_OPTIONS`, `QT_PLUGIN_PATH`…) vale anche se un nome viene aggiunto all'elenco. In `CurrentUser` (sviluppo) l'ambiente non viene filtrato.
- **Shell Release.** Sempre `Production`; legge solo il proprio `appsettings.json` (né variabili d'ambiente né riga di comando); `StartupHookSupport=false`; cancella le `WEBVIEW2_*` prima di creare l'ambiente WebView2; `AllowExternalDrop=false`.
- **Pipe.** Accetta solo il PID della shell avviata e sorvegliata dall'agente (`SupervisedShellProcess`), oltre a percorso, sessione e SID. Una shell già presente si adotta solo al primo controllo dopo l'avvio dell'agente (Q93); in ogni altro momento una shell estranea viene chiusa.
- **Cartelle in ProgramData.** La radice sta direttamente in `ProgramData` (Q94). Radice, `Agent`, `Cache` e `media` hanno ACL protette con proprietario SYSTEM o Administrators; il cliente ha solo RX su radice, `Cache` e `media`. Reparse point e proprietari non fidati portano al codice 3 per radice e `Agent`, e a cache disabilitata con avviso per `Cache` e `media` (Q89). Lo script d'installazione crea la radice con le stesse regole (piani 053 e 055).
- **"Riprova pulizia".** L'agente lo accetta anche da Pronta e da Richiesta di accesso e ripete davvero la pulizia. Il server collega un `CleanupStarted` arrivato in Bloccata a un "Riprova pulizia" del gestore emesso dopo il blocco; se il comando è scaduto, vale solo se era stato consegnato (`Commands.DeliveredAt`) ed entro `Agents:RetryCleanupExpiredGraceSeconds` (piani 050 e 056).
- **Copertine da URL.** Un rifiuto per troppi scaricamenti (429) scrive una sola voce `MediaFetchFailed` per operatore e finestra del limitatore. Sono vietati anche gli intervalli IPv6 `::/96` e `::ffff:0:0:0/96`.

### Lockdown e pulizia della postazione (piani 069–081, M6)

- **Shell del cliente.** Winlogon avvia `Underdome.SessionHost.exe` (impostato dal lockdown 072 nell'hive del profilo predefinito); l'agente avvia `Underdome.Shell.exe` con un descrittore ristretto di processo e thread (SYSTEM completo, cliente e OWNER RIGHTS solo SYNCHRONIZE e QUERY_LIMITED) e una DACL predefinita ristretta sul token (piano 077, ripiego `Agent:Shell:RestrictDefaultDacl`). La sorveglianza usa l'handle di creazione; l'adozione ricontrolla percorso, sessione e SID su un solo handle (069).
- **Ambiente.** Le variabili legate al profilo si ricavano sempre da `HKLM\...\ProfileList` e dalla sessione; le altre ammesse passano solo con valori sicuri; le voci `=…` si scartano (070).
- **Account cliente.** Deve stare in `UnderdomeClients` e non in Administrators (anche deny-only) né in `UnderdomeMaintainers`; controllo all'avvio (codice 3 se amministratore) e nella pulizia (`client-account-rejected`) (077).
- **Pulizia a fine sessione (sei passi).** Controllo dei reindirizzamenti (solo variabili del profilo e cartelle di sistema; salto una tantum su richiesta del gestore, 076/078/081), logout di tutte le sessioni del cliente, eliminazione del profilo verificato (`DeleteProfileW`), pulizia mirata dei file dei launcher fuori dal profilo (radici non dentro ProgramData o profili, antenati senza collegamenti, nessuna sessione del cliente presente), attesa del nuovo accesso automatico con profilo nuovo. Se un passo fallisce la postazione va Bloccata con un solo avviso e il codice del motivo, mostrato tradotto nel pannello (071, 075).
- **Script di sistema (`scripts/lockdown`).** `Set-`/`Test-`/`Remove-UnderdomeLockdown` (utente cliente, accesso automatico con segreto LSA, criteri e scorciatoie, Scancode Map, WebClient, schermata di accesso, soglia di blocco con `secedit`) e `Set-`/`Get-…Report`/`Remove-UnderdomeAppLocker` (Exe e Dll per `UnderdomeClients`, divieti per editore Microsoft, regole "tutto" per Administrators e `UnderdomeMaintainers`, prima Audit poi Enforce). Tutti con `-WhatIf`, backup e ripristino; mai eseguiti sul PC di sviluppo.

## 6. API REST e hub del pannello

### Autenticazione (PN-14, SC-14)

- `POST /api/auth/login` con `operatorId` e PIN → cookie di sessione `HttpOnly`, `Secure`, `SameSite=Strict`, scadenza per inattività configurabile. `POST /api/auth/logout`.
- Ogni accesso crea una `PanelSession` sul server (piano 029, Q54). Il logout cancella solo la sessione del dispositivo che esce e chiude solo le sue connessioni hub. La scadenza per inattività è decisa dal server su `LastSeenAt`; cambio PIN o ruolo, disabilitazione e `admin reset-pin` cancellano tutte le sessioni dell'operatore.
- **Richieste non interattive** (non rinnovano il cookie né `LastSeenAt`): header `X-Underdome-Background: 1`, `GET /api/media/*` e tutto il percorso `/hubs/panel`. Il pannello marca come background ogni aggiornamento automatico (eventi hub, riconnessione, conto aperto da `SessionClosed`); al primo tocco, se il server non vede richieste interattive da almeno un minuto, manda un rinnovo leggero `GET /api/auth/me` (piano 032, Q58).
- Blocco dei tentativi (piano 031, Q57 = B; valori in `Panel:Auth`): dopo `MaxFailedAttempts` (5) errori si blocca solo la coppia operatore + IP, con attesa crescente `LockoutMinutesSteps`; l'operatore si blocca per tutti dopo `OperatorMaxFailedAttempts` (20) errori complessivi, con `OperatorLockoutMinutesSteps`. Il contatore per coppia è in memoria (al massimo `SourceTrackerMaxEntries` voci) e si azzera quando cambia il `SecurityStamp` dell'operatore, anche se il cambio avviene da riga di comando.
- Header di sicurezza della SPA (piani 020 e 030): CSP senza `'unsafe-inline'` né origini esterne, con `connect-src 'self' wss://{host della richiesta}` (host validato, altrimenti la voce `wss://` è omessa), `frame-ancestors 'none'`, `Cross-Origin-Opener-Policy: same-origin`. HSTS non attivo (Q55: certificato autogenerato e accesso per IP).
- Protezione CSRF sulle richieste che modificano dati. Ruolo `Admin` per configurazione, operatori e registrazione delle postazioni.
- Ogni chiamata che modifica qualcosa scrive un `AuditEntry` con l'operatore (PN-14, NF-06).

### Endpoint REST

| Area | Endpoint | Requisiti |
| --- | --- | --- |
| Postazioni | `GET /api/stations` · `GET /api/stations/{id}` | PN-01 |
| Comandi | `POST /api/stations/{id}/commands` (`type`, `payload`) · `POST /api/stations/commands` (gruppo: `WakeAll`, `ShutdownIdle`, `MaintenanceIdle`) · `POST /api/stations/{id}/wake` | PN-03, PN-04, WL-02 |
| Richieste di accesso | `GET /api/access-requests?status=Pending` · `POST /api/access-requests/{id}/accept` · `POST /api/access-requests/{id}/reject` | PN-02 |
| Sessioni | `POST /api/stations/{id}/sessions` · `POST /api/sessions/{id}/end` · `/pause` · `/resume` · `/pay` · `/adjust` (motivo obbligatorio) · `/gaps/{eventId}/resolve` · `GET /api/sessions/{id}` (conto) | PN-06, PN-09, TR-05, TR-06 |
| Cassa e storico | `GET /api/reports/daily?date=` · `GET /api/sessions?from=&to=` · `GET /api/sessions/export.csv?from=&to=` | PN-07, PN-08 |
| Catalogo | `GET/POST /api/catalog` · `PUT/DELETE /api/catalog/{id}` · `PUT /api/catalog/order` · `PUT /api/catalog/{id}/stations` · `POST /api/media` (immagini, tipo e dimensione verificati) · `POST /api/media/from-url` (immagine scaricata dal server da un indirizzo `https`, stesse verifiche; piano 048) | PN-10, FE-11, D-35 |
| Configurazione | `GET/PUT /api/stations/{id}/rate` · `GET/PUT /api/settings` · `GET/PUT /api/profiles` · `GET/POST/PUT /api/wake-schedules` | PN-12, PN-13, WL-02 |
| Operatori | `GET/POST/PUT /api/operators` (Admin) | PN-14 |
| Agenti | `POST /api/stations/{id}/enrollment-code` · `POST /api/stations/{id}/revoke-token` (Admin) | SC-13 |
| Avvisi | `GET /api/alerts?open=true` · `POST /api/alerts/{id}/ack` | PN-05 |
| Fase 2 | `/api/updates/*`, `/api/discovered-games/*` | MN-08..11, PN-11 |

Endpoint per gli agenti (token di postazione, non cookie): `POST /agent/enroll`, `GET /agent/catalog`, `GET /agent/media/{sha256}`.

Unica connessione in uscita del server: importazione di copertine e loghi da indirizzo internet (D-35, piano 048). Solo `https` sulle porte di `Catalog:RemoteFetch:AllowedPorts`, su richiesta di un `Admin`; il controllo degli IP avviene al momento della connessione (`ConnectCallback`: reti private, loopback, link-local, riservate, `BlockedNetworks` e sottoreti del server sempre vietate), redirect seguiti a mano e ricontrollati, solo IPv4 salvo `AllowIpv6`, niente proxy, cookie o decompressione. Il server resta raggiungibile solo dalla LAN (SV-04).

### Hub `/hubs/panel`

Solo notifiche dal server al pannello; i comandi passano dal REST, così autenticazione e registro sono in un solo punto. La connessione all'hub non conta come attività dell'operatore; il server la chiude quando la `PanelSession` viene revocata o scade (rivalidazione periodica).

| Messaggio | Uso |
| --- | --- |
| `StationChanged(StationView)` | Mappa in tempo reale: stato, connettività, tempo, importo, gioco in corso (PN-01) |
| `AccessRequestCreated` / `AccessRequestResolved` | Notifica con suono e rimozione (PN-02) |
| `SessionClosed(BillView)` | Apertura del conto (PN-06) |
| `AlertRaised` / `AlertAcknowledged` | Avvisi (PN-05) |
| `CommandStatusChanged` | Esito dei comandi |

Il pannello si serve dallo stesso host HTTPS; sul tablet e sul telefono del gestore va installato il certificato del server per evitare l'avviso del browser (da annotare nella guida di installazione).

---

## 7. Calcolo dell'importo (TR-01..06)

Funzione pura in `Underdome.Domain`:

```csharp
BillingResult BillingCalculator.Calculate(
    IReadOnlyCollection<SessionEvent> events,
    BillingPolicy policy,            // RateCentsPerHour, MinimumMinutes (snapshot della sessione)
    DateTimeOffset now);              // usato solo se la sessione è ancora aperta (TimeProvider a monte)
```

Algoritmo:
1. Togli i duplicati per `EventId`, ordina per `OccurredAt` e poi per sequenza.
2. `start` = primo `FirstGameStarted` (o `NewStart` dell'ultimo `Adjusted`). Se non c'è, i secondi effettivi sono 0.
3. `end` = `Closed` (o `NewEnd` dell'ultimo `Adjusted`), altrimenti `now`.
4. Secondi effettivi = durata di [`start`, `end`] meno le intersezioni con le pause (`Paused`→`Resumed`, una pausa aperta arriva fino a `end`) e meno i buchi risolti come non fatturabili.
5. Secondi fatturati = max(secondi effettivi, `MinimumMinutes` × 60).
6. `AmountCents = Math.Round(RateCentsPerHour × secondiFatturati / 3600m, 0, MidpointRounding.AwayFromZero)` in `decimal`.
7. Se l'ultimo `Adjusted` ha `AmountOverrideCents`, quello vince (con motivo e operatore nel registro, PN-09).

`BillingResult`: `EffectiveSeconds`, `BilledSeconds`, `MinimumApplied`, `AmountCents`, `PausedSeconds`, `UnresolvedGaps`, `IsOverridden`.
Aggiunti in M2 (piano 005): `TimeStartedAt`, `EndedAt`. Correzioni multiple (Q05): `NewStart`/`NewEnd` valgono per campo dall'ultima correzione che li valorizza, l'importo solo dall'ultima correzione; pause doppie e `Resumed` senza pausa si ignorano nel calcolo.

### Casi di test obbligatori (`Underdome.Domain.Tests`, `[Trait("Req", "TR-02")]`)

| # | Caso | Tariffa | Durata | Atteso |
| --- | --- | --- | --- | --- |
| 1 | Sotto il minimo | 3,00 €/h | 20 min | 150 c |
| 2 | Sotto il minimo, simulatore | 4,00 €/h | 20 min | 200 c |
| 3 | Esattamente il minimo | 3,00 €/h | 30 min | 150 c |
| 4 | Normale | 3,00 €/h | 1 h 40 min | 500 c |
| 5 | Simulatore con decimali | 4,00 €/h | 1 h 40 min | 667 c |
| 6 | Simulatore | 4,00 €/h | 50 min | 333 c |
| 7 | Normale | 3,00 €/h | 1 h 12 min | 360 c |
| 8 | Normale | 3,00 €/h | 2 h 05 min | 625 c |
| 9 | Nessun gioco avviato | 3,00 €/h | — | 150 c (minimo) |
| 10 | Pausa esclusa (TR-05) | 3,00 €/h | 60 min, 15 in pausa | 225 c |
| 11 | Tariffa cambiata durante la sessione (TR-01) | snapshot 3,00, poi 5,00 €/h | 60 min | 300 c |
| 12 | Eventi duplicati dopo riconnessione (TR-04) | 3,00 €/h | 60 min con eventi ripetuti | 300 c |
| 13 | Tempo prima del primo gioco (TR-03) | 3,00 €/h | 10 min attesa + 40 di gioco | 200 c |
| 14 | Pausa iniziata prima del primo gioco | 3,00 €/h | pausa che si sovrappone all'inizio | solo la parte dopo `start` si sottrae |
| 15 | Buco non fatturabile (TR-06) | 3,00 €/h | 60 min con 20 di buco escluso | 40 min → 200 c |
| 16 | Buco non risolto | 3,00 €/h | 60 min con 20 di buco | 300 c, `UnresolvedGaps = 1` |
| 17 | Correzione con importo (PN-09) | 3,00 €/h | qualsiasi | importo della correzione |
| 18 | Sessione aperta | 3,00 €/h | `now` 45 min dopo l'inizio | 225 c |
| 19 | Minuti con secondi | 3,00 €/h | 40 min 30 s | 202,5 → 203 c (arrotondamento a metà verso l'alto) |

E per la macchina a stati (`[Trait("Req", "CV-01")]` ecc.): ogni transizione della tabella ammessa, ogni coppia non in tabella rifiutata, scadenza della richiesta (CV-03), ripresa dopo riavvio con sessione (TR-06), pulizia obbligatoria dopo riavvio senza sessione (CV-02).

---

## 8. Domande decise

Tutte le proposte sono state approvate il 2026-12-09 e registrate in `03-decisioni.md` come D-19..D-25 (D1 → D-19, …, D7 → D-25).

| # | Domanda | Decisione |
| --- | --- | --- |
| D1 | Il diagramma dice che si passa da Chiusura a Pulizia quando il **conto è pagato**, ma il resoconto del giorno prevede **sessioni non pagate** (PN-07). Se la pulizia aspetta il pagamento, una postazione resta ferma (e con gli account del cliente ancora dentro) finché il gestore non segna il conto. | La pulizia parte appena il gestore chiude il conto sul pannello: "Pagato" oppure "Da pagare dopo". Il pagamento resta registrato nella sessione, separato dallo stato della postazione. In alternativa, pulizia automatica dopo N minuti in Chiusura. |
| D2 | "Da qualunque stato il gestore può spegnere": anche durante una sessione aperta? | Con una sessione aperta il pannello chiede conferma e fa "Termina sessione e spegni" (conto + pulizia + spegnimento). Lo spegnimento brusco resta solo per i guasti (TR-06). |
| D3 | All'accensione la postazione passa sempre da Manutenzione (diagramma: Spenta → Manutenzione)? | Stato `Avvio`: si va in Manutenzione solo se richiesta (comando o sveglia programmata con manutenzione), altrimenti pulizia e poi Pronta. |
| D4 | Come si esce da Bloccata? | Dal pannello: "Riprova pulizia", "Manutenzione" o "Spegni". |
| D5 | Il minimo di fatturazione si congela all'apertura come la tariffa? | Sì (`MinimumMinutesSnapshot`). |
| D6 | Certificato HTTPS autogenerato: il pannello sul telefono mostra un avviso finché non si installa il certificato del server. Va bene? | Sì: certificato installato una volta su tablet e telefono del gestore, impronta fissata negli agenti. |
| D7 | Porta del server. | `5443` come proposta, da confrontare con le porte usate da Pancafè sul tablet prima di M2 (SV-05). |

## 9. Prerequisiti di sviluppo

Verificati il 2026-12-09: .NET SDK 10.0.405, PowerShell 7.7, Pester 6.3 (minimo dichiarato: 6.0), Node.js 26, npm 11, Git, WebView2 Runtime. PSScriptAnalyzer è richiesto da `scripts/test.ps1`.
