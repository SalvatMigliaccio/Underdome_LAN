# 077 – Agente: DACL predefinita del token della shell (I-1) e controllo dei gruppi dell'utente cliente (I-2)

## 1. Obiettivo

Chiudere due rilievi importanti della revisione di sicurezza di M6: (I-1) anche i thread e gli oggetti creati dalla shell dopo l'avvio nascono con una DACL ristretta, non con quella predefinita del token del cliente; (I-2) l'agente rifiuta un utente cliente che sia amministratore (o manutentore) o che non sia nel gruppo dei clienti, sia nei passi distruttivi della pulizia sia all'avvio.

## 2. Requisiti

- Milestone **M6**, "Rilievi di sicurezza" (revisione dei piani 069–075: **I-1**, **I-2**); casella 3 (profilo usa-e-getta).
- **SC-01**, **SC-07**, **AG-06**, **AG-07**, **AG-11**, **AG-12**, **AG-04**, **NF-09**, **Q114**, **D-15**.

## 3. Lato

**Postazione**: `src/Underdome.Agent`, `src/Underdome.Shell` (solo §5.3), test in `tests/Underdome.Agent.Tests`, `tests/Underdome.Shell.Tests`; guida `docs/guides/pilot-m6-lockdown.md` §1 e §4.

## 4. Implementatore

**`windows-agent-engineer`**. Dopo il **076** solo per ordine (nessuna dipendenza di codice). Il **078** viene dopo (stessi file della pulizia: `ClientSidGuard`, `CommandErrorCodes`, `AgentLog`). I nomi dei gruppi devono coincidere con quelli del lockdown (072 `ClientGroupName`, 079 `MaintainerGroupName`).

## 5. Progettazione

### 5.1 I-1: DACL predefinita del token della shell

- `ProcessSecurity` (record esistente) acquisisce `byte[]? DefaultDacl` (ACL in forma binaria, `RawAcl.GetBinaryForm`).
- `ShellProcessSecurity.Create(clientSid, restrictDefaultDacl)`: oltre ai descrittori di processo e thread iniziale (invariati, 069 §5.2), con `restrictDefaultDacl = true` costruisce la DACL predefinita:

| SID | Maschera | Motivo |
| --- | --- | --- |
| SYSTEM `S-1-5-18` | `GENERIC_ALL` (`0x10000000`) | l'agente |
| Cliente (SID della sessione) | `SYNCHRONIZE` (`0x00100000`) | maschera valida per ogni tipo di oggetto: i bit specifici cambiano significato da processo a thread a mutex, quindi nessuno |
| OWNER RIGHTS `S-1-3-4` | `SYNCHRONIZE` | il proprietario non riceve `READ_CONTROL`/`WRITE_DAC` impliciti |

- `NativeSessions.StartProcessAsSessionUser`: dopo `DuplicateTokenEx` (il token duplicato ha già `TOKEN_ADJUST_DEFAULT`) e prima di `CreateEnvironmentBlock`/`CreateProcessAsUserW`, se `security?.DefaultDacl` non è nullo chiama `SetTokenInformation(primary, TokenDefaultDacl = 6, TOKEN_DEFAULT_DACL { PACL }, size)` con l'ACL fissata in memoria per la durata della chiamata. Errore → `Win32Exception` (avvio fallito, come gli altri errori di avvio: mai una shell avviata senza la DACL chiesta). Solo il token duplicato per la shell: il token della sessione e i token delle voci del catalogo non cambiano (giochi e anticheat non si toccano).
- Import nuovo: `advapi32!SetTokenInformation` (unico chiamante `NativeSessions`).
- Configurazione: nuova `Agent:Shell:RestrictDefaultDacl` (bool, predefinito `true`), valida solo con `RestrictProcessAccess = true` (Q114):
  - `RestrictProcessAccess = false` → nessun descrittore e nessuna DACL predefinita, avviso `shell-unrestricted` come oggi.
  - `RestrictProcessAccess = true`, `RestrictDefaultDacl = false` → descrittori di processo e thread iniziale sì, DACL predefinita no; `Warning` all'avvio (nuovo EventId nel blocco della shell) e avviso `AgentError` `shell-default-dacl-unrestricted` una volta per avvio dell'agente (testo in `ShellAlertTexts`). È il ripiego dichiarato se WebView2 non regge la DACL ristretta.

### 5.2 I-2: gruppi dell'utente cliente

