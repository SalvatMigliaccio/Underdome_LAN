# 027 – Scheda `IMPOSTAZIONI`: tariffe, profili, parametri generali, operatori, agenti e sveglie WoL

## 1. Obiettivo

Implementare la scheda **`IMPOSTAZIONI`** di `web/panel` per gestire tutta la configurazione della sala senza toccare file o codice: tariffe e profili per postazione (`PN-12`, `PN-13`), parametri generali (`NF-09`, `TR-02`, `SC-14`), operatori e PIN (`PN-14`), codici di registrazione e revoca token degli agenti (`SC-13`) e sveglie Wake-on-LAN programmate (`WL-02`).

## 2. Requisiti

- Milestone: **M3 – Pannello MVP**, casella 4 ("tariffe e profili (PN-12, PN-13)") e completamento caselle 1–2 (`PN-14`, `SC-13`, `WL-02`).
- **PN-12** (tariffe per postazione e minimo di fatturazione), **PN-13** (profilo per postazione normale/simulatore e impostazioni profilo), **PN-14** (gestione operatori e PIN), **SC-13** (codici di registrazione monouso e revoca token agenti dal pannello Admin), **SC-14** (configurazione minuti di inattività, sblocco lockout), **WL-02** (sveglie WoL programmate), **TR-01** / **D-23** (nota chiara che cambi di tariffa/minimo non alterano sessioni aperte), **PN-15** / **PN-16** / **NF-09** / **NF-10**.

## 3. Lato

**Server – frontend pannello** (`web/panel/src/features/settings/`).

## 4. Implementatore

**`frontend-engineer`**. Dipende da **016**, **017**, **020**, **022** e **023**. Non richiede revisione `security-reviewer` dedicata.

## 5. Progettazione

### 5.1 Struttura dei componenti (`web/panel/src/features/settings/`)

Per mantenere la pagina ordinata e comoda al tocco su tablet/telefono, usare una barra di sotto-sezioni (pill/tab touch ≥ 44 px) dentro `SettingsPage.tsx`:
1. **`Tariffe e Profili`** (`RatesAndProfilesSection.tsx`)
2. **`Generali`** (`GeneralSettingsSection.tsx`)
3. **`Operatori`** (`OperatorsSection.tsx`, visibile solo ad `Admin`)
4. **`Agenti`** (`AgentsEnrollmentSection.tsx`, visibile solo ad `Admin`)
5. **`Sveglie WoL`** (`WakeSchedulesSection.tsx`)

```text
web/panel/src/features/settings/
├─ settingsApi.ts                # chiamate REST a /api/stations/{id}/rate, /api/stations/{id}/profile, /api/profiles, /api/settings, /api/operators, /api/stations/{id}/enrollment-code, /api/stations/{id}/revoke-token, /api/wake-schedules
├─ SettingsPage.tsx              # contenitore con navigazione sotto-sezioni; se ruolo Operator mostra banner "Sola lettura: solo un amministratore può modificare le impostazioni" e disabilita salvataggi
├─ RatesAndProfilesSection.tsx   # tabella postazioni (da GET /api/stations, dinamica): numero, nome, tariffa €/h (input + Salva via parseEuroToCents), profilo (Select Normale/Simulatore + Salva); sotto: card modifica profili (OverlayCombo, ExcludedInputDevices) con nota TR-01 ("Le modifiche valgono dalle prossime sessioni")
├─ GeneralSettingsSection.tsx    # form per Billing.MinimumMinutes, AccessRequest.TimeoutSeconds, Panel.InactivityMinutes, Wake.TimeoutSeconds, toggle Alerts.SessionHourly + Salva (con nota D-23 sul minimo)
├─ OperatorsSection.tsx          # elenco operatori (nome, ruolo, stato Attivo/Disabilitato/Bloccato), pulsante "+ Nuovo operatore", modale crea/modifica (nome, ruolo Admin/Operator, abilitato, imposta/reimposta PIN 6–8 cifre con campo type="password" inputMode="numeric", pulsante Sblocca se lockedUntil futuro)
├─ AgentsEnrollmentSection.tsx   # tabella postazioni con stato token (Registrata / Senza token), MAC, ultimo IP, versione agente; pulsante "Genera codice" -> apre EnrollmentCodeModal che mostra il codice XXXX-XXXX in grande monospazio + countdown scadenza 10 min + pulsante Copia (navigator.clipboard con fallback); pulsante "Revoca token" con conferma esplicita
├─ WakeSchedulesSection.tsx      # elenco sveglie WoL (orario locale Europe/Rome, chip giorni Lun..Dom, postazioni o "Tutte", flag "Avvia manutenzione", toggle Attiva, Modifica, Elimina) + modale aggiungi/modifica sveglia
└─ SettingsPage.css
```

### 5.2 Sicurezza e UX

- I campi PIN in `OperatorsSection` usano `<input type="password" inputMode="numeric" autoComplete="new-password">` (niente PIN in chiaro a schermo né salvato nello stato oltre il submit).
- Il codice di registrazione `XXXX-XXXX` in `EnrollmentCodeModal` è mostrato solo in memoria finché la modale è aperta e avvisa che è monouso e sostituisce eventuali codici precedenti.
- Zero colori letterali, zero emoji, zero `style={{...}}`, target touch ≥ 44 px, testi in `i18n/it.ts`.

## 6. Criteri di accettazione

