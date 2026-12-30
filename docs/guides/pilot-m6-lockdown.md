# Collaudo M6 sul PC pilota – blindatura della postazione

Guida dei collaudi di M6 sul PC pilota (D-15: prima un PC, poi 3, poi 11). Ogni piano scrive solo la propria sezione; gli esiti si annotano in `docs/06-collaudo-pilota.md`.

## 1. Prerequisiti e ordine di esecuzione

_Da scrivere con il piano 072._

## 2. Lockdown: utente, accesso automatico, shell, scorciatoie

_Da scrivere con il piano 072._

## 3. AppLocker: audit, rapporto, applicazione

_Da scrivere con il piano 073._

## 4. Shell protetta e adozione (piano 069)

Cosa cambia (rilievi N-1, N-3, N-4, N-5; Q112–Q114 = A):

- la shell avviata dall'agente nasce con un descrittore ristretto del processo e del thread iniziale: `SYSTEM` controllo completo; utente cliente e `OWNER RIGHTS` solo `Synchronize` e `Query limited information`. Il cliente non può terminarla, sospenderla, leggerne o scriverne la memoria, né riscriverne i permessi. Le voci del catalogo (giochi, launcher) nascono come prima;
- l'agente sorveglia la shell sull'handle ricevuto alla creazione (nessuna riapertura per PID) e, dopo un proprio riavvio, adotta la shell trovata solo se percorso, sessione e utente letti su un unico handle tornano; altrimenti la tratta come estranea;
- una shell estranea viene terminata anche se non si riesce a sorvegliarla;
- `Underdome.SessionHost.exe` è il segnaposto che il 072 imposterà come shell di Winlogon dell'utente cliente: non fa nulla e resta aperto fino al logout. La shell vera la avvia sempre l'agente.

Opzione di ripiego (Q114): `Agent:Shell:RestrictProcessAccess` (predefinita `true` in `appsettings.json`). Va messa a `false` **solo** se WebView2 non parte col descrittore (passo 3), in `%ProgramFiles%\Underdome\Agent\appsettings.Local.json`, dentro `"Agent"`:

```json
"Shell": { "RestrictProcessAccess": false }
```

Con `false` l'agente scrive un `Warning` (EventId 1761 `ShellProcessAccessUnrestricted`) e manda l'avviso `shell-unrestricted` al pannello, una volta per avvio.

Registro dell'agente (da PowerShell amministratore):

```powershell
Get-WinEvent -FilterHashtable @{ LogName = 'Application'; ProviderName = 'Underdome.Agent'; Id = 1753, 1754, 1755, 1756, 1760, 1761, 1762 } -MaxEvents 50 |
    Format-Table TimeCreated, Id, Message -AutoSize -Wrap
```