- Configurazione (NF-09), nuova sezione `Agent:ClientGroups`: `Required` (stringa, predefinito `"UnderdomeClients"`), `Forbidden` (elenco, predefinito `["UnderdomeMaintainers"]`). **Administrators (`S-1-5-32-544`) è sempre vietato** per SID, non configurabile. Validatore (codice 3): nomi 1–256 caratteri senza `\ / " [ ] : ; | = , + * ? < > @`, `Required` non in `Forbidden`.
- Nuova interfaccia `Identity/IClientGroupMembership` con `ClientGroupCheck Check(SecurityIdentifier clientSid, int? sessionId)` → `Allowed` | `Administrator` | `ForbiddenGroup` | `NotInRequiredGroup` | `Unknown`:
  1. **Sempre** (anche senza sessione, per esempio all'accensione prima dell'accesso automatico): `NetUserGetLocalGroups(null, <nome>, 0, LG_INCLUDE_INDIRECT, …)` + `NetApiBufferFree`; nomi dei gruppi tradotti in SID con `NTAccount(Environment.MachineName, nome).Translate` (funziona con i nomi localizzati, "Administrators" o "Administratori"). Errore dell'API → `Unknown`.
  2. **In più, se c'è una sessione del cliente** (`sessionId`): `WTSQueryUserToken` + `GetTokenInformation(TokenGroups)` (API già ammesse); `S-1-5-32-544` presente con **qualunque** attributo (anche *deny-only* del token filtrato da UAC) → `Administrator`. Copre anche appartenenze che `NetUserGetLocalGroups` non mostra.
  - Ordine di priorità: `Administrator` > `ForbiddenGroup` > `Unknown` > `NotInRequiredGroup` > `Allowed`.
  - Perché `NetUserGetLocalGroups` e non solo il token: senza sessione (avvio della postazione, sessione già chiusa al passo 4) il token non esiste. Import nuovi: `netapi32!NetUserGetLocalGroups`, `netapi32!NetApiBufferFree` (sola lettura degli account locali, nessuna interazione con processi: AG-11 invariato). In `CurrentUser` un'implementazione che restituisce sempre `Allowed` (sviluppo, Q70).
- **Pulizia**: `ClientSidGuard.ResolveAllowedClientSid(step)` dopo i controlli di forma del SID di oggi chiama `Check` (con la sessione del cliente, se esiste, per i passi 2 e 6). Esito diverso da `Allowed` → passo fallito con il nuovo codice **`client-account-rejected`** (`CommandErrorCodes.ClientAccountRejected`, Q130 = A) e `Error` nel log con il motivo (mai il nome dei gruppi oltre a quelli configurati). I rifiuti di forma del SID di oggi restano `profile-delete-failed` (codici del 071 invariati). Per distinguerli la guardia restituisce un esito con SID ammesso **oppure** codice d'errore (per esempio `ClientSidDecision(SecurityIdentifier? Sid, string? ErrorCode)`), e i passi 2, 3, 4 e 6 propagano quel codice invece di scrivere `ProfileDeleteFailed` fisso.
- **Avvio dell'agente** (`AgentStartupChecks`, solo `Wts`, solo se `ClientUserName` risolve un SID): `Administrator` o `ForbiddenGroup` → evento `Critical` e `AgentStartupException` con codice di uscita **3**; `NotInRequiredGroup` o `Unknown` → solo `Warning` (l'agente parte: prima del 072 il gruppo non c'è ancora, e la pulizia fallisce comunque in modo sicuro con `client-account-rejected`, Q130 = A). Se all'avvio esiste già una sessione del cliente, il controllo usa anche il suo token.

### 5.3 Shell: mutex d'istanza con la DACL ristretta

Con la DACL predefinita il mutex `Local\Underdome.Shell` creato da una shell concede al cliente solo `SYNCHRONIZE`: una seconda copia che chiama `new Mutex(true, name, out createdNew)` riceve `UnauthorizedAccessException` invece di `createdNew = false`. In `src/Underdome.Shell/App.xaml.cs` l'eccezione si tratta come "istanza già presente" (stesso percorso di uscita di oggi, `Information` nel log). Nessun'altra modifica alla shell.

### 5.4 Guida

- §4 (shell protetta): nuovo passo per i thread secondari (§7.2 punti 1–3).
- §1 (ordine): nota "dopo l'aggiornamento dell'agente e prima del 072 ogni pulizia fallisce subito con `client-account-rejected` (il cliente non è ancora in `UnderdomeClients`): installare l'aggiornamento e applicare il 072 nella stessa finestra di manutenzione, senza clienti" (Q130 = A).

