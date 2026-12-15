# Decisioni prese

Registro delle decisioni già concordate con l'utente e con Max. Non cambiarle senza chiedere: se una diventa un problema, proporre l'alternativa e aspettare conferma.

| # | Decisione | Motivo |
| --- | --- | --- |
| D-01 | Solo la sala di Max (11 postazioni), configurazione mai scritta nel codice | Evoluzione a prodotto possibile in futuro |
| D-02 | Server sul tablet Surface Pro 5 (Windows 11), solo LAN | Hardware già presente in sala |
| D-03 | Stack: C# .NET 10 (agente, shell, server), React + TypeScript + Vite (frontend, pannello), SQLite | Due linguaggi, modelli condivisi; .NET 8 fuori supporto da nov 2026 |
| D-04 | Cliente come utente Windows standard; amministratore solo in manutenzione | Impedire keylogger e furto di account |
| D-05 | Nessun hook, iniezione, driver o overlay sopra i giochi | Compatibilità anticheat, motivo dell'abbandono di Pancafè |
| D-06 | Pagamento a consumo: 3,00 €/h postazioni 1–10, 4,00 €/h simulatore (11); importo con i decimali; minimo 30 minuti, anche senza giochi avviati | Regole di Max |
| D-07 | Il tempo parte al primo gioco avviato, non all'accensione né all'accesso | Non far pagare aggiornamenti e login dei launcher |
| D-08 | La sessione la apre il cliente ("Richiedi accesso", il gestore accetta) oppure il gestore dal pannello | Come Pancafè |
| D-09 | Postazioni con tastiera e mouse fisici; controller come input principale della home; niente tastiera a schermo nell'MVP | Login dei launcher dalla tastiera |
| D-10 | Overlay con Select+Start tenuti 1 secondo | Il tasto Guide non è affidabile |
| D-11 | App consentite: giochi del catalogo, launcher (Steam, Epic, Riot, Battle.net) e Discord; nessun browser | Ridurre la superficie d'attacco |
| D-12 | I clienti possono scaricare giochi; appaiono nella home solo dopo approvazione del gestore | Richiesta di Max |
| D-13 | Aggiornamenti dei giochi avviati da Max dal pannello, dopo il controllo giornaliero | Richiesta di Max |
| D-14 | Un account di sala per postazione (10) + account personale di Max sulla 11 | Aggiornamenti in parallelo |
| D-15 | Rollout: un PC pilota, poi 3, poi 11 | Regola fissa dell'utente |
| D-16 | Rete: router dedicato con whitelist DNS dietro il modem Optima, da risolvere dopo | Non blocca lo sviluppo |
| D-17 | Design: stile del sito underdomegv.it (verde fosforo, nero, strisce di pericolo, monospazio stile terminale) | Identità della sala |
| D-18 | Di Pancafè, più avanti: tariffe a fasce orarie, statistiche, vista remota | Fase 3 |
| D-19 | La pulizia parte appena il gestore chiude il conto, come "Pagato" o "Da pagare dopo"; il pagamento resta registrato nella sessione, separato dallo stato della postazione | Non lasciare postazioni ferme con gli account del cliente dentro; coerente con le sessioni non pagate di PN-07 (approvata il 2026-12-09, M0 D1) |
| D-20 | Spegnere una postazione con una sessione aperta richiede conferma ed esegue "Termina sessione e spegni" (conto, pulizia, spegnimento) | Nessuna sessione persa per errore (M0 D2) |
| D-21 | All'accensione la postazione passa dallo stato Avvio: Manutenzione solo se richiesta, altrimenti Pulizia e poi Pronta; con una sessione aperta la riprende (TR-06) | CV-02 senza imporre la manutenzione a ogni accensione (M0 D3) |
| D-22 | Da Bloccata si esce solo dal pannello: Riprova pulizia, Manutenzione o Spegni | La specifica non lo definiva (M0 D4) |
| D-23 | Il minimo di fatturazione si congela all'apertura della sessione, come la tariffa | Una modifica non cambia i conti aperti (M0 D5) |
| D-24 | HTTPS con certificato autogenerato dal server: impronta fissata negli agenti, certificato installato una volta su tablet e telefono del gestore | SC-13 senza infrastruttura esterna (M0 D6) |
| D-25 | Porta proposta del server 5443, configurabile, da confrontare con le porte di Pancafè prima di M2 | SV-05 (M0 D7) |
| D-26 | Riavvio imprevisto dell'agente: trigger `AgentRestarted` da ogni stato tranne Spenta verso Avvio; all'avvio una sessione aperta vince sulla manutenzione | Senza, dopo un blackout la ripresa (TR-06) e la pulizia (CV-02) erano transizioni vietate (M2 Q06, 2026-12-10) |
| D-27 | Comando `BeginCleanup` dal server all'agente quando il gestore chiude il conto (pagato o da pagare), confermato e riconsegnato come gli altri | Mancava un comando per D-19 (M2 Q28) |
| D-28 | Comando `Lock`: riporta alla schermata di blocco, ammesso solo in Pronta e RichiestaAccesso; con una sessione aperta si usa "Termina sessione" | La semantica non era definita (M2 Q26) |
| D-29 | Nessuna API REST del pannello prima della M3: le operazioni di amministrazione in M2 passano dalla riga di comando `Underdome.Server.exe admin …` sul tablet | Niente endpoint che modificano dati senza login dell'operatore (SC-13, M2 Q21) |
| D-30 | Codici di uscita del server: chi rileva un errore di avvio (database, certificati) imposta direttamente il codice (3 = non avviabile per dati o configurazione) con un EventId proprio; niente eccezioni di configurazione usate come scorciatoia | Diagnosi chiara sul tablet; scelta dell'utente sui piani 007/008/009 (2026-12-10) |
| D-31 | La cartella dei certificati e i file `.dpapi` devono avere un'ACL ristretta: se sono leggibili da gruppi ampi il server non parte (codice 3); `Storage:RestrictAcl=false` ammesso solo in Development | Con DPAPI LocalMachine chi legge il file ha la chiave della CA (revisione 008, scelta dell'utente 2026-12-10) |
| D-32 | La CA locale ha l'estensione NameConstraints: può firmare solo per la subnet della sala e i nomi del tablet, da configurazione | La CA è installata come radice sul telefono del gestore: senza vincoli chi ruba la chiave intercetta qualunque sito (revisione 008, scelta dell'utente 2026-12-10) |
| D-33 | Il catalogo resta compilato a mano da Max nel pannello (nome, comando, eseguibile/cartella, postazioni): l'agente non rileva né propone giochi installati. La segnalazione automatica dei giochi scaricati (PN-11, DL-02) resta in Fase 2 | Scelta dell'utente con Max (2026-12-15): controllo manuale completo |
| D-34 | I matcher degli eseguibili ammettono qualunque cartella, anche la radice di un'unità (`D:\`): è Max a indicare la cartella dei giochi. Ogni `.exe` sotto quella cartella fa partire il tempo, launcher compresi se installati lì | Scelta dell'utente (2026-12-15), piano 034 |
| D-35 | Copertine e loghi: Max li carica da file oppure da un indirizzo internet; nel secondo caso è il server a scaricare l'immagine, la verifica come un caricamento e la distribuisce. Le postazioni non accedono mai a internet per le immagini (FE-11) | Scelta dell'utente (2026-12-15) |
