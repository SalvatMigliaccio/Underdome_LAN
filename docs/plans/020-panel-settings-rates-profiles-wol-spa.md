# 020 – API configurazione (tariffe, profili, impostazioni, sveglie WoL), serving SPA e CSP

## 1. Obiettivo

Esporre le API REST di configurazione del pannello (tariffe per postazione, profili, impostazioni generali, sveglie Wake-on-LAN programmate) con propagazione immediata `ConfigChanged` agli agenti connessi, e configurare il server per servire la SPA `web/panel/dist` sullo stesso host HTTPS con Content-Security-Policy (CSP) e header di sicurezza (completando la nota della revisione M1).

## 2. Requisiti

- Milestone: **M3 – Pannello MVP**, casella 4 ("tariffe e profili (PN-12, PN-13)"), più note sicurezza M1 ("Content-Security-Policy").
- **PN-12** (tariffe per postazione e minimo di fatturazione), **PN-13** (profilo per postazione normale/simulatore), **TR-01** (modifica tariffa non cambia sessioni aperte), **D-23** (modifica minimo non cambia sessioni aperte), **WL-02** (gestione sveglie WoL programmate), **NF-06** (audit con operatore), **NF-09** (tutti i parametri modificabili senza ricompilare), **SC-13** / **SC-14** (solo `Admin` modifica la configurazione; CSP rigida).

## 3. Lato

**Server** (`src/Underdome.Server/Panel`, `src/Underdome.Server/Hosting`, test in `tests/Underdome.Server.Tests`).

## 4. Implementatore

**`server-engineer`**. Dipende da **016** (auth `PanelAdminPolicy` + CSRF) e **017** (`IPanelNotifier`). Rientra nella revisione `security-reviewer` a fine M3 (Q37).

## 5. Progettazione

### 5.1 Endpoint configurazione (`Panel/Endpoints/ConfigEndpoints.cs`)

Lettura consentita a `PanelOperatorPolicy`, scrittura riservata a **`PanelAdminPolicy` + CSRF**:

| Metodo e rotta | Policy | Comportamento | Requisiti |
| --- | --- | --- | --- |
| `GET /api/stations/{id}/rate` | Operator | Restituisce tariffa corrente (`CentsPerHour`, `EffectiveFrom`) e storico recente (ultime 20 voci di `StationRates`). | PN-12, TR-01 |
| `PUT /api/stations/{id}/rate` | **Admin** + CSRF | Body `{ centsPerHour }`. Valida `centsPerHour > 0` e `<= 100_000` (1 000 €/h sanity limit). Inserisce nuova riga in `StationRates` con `EffectiveFrom = now`, `CreatedBy = operatorId` (non modifica mai righe esistenti né snapshot delle sessioni aperte!). Audit `StationRateUpdated`, invia `ConfigChanged` all'agente della postazione se online + `StationChanged` al pannello. | PN-12, TR-01 |
| `PUT /api/stations/{id}/profile` | **Admin** + CSRF | Body `{ profileId, displayName? }`. Verifica esistenza profilo, aggiorna `Station.ProfileId` (e opzionalmente `DisplayName` 1–64 caratteri), audit `StationProfileAssigned`, invia `ConfigChanged` all'agente + `StationChanged` al pannello. | PN-13 |
| `GET /api/profiles` | Operator | Elenco profili (`Id`, `Name`, `OverlayCombo`, `ExcludedInputDevices: string[]`). | PN-13 |
| `PUT /api/profiles/{id}` | **Admin** + CSRF | Body `{ name, overlayCombo, excludedInputDevices }`. Valida `Name` unico (1–64 car.), `OverlayCombo` (1–64 car.), `ExcludedInputDevices` (max 32 stringhe, max 128 car. ciascuna, senza caratteri di controllo). Audit `StationProfileUpdated`, invia `ConfigChanged` a tutti gli agenti online con quel profilo. | PN-13, FE-07, FE-08 |
| `GET /api/settings` | Operator | Restituisce oggetto tipizzato con le chiavi configurabili (`billingMinimumMinutes`, `accessRequestTimeoutSeconds`, `panelInactivityMinutes`, `alertsSessionHourly`, `wakeTimeoutSeconds`, più `catalogVersion` read-only). | NF-09, TR-02 |
| `PUT /api/settings` | **Admin** + CSRF | Valida intervalli sani: `billingMinimumMinutes` in `1..480`, `accessRequestTimeoutSeconds` in `30..1800`, `panelInactivityMinutes` in `1..480`, `wakeTimeoutSeconds` in `30..900`, `alertsSessionHourly` booleano. Aggiorna `Settings` (`UpdatedAt`, `UpdatedBy = operatorId`), audit `SettingsUpdated`. Se cambia `billingMinimumMinutes`, invia `ConfigChanged` a tutti gli agenti online (le sessioni già aperte restano congelate su `MinimumMinutesSnapshot`, D-23). | NF-09, TR-02, D-23 |
| `GET /api/wake-schedules` | Operator | Elenco sveglie programmate (`Id`, `StationIds`, `LocalTime` `"HH:mm"`, `DaysOfWeek` bitmask `1..127`, `IsEnabled`, `ThenMaintenance`, `LastFiredAt`). | WL-02 |
| `POST /api/wake-schedules` | **Admin** + CSRF | Valida `LocalTime` (`HH:mm`), `DaysOfWeek` in `1..127`, `StationIds` esistenti (o vuoto = tutte). Audit `WakeScheduleCreated`. `201 Created`. | WL-02 |
| `PUT /api/wake-schedules/{id}` | **Admin** + CSRF | Aggiorna sveglia esistente. Audit `WakeScheduleUpdated`. | WL-02 |
| `DELETE /api/wake-schedules/{id}` | **Admin** + CSRF | Elimina sveglia esistente. Audit `WakeScheduleDeleted`. `204 No Content`. | WL-02 |