1. `RatesAndProfilesSection` mostra tutte le postazioni dal database (senza 11 hardcoded), permette ad `Admin` di aggiornare tariffa (`PUT /api/stations/{id}/rate` in centesimi esatti senza float), profilo assegnato (`PUT /api/stations/{id}/profile`) e dettagli dei profili (`PUT /api/profiles/{id}`). [PN-12, PN-13, NF-09]
2. `GeneralSettingsSection` carica `GET /api/settings`, valida i campi numerici e salva con `PUT /api/settings`, mostrando feedback di conferma ed errori del server. [PN-12, NF-09, TR-02, SC-14]
3. `OperatorsSection` permette ad `Admin` di creare un operatore, cambiare ruolo/stato, reimpostare il PIN (6–8 cifre) e sbloccare un operatore in lockout, gestendo il `409 Conflict` se si tenta di disabilitare l'ultimo Admin. [PN-14, SC-14]
4. `AgentsEnrollmentSection` permette ad `Admin` di generare un codice di registrazione (`POST /api/stations/{id}/enrollment-code`) mostrandolo una sola volta con countdown, e revocare il token previa conferma (`POST /api/stations/{id}/revoke-token`). [SC-13]
5. `WakeSchedulesSection` permette ad `Admin` di creare, modificare, attivare/disattivare ed eliminare sveglie programmate (`GET/POST/PUT/DELETE /api/wake-schedules`) con selezione giorni settimana, orario `HH:mm`, postazioni e flag manutenzione. [WL-02]
6. Per un utente con ruolo `Operator`, le sezioni `Operatori` e `Agenti` sono nascoste e le altre sezioni sono in sola lettura con avviso chiaro. [PN-14]
7. Interfaccia responsive tablet/telefono (≥ 44 px), zero colori letterali, zero `style={{...}}`, tutti i testi in `i18n/it.ts`. [PN-15, PN-16, NF-10]

## 7. Casi di test

| Criterio | Tipo | Input | Atteso |
| --- | --- | --- | --- |
| 1 | Vitest `RatesAndProfilesSection.test.tsx` | Modifica tariffa PC 1 a `"3,50"` + cambio profilo PC 11 | `PUT /api/stations/{id}/rate` con `{ centsPerHour: 350 }` e `PUT /api/stations/{id}/profile`. |
| 2 | Vitest `GeneralSettingsSection.test.tsx` | Modifica `billingMinimumMinutes = 45`, `alertsSessionHourly = false` → Salva | `PUT /api/settings` con payload atteso; conferma mostrata. |
| 3 | Vitest `OperatorsSection.test.tsx` | Crea operatore (PIN 4 cifre rifiutato, PIN 6 cifre accettato); risposta `409` su disabilitazione ultimo Admin | Validazione client 6–8 cifre; messaggio errore chiaro su `409`; `POST`/`PUT /api/operators` corretti. |
| 4 | Vitest `AgentsEnrollmentSection.test.tsx` | Click `Genera codice` su PC 1; click `Revoca token` → conferma | Modale mostra codice `ABCD-EFGH` e scadenza; `POST /revoke-token` inviato solo dopo conferma. |
| 5 | Vitest `WakeSchedulesSection.test.tsx` | Creazione sveglia `14:00` Lun–Ven con `thenMaintenance=true`; eliminazione | `POST /api/wake-schedules` con `daysOfWeek = 31` e `localTime = "14:00"`; `DELETE` dopo conferma. |
| 6 | Vitest `SettingsPage.test.tsx` | Utente con ruolo `Operator` | Tab `Operatori` e `Agenti` non presenti; controlli in sola lettura. |
| 7 | Vitest + `build.ps1` | Suite completa web | 0 colori letterali, 0 `style={`, 0 errori a11y/TS/ESLint. |

Casi obbligatori di `billing-rules`: `parseEuroToCents` (condiviso con `025`) garantisce tariffe in centesimi esatti (`3,00` → `300`, `4,00` → `400`, `3,50` → `350`).

## 8. Vincoli e rischi

- **Cambio `Panel.InactivityMinutes`**: dopo un `PUT /api/settings` riuscito, aggiornare il valore di inattività in `AuthContext` così il timer lato browser rispecchia subito il nuovo parametro senza dover rifare il login.
- **Sola lettura `Operator`**: il vero blocco resta sempre server-side (`PanelAdminPolicy` → `403`); il lato UI offre chiarezza e previene azioni inutili.

## 9. Fuori ambito

- Gestione account di sala cifrati per la manutenzione (`MN-02`, `MN-03`, Fase 2 / M8).
- Configurazione backup su chiavetta (resta in `appsettings.Local.json` sul tablet, piano `015`).

## 10. Stato

`implementato, in attesa di qa-engineer` (2026-12-12).

**Verifica `qa-engineer` (2026-12-12): esito verificato.** Allineamento 1:1 con gli endpoint di `016`, `017`, `020` e con `WakeDaysOfWeek.cs` (bitmask `62` = Lun–Ven), tutti i criteri 1–7 passati, zero colori letterali/inline styles/emoji/stringhe fuori da `i18n/it.ts`; aggiunti 8 test indipendenti in `web/panel/src/features/settings/qa-settings.test.tsx`; suite `web/` verde (**255/255** test Vitest, 0 errori).

**Stato finale: `chiuso` (2026-12-12).** Verificato da `qa-engineer`; non richiede `security-reviewer` dedicato (Q37). Collaudo visivo/touch sul tablet Surface Pro 5 da eseguire con l'utente.

## Domande decise

Nessuna domanda nuova (tutte coperte da `Q36`–`Q42`).
