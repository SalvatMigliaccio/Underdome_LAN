# Piano di lavoro

Ordine in cui costruire il sistema. Ogni milestone ha un risultato verificabile e cita i requisiti di `01-specifica-requisiti.md`.
Regola fissa: ogni cosa che gira sulle postazioni si prova **prima su un solo PC pilota**.

Stato: `[ ]` da fare · `[~]` in corso · `[x]` fatto. Aggiornare questo file a ogni milestone chiusa.

---

## M0 – Progettazione tecnica (prima di scrivere codice applicativo)

Risultato: `docs/04-progettazione-tecnica.md`, approvato dall'utente il 2026-12-09. **Chiusa.**

- [x] Modello dei dati SQLite: postazioni, profili, tariffe, sessioni, eventi di sessione, catalogo, assegnazioni catalogo↔postazioni, operatori, comandi, aggiornamenti, registro (CV-01, TR-01..06, PN-14, NF-06). → `04-progettazione-tecnica.md` §2 (approvato 2026-12-09).
- [x] Macchina a stati della postazione (diagramma in specifica) con eventi e transizioni ammesse, inclusa la riconciliazione dopo un crash (CV-02, TR-06, NF-04). → `04-progettazione-tecnica.md` §3 (approvato 2026-12-09).
- [x] Protocollo agente↔server: hub SignalR, messaggi (comandi, eventi, heartbeat), autenticazione con token per postazione, coda offline e riconsegna idempotente (AG-02, AG-03, AG-04, SC-13, TR-04). → `04-progettazione-tecnica.md` §4 (approvato 2026-12-09).
- [x] Protocollo shell↔agente: named pipe locale, messaggi, sicurezza della pipe (solo SYSTEM e l'utente cliente). → `04-progettazione-tecnica.md` §5 (approvato 2026-12-09).
- [x] API REST e hub del pannello (PN-*). → `04-progettazione-tecnica.md` §6 (approvato 2026-12-09).
- [x] Calcolo dell'importo come funzione pura con casi di test (TR-02): 20 min → 1,50 €/2,00 €; 1 h 40 min → 5,00 €/6,67 €; sessione senza giochi → minimo. → `04-progettazione-tecnica.md` §7 (approvato 2026-12-09).
- [x] Struttura della soluzione e dei progetti (vedi `CLAUDE.md`) → `04-progettazione-tecnica.md` §1 (approvato 2026-12-09).

## M1 – Fondamenta del repository

Chiusa il 2026-12-10: piani `docs/plans/001`–`004` verificati da `qa-engineer`, revisione leggera di `security-reviewer`, `./scripts/ci.ps1` verde nel repository e su un clone pulito.

- [x] Soluzione .NET 10 `Underdome.sln` con i progetti di `CLAUDE.md`, `Directory.Build.props` (nullable, warnings as errors, analyzers). Piani 001 e 002.
- [x] Workspace web (`web/`) con `client-ui` e `panel` (Vite + React + TS) e pacchetto condiviso `design-system` (token da `docs/design/tokens.css`). Piano 003.
- [x] Test: xUnit per .NET, Vitest per web. Script `scripts/build.ps1` e `scripts/test.ps1` che fanno tutto. Piano 004 (più `ci.ps1`, `dev.ps1`, Pester e PSScriptAnalyzer).
- [x] CI locale: build + test verdi (6 xUnit, 20 Vitest, 52 Pester, PSScriptAnalyzer senza problemi).

Rimandati dalla revisione di sicurezza: server che rifiuta l'avvio senza HTTPS (M2); test più severi contro il codice nativo in agente e shell, Content-Security-Policy (prima di M4); proxy di sviluppo, scope npm `@underdome` (minori).

## M2 – Server minimo (sul PC di sviluppo, poi sul tablet)

Chiusa il 2026-12-11: tutti i piani `docs/plans/005`–`015` sono **`chiuso`**, verificati da `qa-engineer` e approvati da `security-reviewer` (revisioni dedicate `008` e `010` + revisione finale M2 su `007`, `009`, `011`, `013`, `014`), `./scripts/ci.ps1` verde. Restano solo i collaudi fisici sul tablet e sul PC pilota da eseguire con l'utente (`docs/guides/server-install.md` passi 1, 11, 12, 13.1, 14 e skill `pilot-pc-checklist`).

- [x] Servizio Windows ASP.NET Core con SQLite e migrazioni (SV-01, SV-02). *(Piani 007, 008, 009 `chiuso`; collaudo fisico servizio e CA sul tablet in `docs/guides/server-install.md` passi 1–11.)*
- [x] Hub agenti con autenticazione per postazione (SC-13). *(Piani 010, 011, 013 `chiuso` — registrazione, token Bearer, `/hubs/agent` WebSockets, comandi, eventi, riconciliazione, CLI `admin`, `tools/Underdome.FakeAgent`; collaudo fisico in §13.1.)*
- [x] Sessioni a eventi e calcolo importo (TR-01..05) con test. *(Piani 005, 006, 011, 012, 013 `chiuso`, tutti i casi `billing-rules` coperti in dominio e sul server.)*
- [x] Wake-on-LAN (WL-01..03). *(Piano 014 `chiuso` — magic packet, broadcast diretto LAN, `WakingUp`/timeout, sveglie programmate + DST, `admin wake`; collaudo fisico WL-04 sul PC pilota in guida §14 e `pilot-pc-checklist`.)*
- [x] Backup giornaliero (SV-03). *(Piano 015 `chiuso`; collaudo su chiavetta USB sul tablet in guida §12.)*
- [x] Porta configurabile, nessun conflitto con Pancafè (SV-05). *(Piano 007 `chiuso`; verifica porte di Pancafè sul tablet al passo 1 della guida prima dell'installazione.)*

## M3 – Pannello MVP

Riferimento visivo: mockup G1–G3 in `docs/design/mockup/`. Piani `016`–`033` **`chiuso`** (2026-12-14): `016`–`028` con `Q36`–`Q53`; `029`–`033` correggono i rilievi della revisione finale `security-reviewer` M2/M3 (`Q54`–`Q60`). Suite completa verde (`ci.ps1`: 1712 xUnit, 277 Vitest, 124 Pester). Restano i collaudi fisici su tablet, telefono e PC di sviluppo indicati nei piani.

- [x] Login operatore con PIN, scadenza per inattività (PN-14, SC-14). *(Piani 016, 023, 029, 031, 032 `chiuso`; collaudo su tablet e telefono da eseguire con l'utente.)*
- [x] Mappa postazioni in tempo reale (PN-01), richieste di accesso con suono (PN-02), comandi singoli e di gruppo (PN-03, PN-04). *(Piani 017, 021, 023, 024 `chiuso`; collaudo visivo/audio su tablet da eseguire con l'utente.)*
- [x] Conto a fine sessione, segna come pagato, resoconto del giorno, storico ed export CSV (PN-06..09). *(Piani 018 e 025 `chiuso`; collaudo su tablet da eseguire con l'utente.)*
- [x] Catalogo con finestra "Aggiungi gioco" e caricamento immagini (PN-10), tariffe e profili (PN-12, PN-13). *(Piani 019, 020, 026, 027, 030 `chiuso`; collaudo su tablet e console del browser senza errori CSP da eseguire con l'utente.)*

## M4 – Agente e shell (PC di sviluppo, poi PC pilota)

- [x] Servizio agente: avvio automatico, riconnessione, comandi, segnalazioni (AG-01..05). Piani 036–038, 050–056.
- [x] Shell WebView2 come shell dell'utente cliente, riavvio entro 3 s (AG-06, AG-08). Shell e riavvio fatti (piani 040, 042, 051, 054); AG-06 chiusa con M6 (segnaposto `SessionHost` del 069 come shell di Winlogon, impostato dal 072), da confermare sul pilota (Q68).
- [x] Avvio voci del catalogo e riconoscimento del processo di gioco, inizio del tempo al primo gioco (AG-07, AG-09, TR-03). Piani 034, 035, 039, 044.
- [x] Chiusura applicazioni (AG-10), spegnimento/riavvio ordinato (WL-05). Piano 045.
- [x] Verifica vincoli anticheat: nessun hook, nessuna iniezione (AG-11..13). Piano 047 e test di architettura; partite reali con anticheat da annotare voce per voce in `docs/06-collaudo-pilota.md`.

**M4 chiusa il 2026-12-29.** Piani 034–056 `chiuso`. CI: 2712 xUnit (1 saltato), 400 Vitest, 259 Pester. Prova generale riuscita su tablet e PC di Max.

## M5 – Frontend postazione MVP

Riferimento visivo: mockup 1–4 in `docs/design/mockup/`.

- [x] Schermate Blocco, Home, Avvio, Fine sessione, Manutenzione (tabella schermate). Piani 060–064; "Collegamento in corso" dopo una caduta dell'agente con 066–067.
- [x] Navigazione con controller, focus visibile e animazioni di selezione (FE-05..08, FE-12), pausa con gioco in corso (FE-04). Piani 059, 068; esclusione del volante con 057–058. Suoni: il piano 065 (audio senza clic) si applica solo se il collaudo lo richiede.
- [x] Catalogo dal server con cache locale (FE-09..11). Piani 039 (cache dell'agente) e 062.
- [x] Barra tempo/importo e messaggio prima del primo gioco (TR-07). Piani 058 (conto finale dal server), 062–064.

**M5 chiusa il 2026-12-29.** Piani 057–064 e 066–068 `chiuso`, 065 condizionale. CI: 2755 xUnit (1 saltato), 662 Vitest, 259 Pester. `--ud-text-muted` schiarito a `#a3b1c4` (contrasto AA), anche nel canvas. Collaudo sul PC pilota da fare con `docs/guides/pilot-m5-client-ui.md` e annotare in `docs/06-collaudo-pilota.md`.

## M6 – Lockdown e pulizia (PC pilota)

- [x] Script PowerShell idempotente: utente cliente standard, shell personalizzata, criteri e registro per scorciatoie (SC-01, AG-06, AG-13). Piani 072, 080 (`scripts/lockdown`), segnaposto `Underdome.SessionHost` del 069.
- [x] AppLocker/WDAC con elenco consentiti (SC-03..05). AppLocker (Q125), piani 073, 079: Exe e Dll, divieti per editore Microsoft, gruppo `UnderdomeMaintainers`. Prima Audit, poi Enforce sul pilota.
- [x] Profilo cliente usa-e-getta e pulizia mirata dei launcher (SC-06, SC-07, AG-05) con test scritti per Steam, Epic, Riot, Battle.net, Discord (SC-09). Piani 070, 071, 078 (anche EA app e Ubisoft Connect).
- [x] Postazione non torna Pronta se la pulizia fallisce (SC-10, CV-02). Piani 071, 074, 075, 076, 078, 081 (motivo nel pannello, "Riprova senza controllo cartelle").
- [x] Rilievi di sicurezza rimandati da M4 (N-1…N-8, DLL, COM/AppCompatFlags, Winlogon vs Q93, WebClient): chiusi nel codice dai piani 069–081, da confermare con il collaudo. N-1 dipende da WebView2 con la DACL ristretta: se non regge si usa il ripiego `RestrictDefaultDacl=false` e si accetta il rischio (decisione dell'utente, piano 077).

**M6 chiusa nello sviluppo il 2026-12-30.** Piani 069–081 `chiuso`. CI: 3150 xUnit (1 saltato), 714 Vitest, 675 Pester (7 saltati: AppLocker non disponibile su Windows Home del PC di sviluppo). Il collaudo sul PC pilota va fatto con `docs/guides/pilot-m6-lockdown.md`, in quest'ordine: edizione di Windows (deve essere Pro), Q132 (rientro del cliente dopo il logout) e WebView2 con la DACL ristretta per primi; poi lockdown 072/080, AppLocker in Audit, test SC-09, AppLocker in Enforce. Esiti in `docs/06-collaudo-pilota.md`.

Rimandati da M6 (decisioni dell'utente, da riprendere dopo il collaudo):
- m3: vietare per SID anche gli altri gruppi privilegiati (Backup/Account/Server/Print Operators, Power Users, Network Configuration Operators, Hyper-V Administrators) per l'account cliente.
- m5: `secedit.exe` chiamato con percorso completo.
- m6: avviso nel pannello per uscite ripetute della shell subito dopo l'avvio (mutex d'istanza occupabile).
- m7: correggere la nota su COM/DLL nel piano 073 (le DLL nelle librerie restano caricabili durante la sessione, rischio SC-05).
- m8: `npm audit fix` sulla dipendenza di sviluppo `minimatch`.
- `ClientSessions.Find` con utente `null` da trattare come "non verificabile".
- Pannello: mostrare "Riprova senza controllo cartelle" anche se l'avviso è stato segnato come visto (serve l'ultimo codice di pulizia dal server).
- Testi dedicati nel pannello per i codici che oggi usano il testo generico (`pipe-squatted`, `client-user-missing`, ecc.).
- Edge e Internet Explorer restano AVVISO in `Test-UnderdomeLockdown`: verificare il blocco AppLocker anche lì.
- Piano dedicato se la verifica Q132 mostra il rientro immediato del cliente.

## M7 – Collaudo Fase 1

- [ ] Checklist PC pilota completa (skill `pilot-pc-checklist`), poi 3 postazioni.
- [ ] NF-01..04 misurati e annotati.

## M8 – Fase 2

- [ ] Overlay Select+Start (FE-08, mockup 4).
- [ ] Aggiornamenti dal pannello e manutenzione (MN-01..11, mockup G2).
- [ ] Giochi scaricati da approvare (DL-01..03, PN-11).
- [ ] Installer per postazione e auto-aggiornamento con rollback (NF-07, NF-08).
- [ ] Estensione a 11 postazioni, spegnimento di Pancafè.