### 5.5 File

- **Creare**: `Identity/ClientGroupMembership.cs` (interfaccia, implementazione nativa, implementazione per `CurrentUser`), `Interop/NetApi32.cs`, test.
- **Modificare**: `Interop/{NativeSessions,AdvApi32}.cs`, `Shell/ShellProcessSecurity.cs`, `Launching/UserProcessLauncher.cs`, `Cleanup/ClientSidGuard.cs`, `Commands/CommandErrorCodes.cs`, `Hosting/{AgentStartupChecks,AgentHostBuilder,AgentLog}.cs`, `Configuration/{AgentOptions,AgentOptionsValidator}.cs`, `appsettings.json`, `appsettings.Local.json.example`, `src/Underdome.Shell/App.xaml.cs`; test `NativeApiAllowlist` (tre voci), `ArchitectureTests`, `ShellProcessSecurityTests`, `UserProcessLauncherTests`, `ClientSidGuardTests`, `AgentStartupChecksTests`, `AgentOptionsTests`, test della shell per il mutex.
- Il codice `client-account-rejected` e l'avviso `shell-default-dacl-unrestricted` vanno aggiunti ai testi del pannello dal **081** (`PanelReasonCodesTests` resta rosso finché il 081 non è fatto: implementarlo prima del giro finale di qa).

## 6. Criteri di accettazione

1. In `Wts`, con le opzioni predefinite, il token duplicato per la shell riceve la DACL predefinita di §5.1 prima di `CreateProcessAsUserW`; le voci del catalogo no. [SC-01, AG-11]
2. Con `RestrictDefaultDacl = false` (e `RestrictProcessAccess = true`) niente DACL predefinita, `Warning` e un solo avviso `shell-default-dacl-unrestricted` per avvio; con `RestrictProcessAccess = false` comportamento del 069 invariato. [Q114, NF-09, AG-04]
3. Errore di `SetTokenInformation` → shell non avviata (avvio fallito), mai avviata senza la DACL. [SC-01]
4. La guardia della pulizia rifiuta con `client-account-rejected` un cliente in Administrators (anche solo *deny-only* nel token), in un gruppo vietato, non in `UnderdomeClients` o non verificabile; i passi 2–4 e 6 non toccano sessioni né profilo in quel caso. [SC-01, SC-07]
5. All'avvio in `Wts`: cliente amministratore o in un gruppo vietato → codice di uscita 3 con evento `Critical`; non nel gruppo richiesto → solo `Warning`. [SC-01]
6. La shell tratta il mutex d'istanza non apribile come "istanza già presente". [AG-06]
7. Import nativi = elenco aggiornato (`SetTokenInformation`, `NetUserGetLocalGroups`, `NetApiBufferFree`); `CurrentUser` invariato. [AG-12, Q70]
8. Guida §1 e §4 aggiornate. [D-15]

## 7. Casi di test

### 7.1 Automatici (mai token, account o gruppi reali: API finte dietro le interfacce)

