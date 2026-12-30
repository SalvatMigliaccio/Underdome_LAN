# 057 – Server: dispositivi di input esclusi nella configurazione della postazione

## 1. Obiettivo

Far arrivare all'agente l'elenco dei dispositivi di input esclusi dalla navigazione (`StationProfile.ExcludedInputDevicesJson`, già modificabile dal pannello, PN-13), così il frontend della postazione 11 può ignorare il volante Fanatec (FE-07). Oggi il campo è salvato sul server ma non lascia mai il tablet.

**Piano condizionato a Q102 = A.** Con Q102 = B o C questo piano non si esegue.

## 2. Requisiti

- Milestone: **M5**, casella 2 (navigazione con controller, FE-05..08).
- **FE-07** (Fanatec escluso dalla navigazione), **PN-13** (profilo per postazione con i blocchi relativi), **NF-09** (elenco da database, non nel codice), **TR-01** (nessun effetto sulle tariffe: il record cambia solo in coda).

## 3. Lato

**Condiviso + server**: `src/Underdome.Contracts/Agents/Hello.cs`, `src/Underdome.Server/Agents/StationConfigBuilder.cs`, eventuali endpoint dei profili in `src/Underdome.Server/Panel/Endpoints/ConfigEndpoints.cs`; test in `tests/Underdome.Server.Tests`.

## 4. Implementatore

**`server-engineer`**. Primo piano di M5. Il **058** (`windows-agent-engineer`) dipende da questo piano.

## 5. Progettazione

### 5.1 Contratto

`StationConfig` riceve un parametro **in coda** (come le aggiunte di Q72, senza cambiare `AgentProtocol.Version`):

```text
public sealed record StationConfig(
    int StationNumber, string DisplayName, string ProfileName, string OverlayCombo,
    long RateCentsPerHour, int MinimumMinutes, int HeartbeatIntervalSeconds,
    IReadOnlyList<string>? ExcludedInputDevices = null);   // nuovo
```

- Valore predefinito `null` = nessuna esclusione: un agente già installato (PC di Max) che riceve il campo lo ignora; un agente nuovo collegato a un server vecchio lo riceve assente e lo tratta come elenco vuoto.
- Documentazione XML: "Sottostringhe confrontate senza distinzione di maiuscole con l'identificativo del controller letto dal frontend (Gamepad API `id`); FE-07".

### 5.2 Costruzione

`StationConfigBuilder.BuildAsync`: deserializza `profile.ExcludedInputDevicesJson` come `List<string>`.
- JSON non valido o `null` → elenco vuoto e log di avviso `StationProfileExcludedDevicesInvalid` (EventId nuovo in `AgentsLog`, con `ProfileId`, mai il contenuto). Non deve mai far fallire `Hello` né `ConfigChanged`.
- Voci vuote o solo spazi scartate; al massimo `ConfigEndpoints.MaxExcludedDevicesCount` voci da `MaxExcludedDeviceLength` caratteri (le stesse costanti del pannello; le voci in eccesso si scartano con lo stesso avviso).

### 5.3 Notifica

Verificare che il salvataggio di un profilo (`PUT /api/profiles/...`) chiami già `IStationConfigBuilder.NotifyStationsAsync` per tutte le postazioni con quel profilo; se non lo fa, aggiungerlo dopo il commit (come per `OverlayCombo`). Anche il cambio del profilo assegnato a una postazione deve notificare quella postazione.

### 5.4 Documentazione

`docs/04-progettazione-tecnica.md` §4, riga `Hello`/`StationConfig` e riga `ConfigChanged`: aggiungere `ExcludedInputDevices` (in coda, piano 057).

## 6. Criteri di accettazione

1. `HelloResponse.StationConfig.ExcludedInputDevices` contiene le voci del profilo della postazione, nell'ordine salvato. [FE-07, PN-13]
2. Modificare l'elenco di un profilo dal pannello invia `ConfigChanged` con il nuovo elenco a ogni postazione online con quel profilo; cambiare profilo a una postazione lo invia a quella postazione. [FE-07, NF-09]
3. JSON del profilo non valido → elenco vuoto, avviso nel log senza contenuto, `Hello` riuscito. [NF-04]
4. Un JSON di `StationConfig` senza il campo si deserializza con `ExcludedInputDevices == null`; uno con il campo in più si deserializza anche con il record vecchio (test di compatibilità con una copia del record senza il campo). [AG-02]
5. Nessun cambiamento a tariffa, minimo e importi. [TR-01, TR-02]

## 7. Casi di test