EventId: 1753 `ShellStarted`, 1754 `ShellRestarted` (con i ms dall'uscita), 1755 `ShellAdopted`, 1756 `ShellExited`, 1760 `ForeignShellTerminated` (con `sorvegliata: True|False`), 1761 `ShellProcessAccessUnrestricted`, 1762 `ShellAdoptionRejected` (motivo `path`, `session`, `user` o `not-openable`).

Passi, **prima che AppLocker sia in modalità Applica** (073) e con l'agente e la shell aggiornati. Process Explorer (Sysinternals) va copiato sul pilota da un amministratore, in una cartella leggibile dal cliente (es. `C:\Strumenti`), e rimosso a fine collaudo.

1. [ ] **Il cliente non apre la shell.** Avvia Process Explorer **non elevato** come cliente: da un prompt aperto come cliente prima del lockdown, oppure da amministratore con `runas /user:<PC>\Cliente "C:\Strumenti\procexp64.exe"`. Proprietà di `Underdome.Shell.exe`: schede **Threads** e **Memory** → "Access denied" (o vuote); clic destro → **Kill Process** → "Access is denied". Atteso: la shell resta aperta, nessun `ShellExited` nel registro.
2. [ ] **Permessi visti da amministratore.** Process Explorer **elevato** → proprietà di `Underdome.Shell.exe` → scheda **Security** → **Permissions**: `SYSTEM` controllo completo; l'utente cliente e `OWNER RIGHTS` solo `Synchronize` e `Query limited information`; nessun'altra voce. Un gioco avviato dalla shell, invece, mostra i permessi predefiniti (nessun descrittore sui giochi).
3. [ ] **WebView2 funziona col descrittore.** Schermata di blocco, accesso del cliente, home, avvio di un gioco dal catalogo, navigazione col controller e ritorno alla shell (AG-07). Se WebView2 non parte (schermo nero o finestra vuota, errori nel registro `Underdome.Shell`): annota il messaggio d'errore, imposta `RestrictProcessAccess` a `false` come sopra, `Restart-Service Underdome.Agent`, chiudi la shell da amministratore (passo 5), verifica che quella nuova funzioni e che sul pannello arrivi l'avviso `shell-unrestricted` (EventId 1761 nel registro). Riporta il caso: serve un rilavoro del piano per trovare i diritti minimi.
4. [ ] **Adozione dopo il riavvio dell'agente.** Con la shell aperta e il cliente collegato, da amministratore `Restart-Service Underdome.Agent`. Atteso: la shell resta (stesso PID in Gestione attività), nel registro 1755 `ShellAdopted` e nessun 1760; sul pannello un solo avviso `shell-adopted` (dopo il 075 con il testo dedicato). Ripetendo il riavvio arriva un nuovo avviso per ogni avvio dell'agente, mai più di uno per avvio.
5. [ ] **Riavvio entro 3 s (AG-08).** Da amministratore: `Stop-Process -Name Underdome.Shell -Force`. Atteso: nuova shell entro 3 s, nel registro 1754 `ShellRestarted` con un valore in ms ≤ 3000.
6. [ ] **Dopo il 072 (shell di Winlogon).** Accesso automatico del cliente; in Gestione attività da amministratore (scheda Dettagli, colonna "Sessione"): nella sessione del cliente `Underdome.SessionHost.exe` e **una sola** `Underdome.Shell.exe`, nessun `explorer.exe`; nel registro nessun 1760 `ForeignShellTerminated` e nessun avviso `foreign-shell` sul pannello.

Esiti (PID, schermate di Process Explorer, valori in ms) in `docs/06-collaudo-pilota.md`.

## 5. Ambiente dal profilo

_Da scrivere con il piano 070._

## 6. Profilo usa-e-getta e pulizia dei launcher, test SC-09

_Da scrivere con il piano 071._

## 7. Avvisi nel pannello

_Da scrivere con il piano 075._

## 8. Riprova pulizia con comandi scaduti (piano 074)

Nessun passo manuale nuovo. Il piano 074 (rilievo N-8) fa valutare al server come scaduto un "Riprova pulizia" ancora `Pending` o `Delivered` ma già oltre la scadenza, anche prima che il controllo periodico delle scadenze lo segni `Scaduto` (SC-10, D-22, CV-02). Il caso dipende da una finestra di pochi secondi tra la scadenza e il controllo periodico (`Commands:SweepIntervalSeconds`) e non si riproduce a mano in modo affidabile; è coperto dai test automatici:

- `tests/Underdome.Server.Tests/Commands/RetryCleanupCorrelationTests.cs`, casi `Select074_*` ed `EffectiveStatus074_*`;
- `tests/Underdome.Server.Tests/Commands/RetryCleanupReconciliationTests.cs`, casi `OverduePendingNeverDelivered_*` (comando mai consegnato: la postazione resta `Bloccata`, motivo `expired-not-delivered` nell'evento 1364) e `OverdueDelivered_*` (comando consegnato prima della scadenza, pulizia entro tolleranza dell'orologio più `Agents:RetryCleanupExpiredGraceSeconds`: la postazione torna `Pronta`, voce `RetryCleanupReconciled`).

Sul PC pilota resta valido il collaudo della sezione "Riprova pulizia (piani 050, 052, 056)" di `docs/guides/pilot-m4-agent-shell.md` (paragrafo 8): i tre casi (normale, cavo staccato prima di premere, senza consenso alla pulizia parziale) devono dare gli stessi esiti anche con questo piano. Nel caso del cavo staccato, se nel registro compare l'evento 1364 `CleanupStartedWhileBlocked`, il campo `reason` è `expired-not-delivered` o `no-candidate`, mai un collegamento.

## 9. Rimozione del lockdown

_Da scrivere con i piani 072 e 073._
