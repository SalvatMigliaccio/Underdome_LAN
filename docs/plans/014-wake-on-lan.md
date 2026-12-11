# 014 – Wake-on-LAN e sveglie programmate

## 1. Obiettivo

Accendere le postazioni dal server con il magic packet in broadcast sulla LAN, singolarmente, tutte insieme o a un orario programmato; seguire l'accensione (`WakingUp`) e segnalare il fallimento se l'agente non si collega entro `Wake.TimeoutSeconds`. Più un comando locale per provare il Wake-on-LAN sul PC pilota prima che esista il pannello.

## 2. Requisiti

- Milestone: **M2**, casella "Wake-on-LAN (WL-01..03)".
- **WL-01** (magic packet in broadcast al MAC registrato dall'agente), **WL-02** (singola, tutte, programmata), **WL-03** ("in accensione" e fallimento dopo 3 minuti), **D-21** (sveglia con manutenzione), **RT-04** (stessa rete), **NF-09**, **NF-06**. Prerequisiti **WL-04** da verificare sul PC pilota (non software).

## 3. Lato

**Server** (`src/Underdome.Server/Wake`, test in `tests/Underdome.Server.Tests`).

## 4. Implementatore

**`server-engineer`**. Dipende da **010** (MAC e IP dal `Hello`, presenza) e **011** (comando `EnterMaintenance`). Può andare in parallelo con 012 e 013.

## 5. Progettazione

### 5.1 Pacchetto e invio

| File | Contenuto |
| --- | --- |
| `Wake/MagicPacket.cs` | `public static byte[] Build(PhysicalAddress mac)`: 6 × `0xFF` + 16 × MAC = 102 byte; MAC di lunghezza ≠ 6, tutto zero o multicast → `ArgumentException` |
| `Wake/IWakePacketSender.cs` | `Task SendAsync(ReadOnlyMemory<byte> packet, IPEndPoint target, CancellationToken ct)` |
| `Wake/UdpWakePacketSender.cs` | `UdpClient` con `EnableBroadcast = true`, un socket per invio, nessuna porta in ascolto |
| `Wake/BroadcastAddressResolver.cs` | (Q30) per una postazione con `LastIp` noto: tra le interfacce attive del tablet (`NetworkInterface.GetAllNetworkInterfaces()`, `OperationalStatus.Up`, IPv4 con `IPv4Mask`) cerca quella nella stessa sottorete di `LastIp` e restituisce l'indirizzo di broadcast diretto (`ip | ~mask`); se nessuna corrisponde o `LastIp` manca, usa `Wake:BroadcastAddresses` dalla configurazione; se è vuota, `255.255.255.255`. L'elenco delle interfacce passa da un'interfaccia `INetworkInterfaceProvider` (falsificabile nei test) |

Opzioni `Wake:*`: `Port` = 9, `Repeat` = 3, `RepeatDelayMilliseconds` = 100, `BroadcastAddresses` = `[]`, `ScheduleCheckSeconds` = 30, `ScheduleGraceMinutes` = 10, `MonitorIntervalSeconds` = 5. `Wake.TimeoutSeconds` (180) resta in `Settings` come da §2.

### 5.2 Servizio

`Wake/WakeService.cs` (`IWakeService`, scoped):

| Metodo | Comportamento |
| --- | --- |
| `WakeAsync(Guid stationId, Actor actor) → WakeResult` | postazione inesistente o disabilitata → `NotFound`/`Disabled`; senza MAC → `NoMacAddress`; già `Online` → `AlreadyOnline` (nessun invio); altrimenti `Repeat` invii del pacchetto a ogni indirizzo risolto, presenza `WakingUp` con scadenza `ora + Wake.TimeoutSeconds`, `AuditEntry` `WakeSent` (postazione, indirizzi, autore). Errore di socket → `SendFailed` + `Warning` |
| `WakeAllAsync(Actor actor) → IReadOnlyList<(int StationNumber, WakeResult Result)>` | tutte le postazioni abilitate non `Online`, in ordine di numero, con `RepeatDelayMilliseconds` tra una postazione e l'altra (non intasare lo switch) |

`StationPresenceTracker` (piano 010) gestisce `WakingUp`: un `Hello` nella finestra → `Online` (e `AuditEntry` `WakeSucceeded` con il tempo impiegato).

`Wake/WakeTimeoutMonitor.cs` (`BackgroundService`, ogni `MonitorIntervalSeconds`): `WakingUp` scaduto → `Offline`, avviso `WakeFailed` (WL-03) con la postazione, `AuditEntry` `WakeFailed`. Un riavvio del server durante la finestra perde lo stato `WakingUp` (è in memoria): accettato, la postazione torna `Offline` senza avviso.

### 5.3 Sveglie programmate (WL-02, D-21)

`Wake/WakeScheduleService.cs` (`BackgroundService`, ogni `ScheduleCheckSeconds`), fuso orario da `Server:TimeZone` = `Europe/Rome` in `appsettings.json` (`TimeZoneInfo.FindSystemTimeZoneById`, ID IANA supportato su Windows con ICU):
- per ogni `WakeSchedule` abilitata: calcola l'ultima occorrenza prevista ≤ ora (giorno in `DaysOfWeek`, `LocalTime` convertita in UTC per quel giorno);
- se non è già stata eseguita (`LastFiredAt` < occorrenza) ed è entro `ScheduleGraceMinutes` → esegue; se è più vecchia (server spento all'ora prevista) → la salta con `Information` e aggiorna `LastFiredAt`, per non accendere le postazioni ore dopo;
- esecuzione: `WakeAsync` per le postazioni di `StationIdsJson` (vuoto = tutte) con `Actor.System`; se `ThenMaintenance`, per ogni postazione anche `ICommandService.IssueAsync(EnterMaintenance)` (scadenza 10 minuti, piano 011): l'agente lo riceve al `Hello` e all'avvio va in manutenzione (D-21). Per una postazione già `Online` e `Ready`: solo il comando `EnterMaintenance`; con una sessione aperta: niente (Q31);
- `LastFiredAt` aggiornato nella stessa transazione; `AuditEntry` `WakeScheduleFired`;
- ora legale (Q31): un `LocalTime` che non esiste quel giorno (passaggio all'ora legale) scatta al primo minuto valido successivo; uno che esiste due volte (ritorno all'ora solare) scatta una volta sola, alla prima occorrenza.
La creazione e modifica delle sveglie arriva con il pannello (M3, `/api/wake-schedules`); in M2 si provano con righe inserite dai test.

### 5.4 Riga di comando per il collaudo (Q32)

Estensione di `AdminCli` (piano 010): `Underdome.Server.exe admin wake --station <n>` (usa il MAC registrato) e `Underdome.Server.exe admin wake --mac <AA-BB-CC-DD-EE-FF> [--broadcast <ip>]` (prova diretta sul PC pilota prima che esista l'agente: non scrive nulla nel database tranne l'`AuditEntry` `WakeSent` con `via = cli`). Stesse regole di elevazione e codici di uscita del piano 010. La CLI non può seguire la finestra `WakingUp` (gira in un altro processo): stampa solo "pacchetto inviato a …".

### 5.5 Collaudo sul PC pilota (con l'utente)

Da aggiungere a `docs/guides/server-install.md` e alla checklist del pilota (`pilot-pc-checklist`):
1. Prerequisiti WL-04 sul PC pilota: Wake-on-LAN attivo nel BIOS/UEFI, scheda di rete con "Wake on Magic Packet" attivo e "Consenti al dispositivo di riattivare il computer", **Avvio rapido disattivato** (`powercfg /h off` o Opzioni risparmio energia).
2. Annotare MAC e IP del PC pilota (`Get-NetAdapter | Select Name, MacAddress`, `Get-NetIPAddress -AddressFamily IPv4`).
3. Spegnere il PC pilota da Start → Arresta (non sospensione).
4. Sul tablet: `Underdome.Server.exe admin wake --mac <MAC>` (prompt elevato).
5. Atteso: il PC si accende entro ~10 s. Ripetere con `--broadcast` uguale al broadcast diretto della sottorete se il limitato `255.255.255.255` non funziona.
6. Ripetere da spento dopo una mancanza di corrente simulata (stacco della spina con il PC spento, poi riattacco): alcune schede perdono il WoL; annotare l'esito.
7. In M4, con l'agente: accensione da `WakeAsync` → `Online` entro 3 minuti; agente non avviato → avviso `WakeFailed` dopo 3 minuti.

## 6. Criteri di accettazione

1. Il magic packet è di 102 byte: 6 × `FF` + 16 ripetizioni del MAC; MAC non valido rifiutato. [WL-01]
2. Il pacchetto parte verso il broadcast diretto della sottorete della postazione, porta e ripetizioni da configurazione; senza corrispondenza usa gli indirizzi configurati o `255.255.255.255`. [WL-01, RT-04, NF-09]
3. Accensione singola: senza MAC → `NoMacAddress`; già `Online` → nessun invio; altrimenti `WakingUp` e registro. [WL-02, WL-01]
4. "Accendi tutte" invia a tutte le postazioni abilitate non `Online`, in ordine, una alla volta. [WL-02]
5. `Hello` entro `Wake.TimeoutSeconds` → `Online`; scadenza senza `Hello` → `Offline` + avviso `WakeFailed`. [WL-03]
6. Sveglia programmata: scatta all'orario di Roma nei giorni indicati, una sola volta; recupera entro `ScheduleGraceMinutes`, altrimenti salta; ora legale come in 5.3. [WL-02]
7. Sveglia con manutenzione: per ogni postazione accesa c'è un `EnterMaintenance` in attesa che l'agente riceve al `Hello`. [D-21]
8. La CLI `admin wake` invia il pacchetto solo da processo elevato e lo registra. [WL-01, SC-13]
9. Ogni invio, successo e fallimento è nel registro. [NF-06]
10. Collaudo sul PC pilota (utente): il PC si accende da spento con il comando della CLI (passi 1–6 di 5.5). [WL-01, WL-04]

## 7. Casi di test

| Criterio | Tipo | Input | Atteso |
| --- | --- | --- | --- |
| 1 | xUnit `MagicPacketTests` | MAC `AA-BB-CC-DD-EE-FF`; MAC di 5 byte; `00-00-00-00-00-00`; `01-00-5E-00-00-01` | 102 byte attesi; `ArgumentException` ×3. Trait `WL-01` |
| 2 | xUnit `BroadcastAddressResolverTests` | interfacce finte `192.168.1.5/24` e `10.0.0.2/8`, `LastIp` `192.168.1.23`; `LastIp` `172.16.0.9`; configurazione vuota | `192.168.1.255`; indirizzi configurati; `255.255.255.255`. Trait `WL-01`, `RT-04` |
| 3 | xUnit `WakeServiceTests` (`FakeWakePacketSender`) | postazione senza MAC; postazione `Online`; postazione `Offline` con MAC | `NoMacAddress`; `AlreadyOnline` e 0 invii; 3 invii a `192.168.1.255:9`, `WakingUp`, `AuditEntry` `WakeSent`. Trait `WL-02` |
| 4 | xUnit | 11 postazioni, 2 `Online` | 9 postazioni × 3 invii, in ordine di numero. Trait `WL-02` |
| 5 | xUnit (`FakeTimeProvider`, `FakeAgent`) | `WakeAsync`, `Hello` a +60 s; altra postazione senza `Hello` fino a +181 s | `Online` + `WakeSucceeded`; `Offline` + avviso `WakeFailed`. Trait `WL-03` |
| 6 | xUnit `WakeScheduleTests` | sveglia 14:00 lun–sab; ora 14:00:10 Roma di lunedì; secondo controllo 30 s dopo; domenica; server "acceso" alle 14:15 (+15 min); seconda sveglia 02:30 tutti i giorni, il 29/03/2026 (02:30 inesistente) e il 25/10/2026 (02:30 doppia) | scatta una volta; non riscatta; non scatta di domenica; saltata con `LastFiredAt` aggiornato; scatta alle 03:00; scatta una volta. Trait `WL-02` |
| 7 | xUnit | sveglia con `ThenMaintenance` su postazioni `Offline` e una `Online` in `Ready` e una in `InGame` | `EnterMaintenance` `Pending` per le offline e quella `Ready`; niente per `InGame`; `FakeAgent` lo riceve in `PendingCommands`. Trait `D-21` |
| 8 | xUnit `AdminCliTests` (estensione) | `admin wake --mac …` con elevazione finta no/sì | codice 5; 0 + invio al mittente finto + `AuditEntry`. Trait `WL-01` |
| 9 | xUnit | dopo i test 3–7 | `WakeSent`, `WakeSucceeded`, `WakeFailed`, `WakeScheduleFired` presenti. Trait `NF-06` |
| 10 | Collaudo sul PC pilota (utente) | passi 1–6 di 5.5 | accensione da spento; esito e impostazioni del BIOS annotati nel piano e nella checklist |

Casi obbligatori di `billing-rules`: non applicabili.

## 8. Vincoli e rischi

- **Rete**: il pacchetto viaggia solo in broadcast sulla LAN (RT-04, D-16): con il router futuro tablet e postazioni devono restare nella stessa rete. Nessuna porta in ascolto sul server per il WoL.
- **Interfacce multiple** del tablet (Wi-Fi + Ethernet): il broadcast diretto calcolato dalla sottorete della postazione evita che il pacchetto esca dall'interfaccia sbagliata; da verificare sul tablet.
- **Avvio rapido e spegnimento ibrido**: causa più comune di WoL che non funziona (WL-04); è un passo del pilota, non del codice.
- **Nessun test su rete vera** nella suite: `UdpWakePacketSender` si prova solo nel collaudo. Un test opzionale che invia a `127.0.0.1` su una porta effimera e riceve con `UdpClient` è ammesso (nessun broadcast).
- La CLI non fa il WoL dei PC di altri: richiede amministratore sul tablet.
- Nessun impatto su anticheat (il server non tocca le postazioni accese).

## 9. Fuori ambito

- REST `POST /api/stations/{id}/wake`, gruppo `WakeAll`, CRUD `/api/wake-schedules` e stato "in accensione" nel pannello (M3, sopra `IWakeService`).
- Spegnimento e riavvio ordinati (WL-05: comandi del piano 011, esecuzione nell'agente in M4).
- Opzione "accendi le spente" degli aggiornamenti (MN-10, Fase 2).

## 10. Stato

`implementato, in attesa di qa-engineer` (2026-12-11). Implementati `Underdome.Server/Wake/*`, estensione `StationPresenceTracker`/`AgentHub` (`WakingUp` e `WakeSucceeded`), `AdminCli` (`admin wake --station`/`--mac`), `AuditActions`, guida `docs/guides/server-install.md` (§14), checklist `pilot-pc-checklist`, e test unitari/di integrazione per i criteri 1–9 (criterio 10 = collaudo fisico su PC pilota con l'utente).

**Verifica `qa-engineer` (2026-12-11): esito verificato.** Criteri 1–9 e documentazione passo 10 (§5.5 in `server-install.md` e `pilot-pc-checklist`) passati; aggiunti 35 casi indipendenti in `tests/Underdome.Server.Tests/Wake/QaWakeTests.cs` (99/99 test `Wake` + `AdminCliTests` verdi); prove negative sull'eseguibile Release reale confermate (`--Wake:*` invalidi → `EventId 1002`/`EXIT_CODE=3`, `admin wake` non elevato → `5`, argomenti invalidi → `64`). Nessun difetto riscontrato.

**Stato: `testato` (2026-12-11).** Resta la revisione unica di `security-reviewer` a fine M2 (Q02) e il collaudo fisico su PC pilota (criterio 10, WL-04).

**Correzione revisione `security-reviewer` M2 (2026-12-11, #7 e #8):** `WakeOptionsValidator.TryParseValidBroadcastIpv4` accetta ora solo `255.255.255.255`, reti private RFC 1918 (`10/8`, `172.16/12`, `192.168/16`) e link-local (`169.254/16`), rifiutando IP pubblici, multicast e loopback (`BroadcastAddressResolverTests`); rimossa l'aritmetica `double` su `WakeSucceeded` in `AgentHub.cs` (solo interi su `Ticks`).

**Ri-verifica `qa-engineer` e revisione finale `security-reviewer` M2 (2026-12-11): esito verificato e approvato.**

**Stato finale: `chiuso` (2026-12-11).** Collaudo fisico su PC pilota (criterio 10, WL-04, guida §14 e `pilot-pc-checklist`) da eseguire con l'utente.

## Domande decise

| # | Domanda | Decisione (proposta approvata) |
| --- | --- | --- |
| Q30 | **Indirizzo di broadcast.** | Calcolarlo dalla scheda di rete del tablet che sta nella stessa sottorete dell'ultimo IP della postazione (broadcast diretto, es. `192.168.1.255`), porta UDP 9, 3 ripetizioni a 100 ms; se non si trova, indirizzi da configurazione; ultima scelta `255.255.255.255`. Niente da configurare nel caso normale. |
| Q31 | **Sveglie programmate: recupero, ora legale, postazioni già accese.** | Una sveglia mancata (server spento) si recupera solo entro **10 minuti**, altrimenti si salta. Ora inesistente → primo minuto valido dopo; ora doppia → una volta sola. Con manutenzione: postazione spenta → accensione + manutenzione all'avvio; accesa e `Pronta` → solo manutenzione; **con una sessione aperta → nulla** (il cliente non viene interrotto). La gestione delle sveglie dal pannello arriva in M3. |
| Q32 | **Prova del Wake-on-LAN prima di M4.** WL-01 dice che il MAC lo registra l'agente, che arriva in M4. | Comando di collaudo `Underdome.Server.exe admin wake --mac <MAC>` sul tablet (amministratore), che invia il pacchetto senza registrare il MAC nel database. Serve per fare ora la prova della Fase 0 sul PC pilota (spento → acceso). Alternativa: aspettare M4 e provare con il MAC registrato dall'agente. |