| Criterio | Tipo | Input | Atteso |
| --- | --- | --- | --- |
| 1 | xUnit `ShellProcessSecurityTests` | SID cliente fittizio | ACL predefinita = `(A;;GA;;;SY)(A;;0x100000;;;<cliente>)(A;;0x100000;;;OW)`, round-trip binario valido; descrittori di processo e thread invariati. Trait `SC-01` |
| 1, 3 | xUnit `UserProcessLauncherTests` (starter finto) | avvio shell; avvio voce del catalogo; starter che simula errore di `SetTokenInformation` | `DefaultDacl` passato solo alla shell; voce del catalogo senza; errore → `UserProcessStartException`, nessun processo. Trait `SC-01` |
| 2 | xUnit | `RestrictDefaultDacl=false`; `RestrictProcessAccess=false`; due avvii della shell | `DefaultDacl` nullo e descrittori presenti, un solo `shell-default-dacl-unrestricted`; nessun descrittore e solo `shell-unrestricted`. Trait `Q114` |
| 4 | xUnit `ClientSidGuardTests` (teoria, `IClientGroupMembership` finto) | `Administrator`; `ForbiddenGroup`; `NotInRequiredGroup`; `Unknown`; `Allowed` | `client-account-rejected` ×4 con `Error`, ammesso l'ultimo. Trait `SC-07` |
| 4 | xUnit `ClientGroupMembershipTests` (lettori finti di gruppi locali e di token) | gruppi `[Users, UnderdomeClients]`; `[Users, UnderdomeClients, UnderdomeMaintainers]`; `[Users]`; token con `S-1-5-32-544` *deny-only* e gruppi locali puliti; API in errore | `Allowed`; `ForbiddenGroup`; `NotInRequiredGroup`; `Administrator`; `Unknown`. Trait `SC-01` |
| 4 | xUnit `DeleteClientProfileStepTests`, `LogoffClientSessionStepTests` | guardia che rifiuta per `Administrator` | nessuna chiamata a `Logoff`/`DeleteProfile`, codice `client-account-rejected`. Trait `SC-07` |
| 5 | xUnit `AgentStartupChecksTests` | `Wts` con `Administrator`; `ForbiddenGroup`; `NotInRequiredGroup`; `CurrentUser` | `AgentStartupException(3)` ×2 con `Critical`; avvio con `Warning`; nessun controllo. Trait `SC-01` |
| 2 | xUnit `AgentOptionsTests` | `Required` vuoto; `Required` dentro `Forbidden`; nome con `\` | codice 3 ×3. Trait `NF-09` |
| 6 | xUnit (shell, fabbrica del mutex finta) | creazione che lancia `UnauthorizedAccessException` | percorso "istanza già presente", nessuna eccezione non gestita. Trait `AG-06` |
| 7 | xUnit `ArchitectureTests`, `ForbiddenApiSourceScanTests` | assembly e sorgenti | elenco aggiornato verde; `SetTokenInformation` solo da `NativeSessions`, `NetUserGetLocalGroups` solo dall'implementazione nativa di `IClientGroupMembership`. Trait `AG-12` |
| 8 | Revisione qa | guida §1, §4 | presenti |

Casi `billing-rules`: non applicabili.

### 7.2 Collaudo sul PC pilota (con l'utente, prima di AppLocker in Enforce; guida §4)

1. Process Explorer **non** elevato avviato come cliente (`runas /user:<cliente>` da amministratore, come nel 069): `Underdome.Shell.exe` → scheda Threads → selezionare un thread **secondario** (non il primo) → Kill e Suspend → "Accesso negato".
2. Stessa prova sui processi `msedgewebview2.exe` figli della shell: Kill negato al cliente.
3. WebView2 funziona con la DACL ristretta: blocco, home, avvio di un gioco, controller, riavvio della shell da amministratore (entro 3 s, una sola istanza). Se WebView2 non parte o si blocca: annotare l'errore, `Agent:Shell:RestrictDefaultDacl = false` in `appsettings.Local.json`, verificare l'avviso `shell-default-dacl-unrestricted` e riportare il caso (rilavoro).
4. Da amministratore: `Add-LocalGroupMember Administrators <cliente>` → `Restart-Service Underdome.Agent` → il servizio non parte, evento `Critical`, codice di uscita 3 (`sc.exe query Underdome.Agent`); `Remove-LocalGroupMember`, riavvio del servizio → parte.
5. Prima del 072 (cliente non in `UnderdomeClients`): fine sessione → `Bloccata` con `client-account-rejected`, nessun logout.

## 8. Vincoli e rischi

- **WebView2 e DACL predefinita**: Chromium apre alcuni propri processi o oggetti per PID o per nome (gestore dei crash, misure di memoria); con solo `SYNCHRONIZE` quelle aperture falliscono. Ripiego dichiarato (§5.1, passo 3 del collaudo).
- **Anticheat**: `SetTokenInformation` riguarda solo il token duplicato per la shell, prima della creazione; nessun accesso a processi dei giochi.
- **Import nuovi**: tre voci nell'elenco chiuso, giustificate qui (AG-12).
- **Nomi dei gruppi** in configurazione e nel psd1 del lockdown: se divergono, la pulizia fallisce in modo sicuro (`client-account-rejected`).
- **PC di sviluppo**: niente token o gruppi veri; solo API finte e pilota.
- Revisione **`security-reviewer`**: sì.

## 9. Fuori ambito

- Passo dei reindirizzamenti, launcher, cancellazione sicura (078); gruppo `UnderdomeMaintainers` e AppLocker (079).

## 10. Domande aperte

| # | Domanda | Proposta consigliata | Alternative |
| --- | --- | --- | --- |
| Q130 | **Dopo l'aggiornamento dell'agente e prima del lockdown 072 (cliente non ancora in `UnderdomeClients`, nessun accesso automatico), cosa fa la pulizia?** Oggi finirebbe dopo il logout in `fresh-session-timeout` (5 minuti) → Bloccata. | **(A) Fallisce subito al passo 2 con il nuovo motivo `client-account-rejected`** (nessun logout né eliminazione del profilo), postazione Bloccata con motivo chiaro nel pannello; nella guida §1: aggiornamento dell'agente e 072 nella stessa finestra di manutenzione. L'agente all'avvio dà solo un `Warning`. | **(B) Senza il gruppo, l'agente torna alla pulizia del 038** (passi 2–6 saltati, serve il consenso): postazione usabile prima del lockdown, ma con pulizia incompleta senza che sia evidente. **(C) Solo la nota nella guida**, pulizia invariata (logout, eliminazione, attesa di 5 minuti, Bloccata). |

Il piano è scritto con Q130 = A; se l'utente sceglie diversamente si rivedono §5.2 (ultimo punto) e §5.4.

## 11. Stato

`testato` (2026-12-30, `qa-engineer`). Verifica qa: criteri 1–7 coperti dai test esistenti più AwaitFreshClientSessionStepTests (passo 6 con client-account-rejected per i quattro esiti di rifiuto) e QaClientGroupNamesConsistencyTests (Agent:ClientGroups coerente con ClientGroupName/MaintainerGroupName di UnderdomeLockdown.psd1). Criterio 8 (guida §1, §4) presente. Prove con token e gruppi reali da collaudare sul PC pilota (guida §4 passi 7–11, skill pilot-pc-checklist).

Prima: `implementato` (2026-12-30, `windows-agent-engineer`). In attesa di `qa-engineer` e `security-reviewer`.

Prima: `approvato` (2026-12-30, decisioni dell'utente sotto; Q130 = A confermata).

Nota d'implementazione:

- **§5.1** `ProcessSecurity.DefaultDacl` (ACL binaria); `ShellProcessSecurity.Create(clientSid, restrictDefaultDacl)` con `DefaultDacl(client)` = `(A;;GA;;;SY)(A;;0x100000;;;<cliente>)(A;;0x100000;;;OW)`; `NativeSessions.SetDefaultDacl` chiama `SetTokenInformation(TokenDefaultDacl)` sul token duplicato prima di `CreateEnvironmentBlock`/`CreateProcessAsUserW` (errore = `Win32Exception` → `UserProcessStartException`). `Agent:Shell:RestrictDefaultDacl` (predefinita `true`, anche in `appsettings.json`), EventId 1764 `ShellDefaultDaclUnrestricted`, avviso `shell-default-dacl-unrestricted` una volta per avvio, testo in `ShellAlertTexts.DefaultDaclUnrestricted`. Con `RestrictProcessAccess = false` l'opzione si ignora (comportamento del 069).
- **§5.2** `Identity/ClientGroupMembership.cs`: `IClientGroupMembership`, `ClientGroupCheck`, `ClientGroupChecks` (priorita' e motivi per il log), `ClientGroupMembership` con tre astrazioni testabili (`ILocalGroupReader`, `ITokenGroupReader`, `IGroupNameTranslator`) e le implementazioni native (`NativeLocalGroupReader` → `Interop/NetApi32.cs` `NativeLocalGroups`; `NativeTokenGroupReader` → `NativeSessions.QuerySessionTokenGroups`, `GetTokenInformation(TokenGroups)`, ogni attributo; `NtAccountGroupNameTranslator`), `AllowAllClientGroupMembership` per `CurrentUser`. Registrazione: implementazione nativa solo in `Wts`. Scelte non fissate dal piano: (a) il gruppo richiesto si verifica sui gruppi locali correnti, non sul token (fermo all'accesso); (b) un gruppo vietato che non esiste non ha membri, un gruppo richiesto che non esiste = `NotInRequiredGroup`; (c) token non leggibile o di un altro utente, o nome di gruppo locale non traducibile = `Unknown`; (d) il traduttore prova `COMPUTER\nome` e poi `BUILTIN\nome` (i gruppi predefiniti come Users/Utenti stanno in BUILTIN: con il solo nome del computer ogni controllo rischierebbe `Unknown`; da confermare sul pilota). Configurazione `Agent:ClientGroups` (`Required`, `Forbidden`): **scostamento** — i predefiniti stanno in `appsettings.json` (come le altre chiavi, NF-09) e nel codice sono vuoti, perche' un elenco con valori nel codice si fonderebbe con quello del file; il validatore (solo `Wts`, codice 3) rende obbligatorio `Required`.
- **Guardia** `ClientSidGuard.ResolveAllowedClientSid(step, useClientSession)` → `ClientSidDecision(Sid, ErrorCode)`; passi 2 e 6 con `useClientSession: true` (ogni sessione del cliente presente, esito piu' grave), passi 3 e 4 senza. Rifiuti di forma invariati (`profile-delete-failed`, 1612); gruppi → `client-account-rejected` (`CommandErrorCodes.ClientAccountRejected`), EventId 1634 `CleanupClientAccountRejected` (Error, SID e motivo `administrator`/`forbidden-group`/`not-in-required-group`/`unverifiable`, mai nomi di gruppi). Descrizione nel log in `CleanupMessages`.
- **Avvio**: `ClientAccountStartupCheck` (in `Hosting/AgentStartupChecks.cs`), primo passo di `AgentStartupChecks.StartAsync`; EventId 1015 `ClientAccountForbidden` (Critical, codice 3) e 1016 `ClientAccountNotVerified` (Warning). I test di criterio 5 (`AgentStartupChecksTests`) esercitano questa classe, non l'intero servizio di avvio (che richiede cartelle, CA e journal).
- **§5.3** `src/Underdome.Shell/App.xaml.cs`: `InstanceMutex.TryAcquire(fabbrica)` (classe interna nello stesso file, per il test con fabbrica finta) tratta `UnauthorizedAccessException` come istanza gia' presente.
- Test: `ShellProcessSecurityTests`, `UserProcessLauncherTests`, `ClientSidGuardTests`, `ClientGroupMembershipTests`, `DeleteClientProfileStepTests`, `LogoffClientSessionStepTests`, `Configuration/AgentStartupChecksTests`, `AgentOptionsTests`, `ArchitectureTests.SetTokenInformationAndLocalGroups_ReachableOnlyFromDeclaredCallers`, `NativeApiAllowlist` (tre voci), `Underdome.Shell.Tests/InstanceMutexTests`; `AgentTestHost.BaseSettings` con `Agent:ClientGroups`. `PanelReasonCodesTests` verde: i testi dei due codici risultano gia' in `web/panel/src/i18n/it.ts`.
- Guida `docs/guides/pilot-m6-lockdown.md`: nota di §1 (Q130 = A) e §4 (opzione di ripiego, passi 7–11).

## Decisioni dell'utente (2026-12-30)

- I-1: impostare la DACL predefinita (`TokenDefaultDacl`) sul token duplicato prima di `CreateProcessAsUserW` (SYSTEM completo, cliente ridotto), legata all'opzione `RestrictProcessAccess`, con ripiego dichiarato se WebView2 non regge e prova sul pilota con Process Explorer sui thread secondari.
- I-2: rifiutare i SID membri di Administrators e richiedere l'appartenenza a `UnderdomeClients`; stesso controllo all'avvio dell'agente (codice di uscita 3).
- I-5: gruppo `UnderdomeMaintainers` (creato dal 079). Scelta di progetto di questo piano, non dell'utente: l'agente lo tratta come gruppo vietato per il cliente, perché un cliente in quel gruppo avrebbe AppLocker di fatto spento.
- Correggere I-1..I-5 subito, in M6.

Q130 = A confermata dall'utente (2026-12-30): la pulizia fallisce subito con `client-account-rejected`; aggiornamento dell'agente e lockdown 072 nella stessa finestra di manutenzione.

## Decisione dell'utente dopo la revisione delle correzioni (2026-12-30)

Se sul pilota WebView2 non parte con la DACL predefinita ristretta, si usa il ripiego `RestrictDefaultDacl=false` in modo permanente e si accetta il rischio residuo (thread secondari della shell raggiungibili da codice del cliente eseguito da una libreria, legato a SC-05 e mitigato dal profilo usa-e-getta). L'avviso `shell-default-dacl-unrestricted` nel pannello resta il segnale per il gestore. Si ripensa solo se diventa un problema reale.

**Stato finale: `chiuso` (2026-12-30).** M6 chiusa nello sviluppo: QA "verificato", revisione di sicurezza approvata (con riserve annotate). Collaudo sul PC pilota: `docs/guides/pilot-m6-lockdown.md`.