- Aggiungere le nuove costanti in `Persistence/AuditActions.cs`: `StationRateUpdated`, `StationProfileAssigned`, `StationProfileUpdated`, `SettingsUpdated`, `WakeScheduleCreated`, `WakeScheduleUpdated`, `WakeScheduleDeleted`.
- Estrarre/condividere il builder di `StationConfig` (`Agents/StationConfigBuilder.cs`) già presente in `AgentHub.BuildConfigAsync` per inviare `ConfigChanged` in modo coerente.

### 5.2 Serving statico della SPA `web/panel/dist` e Security Headers / CSP (Q51)

- Opzioni `PanelHostingOptions` (`Panel` in `appsettings.json`):
  - `ServeStaticPanel`: `true` in `appsettings.json` (in `appsettings.Development.json` può restare `true` con percorso opzionale oppure `false` quando si sviluppa con Vite su `:5174`; se la cartella configurata non esiste, logga `Information` e non blocca l'avvio del server).
  - `StaticRoot`: `"panel"` (percorso relativo a `AppContext.BaseDirectory`, dove la pubblicazione/build copia `web/panel/dist`, oppure percorso assoluto in `appsettings.Local.json`).
- Middleware `Panel/Hosting/PanelSecurityHeadersMiddleware.cs` applicato a tutte le risposte HTTP:
  - `X-Content-Type-Options: nosniff`
  - `X-Frame-Options: DENY`
  - `Referrer-Policy: no-referrer`
  - `Permissions-Policy: camera=(), microphone=(), geolocation=(), payment=()`
  - Su risposte HTML/SPA (e comunque dove non sovrascritto da `/api/media/*` che usa `default-src 'none'`):
    `Content-Security-Policy: default-src 'self'; script-src 'self'; style-src 'self'; img-src 'self' data: blob:; font-src 'self'; connect-src 'self' wss:; frame-ancestors 'none'; base-uri 'self'; form-action 'self'; object-src 'none'`
    (Nessun `'unsafe-inline'`, nessun dominio esterno: i font sono pacchettizzati localmente con `@fontsource` in `web/design-system`, e le immagini arrivano solo da `/api/media/*` o anteprima `blob:` durante l'upload).
- Routing SPA (`Panel/Hosting/PanelStaticFilesExtensions.cs`):
  - Serve file statici da `StaticRoot` con `Cache-Control: public, max-age=31536000, immutable` per `/assets/*` (hashati da Vite) e `Cache-Control: no-cache` per `index.html`.
  - Fallback `index.html` **esclusivamente** per richieste `GET`/`HEAD` il cui path NON inizia con `/api`, `/hubs`, `/agent`, `/health` e non ha estensione file (altrimenti un endpoint API inesistente o un asset mancante restituisce `404`, mai `200 OK` HTML!).
- Verificare che `web/panel/index.html` e il bundle di produzione non usino script/stili inline incompatibili con la CSP (controllo confermato nei piani `022`–`027`).

### 5.3 File da creare / modificare

- Creare: `Agents/StationConfigBuilder.cs`, `Panel/Endpoints/ConfigEndpoints.cs`, `Panel/Hosting/PanelHostingOptions.cs`, `Panel/Hosting/PanelSecurityHeadersMiddleware.cs`, `Panel/Hosting/PanelStaticFilesExtensions.cs`.
- Modificare: `Agents/AgentHub.cs` (usa `StationConfigBuilder`), `Persistence/AuditActions.cs`, `Panel/Endpoints/PanelApiServiceCollectionExtensions.cs`, `appsettings.json`, `Program.cs`.

## 6. Criteri di accettazione

1. `PUT /api/stations/{id}/rate` inserisce una nuova tariffa in `StationRates`, non altera lo snapshot delle sessioni aperte, invia `ConfigChanged` all'agente online e registra `AuditEntry`. [PN-12, TR-01, NF-06]
2. `PUT /api/settings` aggiorna i parametri di configurazione con validazione degli intervalli, non altera `MinimumMinutesSnapshot` delle sessioni aperte e propaga `ConfigChanged` se cambia `Billing.MinimumMinutes`. [PN-12, TR-02, D-23, NF-09]
3. `GET/PUT /api/profiles` e `PUT /api/stations/{id}/profile` aggiornano profili e assegnazioni e propagano `ConfigChanged` agli agenti interessati. [PN-13, FE-07, FE-08]
4. `GET/POST/PUT/DELETE /api/wake-schedules` gestiscono le sveglie programmate usate da `WakeScheduleService`. [WL-02]
5. Tutte le mutazioni di configurazione rifiutano `Operator` non-admin (`403 Forbidden`) e richieste senza token CSRF (`400`/`403`). [PN-14, SC-14]
6. Quando `Panel:StaticRoot` contiene `index.html` e asset, il server serve la SPA su `/` e sulle rotte client (es. `/cassa`), restituisce `404` per `/api/inesistente`, `/agent/inesistente` e `/assets/inesistente.js`, e include CSP (senza `'unsafe-inline'`) e tutti gli header di sicurezza. [SC-13, SC-14, nota M1]

## 7. Casi di test

| Criterio | Tipo | Input | Atteso |
| --- | --- | --- | --- |
| 1 | xUnit `ConfigEndpointsTests` | Sessione aperta su PC 1 (3,00 €/h) → `PUT /api/stations/{id}/rate` a 4,50 €/h con agente connesso | Nuova riga `StationRates`, sessione aperta ancora a 300 c/h, agente riceve `ConfigChanged(450)`, audit presente. Trait `PN-12`, `TR-01` |
| 2 | xUnit `ConfigEndpointsTests` | `PUT /api/settings` con `billingMinimumMinutes = 45` e caso invalido `= 0` / `panelInactivityMinutes = 9999` | Valido `200` + `ConfigChanged` agli agenti + sessione aperta ancora a 30 min; invalido `400`. Trait `NF-09`, `D-23` |
| 3 | xUnit `ConfigEndpointsTests` | `PUT /api/profiles/{id}` + `PUT /api/stations/{id}/profile` | Profilo aggiornato, agenti con quel profilo ricevono `ConfigChanged`. Trait `PN-13` |
| 4 | xUnit `WakeSchedulesApiTests` | `POST`, `GET`, `PUT`, `DELETE` sveglia valida e invalida (`daysOfWeek = 0`, `localTime = "25:99"`) | CRUD ok con audit; invalidi `400`. Trait `WL-02` |
| 5 | xUnit `ConfigAuthorizationTests` | `Operator` tenta `PUT /api/settings`, `PUT /api/stations/{id}/rate`, `POST /api/wake-schedules` | Tutti `403 Forbidden`. Trait `PN-14`, `SC-14` |
| 6 | xUnit `PanelSpaHostingTests` | Cartella temporanea con `index.html` e `assets/app.js` → `GET /`, `GET /catalogo`, `GET /api/unknown`, `GET /assets/missing.js` | `/` e `/catalogo` → `200` HTML con CSP senza `'unsafe-inline'`, `nosniff`, `DENY`; `/api/unknown` e `/assets/missing.js` → `404`. Trait `SC-13` |

Casi obbligatori di `billing-rules`: caso 11 (tariffa cambiata durante la sessione: vale lo snapshot) e D-23 (minimo cambiato durante la sessione: vale lo snapshot) verificati end-to-end.

## 8. Vincoli e rischi

- **CSP e Vite/React**: la CSP senza `'unsafe-inline'` vieta `style="..."` inline in HTML/JS generati se non tramite CSSOM/classi CSS. I componenti frontend (`022`–`027`) devono usare classi CSS (e solo al limite `style` impostato via DOM React/CSS variables se non bloccato — attenzione: `style-src 'self'` **blocca** anche gli attributi `style="..."` generati da React! Quindi in `022`–`027` **niente prop `style={{...}}` in JSX**: usare classi CSS o `data-*`!). Annotiamo esplicitamente questa regola nei piani frontend `022`–`027` così la CSP resta rigorosa senza `'unsafe-inline'`.
- **Nessuna porta o percorso hardcoded**: `Panel:StaticRoot` viene solo da configurazione (`NF-09`).

## 9. Fuori ambito

- Configurazione account di manutenzione / aggiornamento giochi (Fase 2 / M8).
- Costruzione del bundle `web/panel/dist` (piani `022`–`027`) e copia automatica nell'installer (M8).

## 10. Stato

`implementato, in attesa di qa-engineer` (2026-12-12). API configurazione (tariffe, profili, impostazioni, sveglie WoL), `StationConfigBuilder` con propagazione `ConfigChanged`, serving SPA da `Panel:StaticRoot` e `PanelSecurityHeadersMiddleware` con CSP rigorosa senza `'unsafe-inline'` implementati e testati.

**Verifica `qa-engineer` (2026-12-12): esito verificato.** Tutti i criteri 1–6 passati (6 test indipendenti aggiunti in `QaPanelConfigSpaTests.cs`, 15/15 test piano 020 verdi, path traversal bloccato, prova negativa Release `Panel__StaticRoot=""` → EventId `1002`, `EXIT_CODE=3`, 0 difetti).

**Stato: `testato` (2026-12-12).** Resta la revisione finale `security-reviewer` a fine M3 (Q37) e la verifica del bundle reale `web/panel/dist` sotto CSP.

**Stato finale: `chiuso` (2026-12-14).** Approvato da `security-reviewer` nella revisione finale M2/M3; bundle reale `web/panel/dist` verificato sotto CSP (nessuno script o stile inline). CSP aggiornata dal piano 030. Collaudo console browser su tablet/telefono da eseguire con l'utente.

## Domande decise

> **Nota (2026-12-14, piano 030):** la CSP ora ha `connect-src 'self' wss://{host della richiesta}` invece di `wss:` generico, più `Cross-Origin-Opener-Policy: same-origin`; HSTS non attivo (Q55).

Domande trasversali (`Q36`–`Q42`) nel piano `016`. Specifica di questo piano:

| # | Domanda | Proposta consigliata |
| --- | --- | --- |
| Q51 | **Serving della SPA e Content-Security-Policy (CSP).** | Servire `web/panel/dist` dalla cartella configurata `Panel:StaticRoot` con fallback `index.html` solo su rotte client (mai su `/api/*`, `/hubs/*`, `/agent/*`, `/health`), e applicare `CSP` rigorosa senza `'unsafe-inline'` (`default-src 'self'; script-src 'self'; style-src 'self'; img-src 'self' data: blob:; font-src 'self'; connect-src 'self' wss:; frame-ancestors 'none'; object-src 'none'`). I componenti React (`022`–`027`) useranno solo classi CSS (nessun attributo `style` inline). |