| Criterio | Tipo | Input | Atteso |
| --- | --- | --- | --- |
| 1 | xUnit `StationConfigBuilderTests` | profilo con `["Fanatec", "ClubSport"]` | `ExcludedInputDevices` = stessi valori. Trait `FE-07` |
| 2 | xUnit integrazione (hub finto come nei test del piano 020) | `PUT` del profilo `Simulatore` con 2 postazioni online e 1 offline | 2 `ConfigChanged` con il nuovo elenco, nessuno alla offline. Trait `PN-13` |
| 2 | xUnit integrazione | cambio profilo della postazione 11 | `ConfigChanged` alla 11 con l'elenco del nuovo profilo |
| 3 | xUnit | `ExcludedInputDevicesJson = "{non json"` | elenco vuoto, log `StationProfileExcludedDevicesInvalid` senza il testo del JSON |
| 4 | xUnit `StationConfigCompatibilityTests` | JSON della versione M4 senza il campo; JSON nuovo letto con un record senza il campo | `null`; deserializzazione riuscita |
| 5 | xUnit | `Hello` prima e dopo | `RateCentsPerHour`, `MinimumMinutes` invariati |

Nessun collaudo dedicato sul PC pilota: si prova con il 060 (postazione 11 o profilo di prova con il nome del controller).

## 8. Vincoli e rischi

- Dati del gestore che arrivano alla postazione: sono etichette senza effetti di sistema (il frontend le usa solo per un confronto di stringhe). Nessun segreto.
- Compatibilità: la prova generale di M4 ha un agente installato sul PC di Max; il campo in coda con valore predefinito evita di cambiare protocollo.
- `security-reviewer`: revisione leggera dentro la revisione finale di M5 (protocollo dell'hub).

## 9. Fuori ambito

- Uso dell'elenco da parte dell'agente e del frontend (058, 059, 060).
- Combinazione dell'overlay (`OverlayCombo`): resta com'è, la usa M8.

## 10. Stato

`testato` (2026-12-29, `qa-engineer`). Criteri 1–5 verificati con `StationConfigExcludedDevicesTests` (5 test, verdi in 3 ripetizioni Release). Nessun collaudo dedicato sul PC pilota (voce FE-07 nella sezione 059 della guida).

`implementato` (2026-12-29, `server-engineer`). Approvato il 2026-12-29 (Q97–Q106 = A, approvate in blocco).

Note di implementazione per criterio:

1. `src/Underdome.Contracts/Agents/Hello.cs`: `StationConfig` riceve `IReadOnlyList<string>? ExcludedInputDevices = null` in coda, con la documentazione XML del par. 5.1; `AgentProtocol.Version` invariato. `src/Underdome.Server/Agents/StationConfigBuilder.cs`: `BuildAsync` passa le voci del profilo nell'ordine salvato (`ParseExcludedInputDevices`). Test: `StationConfigExcludedDevicesTests.Hello_ReturnsProfileExcludedDevicesInSavedOrder_RateAndMinimumUnchanged`.
2. Verificato (par. 5.3): `PUT /api/profiles/{id}` chiamava già `NotifyStationsAsync` per tutte le postazioni con quel profilo e `PUT /api/stations/{id}/profile` chiamava già `NotifyStationAsync`, entrambi dopo il commit; nessuna modifica agli endpoint. Siccome `ConfigChanged` usa lo stesso `BuildAsync`, l'elenco arriva anche lì. Test: `ProfileUpdateAndAssignment_SendConfigChangedWithExcludedDevices` (postazioni 10 e 11 online e 9 offline col profilo Simulatore, 1 online col profilo Normale; poi cambio di profilo della 11).
3. `ParseExcludedInputDevices`: con JSON non valido o `null` restituisce un elenco vuoto e scrive l'avviso `StationProfileExcludedDevicesInvalid` (EventId 1365 in `AgentsLog`, con `ProfileId` e motivo `json`/`limits`, mai il contenuto); non lancia mai eccezioni. Le voci vuote si scartano; quelle oltre `ConfigEndpoints.MaxExcludedDevicesCount` o più lunghe di `MaxExcludedDeviceLength` si scartano con lo stesso avviso (motivo `limits`), le altre vengono rifilate dagli spazi. Test: `Hello_InvalidProfileJson_EmptyListWarningWithoutContent_HelloSucceeds`, `Hello_EntriesBeyondPanelLimits_AreDiscardedWithWarning`.
4. Test `StationConfig_TrailingField_IsBackwardAndForwardCompatible`, con le opzioni `JsonDefaults` e con quelle Web di SignalR: un JSON M4 letto col record nuovo dà `null`; un JSON nuovo letto con la copia `StationConfigM4` si deserializza correttamente.
5. Tariffa e minimo restano invariati: il test del criterio 1 confronta `RateCentsPerHour`/`MinimumMinutes` prima e dopo (400 c/h e 30 min sulla postazione 11). Nessuna modifica a billing, `Domain` o migrazioni.

Documentazione: `docs/04-progettazione-tecnica.md` §4, righe `Hello` e `ConfigChanged`. Nessun collaudo dedicato sul PC pilota (par. 7): niente da aggiungere a `docs/guides/pilot-m5-client-ui.md`.

## 11. Domande decise

Vedi **Q102** nel riepilogo di M5 (piano 059, §11): questo piano esiste solo con la risposta A.

**Stato finale: `chiuso` (2026-12-29).** M5 chiusa: QA "verificato" (anche sul rilavoro dopo la revisione), revisione di sicurezza approvata. Collaudo sul PC pilota: `docs/guides/pilot-m5-client-ui.md`.
