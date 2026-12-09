# Specifica requisiti – Launcher e gestionale Sala LAN

Versione del 2026-11-27 · fonte: documento "Specifica requisiti – Launcher e gestionale Sala LAN" (Claude Docs).
I requisiti hanno un ID (es. `TR-03`): citarli in commit, PR, test e issue.

## Contesto, obiettivi e confini

Il progetto sostituisce Pancafè Pro nella sala LAN di Max (Underdome Gamer's Vault, 11 postazioni) con un sistema proprio. Ha due parti: un'interfaccia in stile SteamOS sulle postazioni e un gestionale sul tablet Windows della sala. Il motivo principale del cambio è che Pancafè blocca molti anticheat e i clienti non riescono a giocare a tutti i titoli.

**Obiettivi**

- Il cliente usa la postazione da un'interfaccia semplice, guidabile con il controller, che mostra solo le applicazioni decise dal server: giochi, launcher e Discord.
- Il gestore governa le postazioni dal tablet come fa oggi con Pancafè: accensione con Wake-on-LAN, sessioni, tempi, conto, spegnimento, aggiornamenti dei giochi.
- Nessun account di un cliente resta sulla postazione dopo la sua sessione.
- Tutti i giochi con anticheat (EAC, BattlEye, Vanguard, Ricochet) funzionano.

**Confini della prima versione**

- Solo la sala di Max, niente multi-sala né licenze. La configurazione però non va scritta nel codice (postazioni, tariffe, catalogo, percorsi), così un'evoluzione a prodotto resta possibile.
- Fuori dall'MVP: tessere e credito prepagato, vendita di prodotti del bar, fatturazione e scontrino fiscale, prenotazioni. Di Pancafè si riprenderanno più avanti tariffe a fasce orarie, statistiche e vista remota dello schermo (Fase 3).
- Regola di rilascio: ogni funzione si prova prima su **un solo PC pilota**, poi su 3, poi su tutte le 11 postazioni.

## Attori e glossario

| Termine | Significato |
| --- | --- |
| Cliente | Chi gioca in sala. Usa la postazione con controller, mouse e tastiera, e può entrare con i propri account (Epic, Riot, Battle.net, Discord). |
| Gestore | Max o un suo operatore. Lavora dal pannello sul tablet ed entra con un PIN personale. |
| Postazione | Uno degli 11 PC. La postazione 11 è il simulatore di guida con Fanatec. |
| PC pilota | La postazione di prova su cui si installa e verifica ogni novità prima di estenderla alle altre. |
| Server | Il servizio sul tablet Windows (Surface Pro 5, Windows 11): tiene lo stato, le sessioni, il catalogo e inoltra i comandi. |
| Pannello | L'interfaccia web del server per il gestore. Si apre sul tablet o sul telefono in sala. |
| Agente | Il servizio di Windows su ogni postazione che esegue i comandi del server: blocco, avvio, pulizia, spegnimento. |
| Shell | L'interfaccia in stile SteamOS che sostituisce il desktop di Windows sulla postazione. |
| Catalogo | L'elenco delle applicazioni avviabili (giochi, launcher, Discord), definito sul server. |
| Sessione | L'intervallo dall'accesso concesso alla chiusura, su cui si calcola il conto. |
| Manutenzione | Lo stato in cui la postazione si aggiorna con l'account di sala, senza clienti. |

## Ciclo di vita della postazione e richiesta di accesso

Ogni postazione è sempre in uno solo di questi stati. Si paga dal primo gioco avviato alla chiusura (minimo 30 minuti).

```mermaid
stateDiagram-v2
    [*] --> Spenta
    Spenta --> Manutenzione: accensione con manutenzione richiesta (D-21)
    Manutenzione --> Pronta: aggiornamenti finiti + pulizia
    Pronta --> RichiestaAccesso: cliente preme "Richiedi accesso"
    RichiestaAccesso --> Pronta: rifiutata / scaduta (5 min)
    RichiestaAccesso --> SessioneAperta: gestore accetta
    Pronta --> SessioneAperta: gestore apre dal pannello
    SessioneAperta --> InGioco: primo gioco avviato (parte il tempo)
    InGioco --> Chiusura: termina (cliente o gestore)
    SessioneAperta --> Chiusura: termina (si paga il minimo)
    Chiusura --> Pulizia: conto chiuso (pagato o da pagare, D-19)
    Pulizia --> Pronta: pulizia riuscita
    Pulizia --> Bloccata: pulizia fallita (avviso al gestore)
    Pronta --> Spenta: spegni
```

Il cliente preme "Richiedi accesso" sulla schermata di blocco, la richiesta arriva al server e il tablet la mostra con un suono. Se il gestore accetta si apre la sessione e il tempo parte con il primo gioco avviato. Se rifiuta, la postazione torna Pronta. Il gestore può anche aprire una sessione direttamente dal pannello, e da qualunque stato può spegnere la postazione.

- **CV-01** Ogni cambio di stato è un evento salvato sul server, con orario e autore.
- **CV-02** La pulizia avviene sempre prima di Pronta, anche dopo un crash o una mancanza di corrente.
- **CV-03** Le richieste di accesso non gestite entro 5 minuti scadono, e la postazione lo mostra al cliente.

## Frontend della postazione (stile SteamOS e Underdome)

Il frontend è un'interfaccia a schermo intero per lo schermo da gioco ("10-foot UI"), con lo stesso linguaggio visivo del sito Underdome. Mostra solo le applicazioni che il server assegna a quella postazione, e il cliente non vede mai Windows. Riferimento visivo: `docs/design/` (design system e mockup).

### Identità visiva

- **FE-01** Palette, font, logo e tono del sito underdomegv.it, raccolti in un design system condiviso con il pannello (`docs/design/design-system.md`).
- **FE-02** Lo schema del sito diventa la home: titolo "SELEZIONA IL TUO GIOCO", card grandi numerate (01, 02, 03…) con logo e una riga di descrizione, invito "ENTRA →" sulla card selezionata.
- **FE-03** Risoluzione di riferimento 1920×1080, scalabile fino a 2560×1440 senza perdita di leggibilità. Testo minimo leggibile da un metro.
- **FE-04** Animazioni brevi (meno di 200–250 ms) e fluide a 60 fps sul PC meno potente della sala, senza rubare risorse al gioco: con un gioco in corso il frontend è in pausa.

### Schermate

| Schermata | Quando | Contenuto |
| --- | --- | --- |
| Blocco | Postazione pronta, nessuna sessione | Logo Underdome, numero postazione, pulsante "Richiedi accesso", stato della richiesta, tariffa e minimo |
| Home | Sessione aperta | Righe di card: Giochi, Launcher e App (Discord). Barra in alto con postazione, tempo trascorso e importo maturato |
| Dettaglio gioco | Selezione di una card | Copertina, launcher di riferimento, "Gioca", nota se il primo avvio richiede l'accesso all'account |
| Avvio | Dopo "Gioca" | Nome del gioco, barra di caricamento animata, passaggi (apertura launcher, controllo aggiornamenti, avvio gioco), "il tempo non è ancora partito" |
| Overlay | Select+Start durante il gioco | Postazione, tempo e importo; Torna al gioco, Torna alla home, Passa a Discord, Chiudi gioco, Chiama lo staff, Termina sessione |
| Fine sessione | Chiusura | Tempo totale, importo, "Paga al banco", poi pulizia in corso |
| Manutenzione | Stato manutenzione | Messaggio "Postazione in aggiornamento" e avanzamento |

### Navigazione e input

- **FE-05** Tutto si usa con il controller: croce o stick per muoversi, A per confermare, B per tornare indietro, dorsali LB/RB per cambiare sezione. Il focus è sempre visibile (bordo, ingrandimento, bagliore, suono).
- **FE-06** Mouse e tastiera funzionano in parallelo, perché le postazioni li hanno. I login nei launcher si fanno con la tastiera fisica: la tastiera a schermo non serve nell'MVP.
- **FE-07** Supporto per controller XInput (Xbox) e DualSense/DualShock. Sulla postazione 11 il volante Fanatec è escluso dalla navigazione.
- **FE-08** L'overlay si apre tenendo premuti Select+Start per un secondo, perché il tasto Guide non è sempre leggibile dalle API standard. La combinazione si configura dal server.
- **FE-12** Animazioni di selezione delle card: la card selezionata si alza e si ingrandisce (transizione ~220 ms), bordo verde con bagliore pulsante, "ENTRA →" che entra con uno scorrimento; le altre card si attenuano.

### Catalogo definito dal server

- **FE-09** Il frontend non scansiona il disco. Riceve dal server l'elenco delle applicazioni per quella postazione (nome, copertina, logo, riga di descrizione, ordine, riga di appartenenza, comando di avvio) e lo tiene in cache, così funziona anche se il tablet non risponde.
- **FE-10** Le voci il cui eseguibile non è presente sulla postazione restano nascoste. Lo stato "installato" arriva dall'agente.
- **FE-11** Copertine e loghi si caricano dal pannello e si distribuiscono alle postazioni, che non scaricano immagini da internet.

## Agente della postazione

L'agente è diviso in due processi. Un servizio di Windows con privilegi di sistema esegue i comandi, e la shell gira nella sessione del cliente con privilegi da utente standard e mostra il frontend. Così il cliente non può fermare la parte che comanda.

### Servizio

- **AG-01** Parte con Windows prima di qualsiasi accesso e si riavvia da solo se si chiude.
- **AG-02** Si collega al server in uscita e si ricollega da solo. Senza server la postazione resta nello stato in cui era, e il tempo della sessione si conta in locale e si sincronizza dopo.
- **AG-03** Esegue i comandi del server: concedi accesso, blocca, termina sessione, spegni, riavvia, entra in manutenzione, mostra messaggio.
- **AG-04** Segnala al server: stato, applicazione in primo piano, giochi installati, esito della pulizia, problemi.
- **AG-05** Prepara la sessione del cliente con un profilo Windows nuovo (vedi Sicurezza) e la ripulisce alla chiusura.

### Shell e avvio delle applicazioni

- **AG-06** La shell sostituisce explorer.exe per l'utente cliente: niente desktop, barra o menu Start.
- **AG-07** Avvia solo voci del catalogo, con il loro comando (link protocollo dei launcher come `steam://rungameid/…`, oppure il percorso dell'eseguibile).
- **AG-08** Se la shell si chiude o va in crash, il servizio la riavvia entro 3 secondi.
- **AG-09** Riconosce quale voce del catalogo è in esecuzione dal nome e dal percorso del processo, per il pannello, per il conteggio (TR-03) e per le statistiche.
- **AG-10** Può chiudere un'applicazione su richiesta dell'overlay o del pannello.

### Vincoli per gli anticheat

- **AG-11** Niente hook globali su tastiera o mouse, niente iniezione nei processi, niente driver, niente overlay disegnati sopra i giochi. L'overlay è la shell stessa, portata in primo piano.
- **AG-12** Si usano solo API standard di Windows: servizi, sessioni utente, elenco processi, finestra in primo piano.
- **AG-13** Le scorciatoie di Windows (tasto Win, Win+R, Ctrl+Shift+Esc, le opzioni di Ctrl+Alt+Canc) si disattivano con criteri e registro, mai con hook.

## Server e pannello di gestione

Il server gira sul tablet Windows della sala, sempre acceso, e il pannello replica il modo di lavorare di Pancafè: una mappa delle postazioni con lo stato a colori, e su ogni postazione i comandi a portata di un tocco.

### Server

- **SV-01** Gira come servizio di Windows, parte all'accensione del tablet senza che nessuno debba accedere.
- **SV-02** È l'unica fonte di verità su postazioni, sessioni, tariffe e catalogo. Salva i dati in un database locale.
- **SV-03** Backup automatico giornaliero del database su chiavetta o cartella esterna, con almeno 30 giorni di storico.
- **SV-04** Funziona solo in LAN. L'accesso da fuori sala non è previsto nell'MVP.
- **SV-05** Può convivere con Pancafè sullo stesso tablet durante la migrazione, senza conflitti di porte.

Il tablet è un Surface Pro 5 con Windows 11, sufficiente per server e database. Siccome resta sempre in carica, conviene attivare dal firmware del Surface il limite di carica della batteria, se disponibile.

### Pannello: mappa delle postazioni

- **PN-01** Griglia delle 11 postazioni, ognuna con numero, stato a colori, tempo della sessione, importo maturato e gioco in corso.
- **PN-02** Le richieste di accesso dalle postazioni compaiono come notifica in evidenza, con suono, e si accettano o rifiutano con un tocco.
- **PN-03** Comandi per postazione: apri sessione, accetta o rifiuta richiesta, termina sessione, blocca, invia messaggio, accendi (Wake-on-LAN), spegni, riavvia, manutenzione.
- **PN-04** Comandi di gruppo: accendi tutte, spegni tutte le libere, manutenzione su tutte le postazioni libere.
- **PN-05** Avvisi: ogni ora di sessione, chiamata dello staff, postazione offline, pulizia fallita, aggiornamento fallito.

### Pannello: cassa e storico

- **PN-06** Alla chiusura di una sessione il pannello mostra il conto (postazione, inizio, fine, durata, tariffa, importo) e il gestore lo segna come pagato.
- **PN-07** Resoconto del giorno: sessioni, ore per postazione, incasso totale e sessioni non ancora pagate.
- **PN-08** Storico consultabile per data ed esportabile in CSV.
- **PN-09** Correzioni manuali di una sessione (orario, importo) con motivo obbligatorio, tracciate nel registro.

### Pannello: configurazione

- **PN-10** Catalogo: aggiungere, modificare e ordinare le voci; assegnarle alle postazioni; caricare copertine e loghi. Finestra "Aggiungi gioco" con: nome, tipo (gioco/launcher/app), launcher, comando di avvio, eseguibile del gioco (per riconoscerlo e far partire il tempo), descrizione breve, copertina, logo, postazioni.
- **PN-11** Giochi scaricati dai clienti: l'agente li segnala, il pannello li propone in "Da approvare" e il gestore decide se metterli nel catalogo.
- **PN-12** Tariffe per postazione e minimo di fatturazione.
- **PN-13** Profilo per postazione (normale o simulatore), con i blocchi relativi.
- **PN-14** Operatori con PIN personale. Ogni azione registra chi l'ha fatta.

### Pannello: interfaccia

- **PN-15** Pensato per il touch del tablet (target ≥ 44 px), si apre anche dal browser del telefono in sala.
- **PN-16** Stesso design system del frontend: palette e font di Underdome.

## Tariffe e conteggio

Si paga a consumo: il tempo parte quando il cliente avvia il primo gioco e si ferma alla chiusura della sessione. Non si paga il tempo passato prima, cioè a scegliere, a entrare negli account o ad aspettare gli aggiornamenti dei launcher. Una volta partito, il tempo continua anche se il cliente torna alla home o passa a Discord.

| Postazioni | Tariffa | 20 min (si paga il minimo) | 1 h 40 min |
| --- | --- | --- | --- |
| 1–10 (normali) | 3,00 €/h | 1,50 € | 5,00 € |
| 11 (simulatore Fanatec) | 4,00 €/h | 2,00 € | 6,67 € |

Importo = tariffa oraria × minuti fatturati / 60, arrotondato al centesimo. I minuti fatturati sono quelli effettivi, con un minimo di 30.

- **TR-01** La tariffa è per postazione e si cambia dal pannello. Ogni sessione salva la tariffa in vigore all'apertura, così una modifica non cambia i conti già aperti.
- **TR-02** L'importo lo calcola il server con la formula sopra, con i decimali e un minimo di 30 minuti, che si paga anche quando la sessione si chiude senza che sia stato avviato nessun gioco. Il minimo è un parametro del pannello.
- **TR-03** Il tempo parte al primo avvio di una voce del catalogo di tipo "gioco", sia lanciata dalla shell sia riconosciuta dall'agente tra i processi. Launcher e Discord non lo fanno partire.
- **TR-04** Il tempo si misura dagli eventi registrati (accesso, primo gioco, pause, chiusura), non da un contatore che può perdersi. Se l'agente perde il server, conta in locale e manda gli eventi quando si ricollega.
- **TR-05** Il gestore può mettere in pausa una sessione (es. un problema tecnico) e la pausa non si paga.
- **TR-06** Una postazione che si spegne o si riavvia durante una sessione la riprende alla riaccensione. Il buco viene segnalato al gestore, che decide se farlo pagare.
- **TR-07** Il cliente vede sempre il proprio stato: prima del primo gioco "Il tempo parte con il primo gioco", poi tempo e importo maturato nella barra della home e nell'overlay.

## Wake-on-LAN, manutenzione e aggiornamenti

Le postazioni si accendono dal tablet con Wake-on-LAN, anche tutte insieme, e possono aggiornarsi con l'account di sala prima dell'arrivo dei clienti.

### Wake-on-LAN

- **WL-01** Il server invia il magic packet in broadcast sulla LAN all'indirizzo MAC di ogni postazione. Gli indirizzi MAC li registra l'agente al primo collegamento.
- **WL-02** Accensione dal pannello per singola postazione, per tutte, o programmata a un orario (es. 14:00 per la manutenzione).
- **WL-03** Dopo l'invio il pannello mostra "in accensione" e, se l'agente non si collega entro 3 minuti, segnala il fallimento.
- **WL-04** Prerequisiti su ogni PC, da verificare e documentare una volta: Wake-on-LAN attivo nel BIOS e nella scheda di rete, e "Avvio rapido" di Windows disattivato, perché spesso impedisce il risveglio da spento.
- **WL-05** Spegnimento e riavvio dal pannello passano dall'agente: chiusura ordinata delle applicazioni, pulizia, poi spegnimento.

### Manutenzione

- **MN-01** In manutenzione la postazione non accetta clienti e mostra "Postazione in aggiornamento".
- **MN-02** Ogni postazione ha il suo account di sala per ogni launcher: 10 account di sala sulle postazioni 1–10, l'account personale di Max sulla 11. Gli aggiornamenti girano quindi in parallelo.
- **MN-03** Le credenziali degli account di sala stanno cifrate sul server e arrivano all'agente solo durante la manutenzione.
- **MN-04** Epic (Fortnite, Rocket League) si aggiorna da riga di comando (Legendary). Riot (League of Legends) e Battle.net (Warzone) si aggiornano aprendo il client con l'account di sala e aspettando la fine del download.
- **MN-05** A fine manutenzione: uscita da tutti gli account di sala, pulizia completa, stato Pronta. Il pannello mostra l'esito per postazione e per gioco.
- **MN-06** I giochi stanno su un disco o una partizione separata, esclusa dal ripristino al riavvio, così gli aggiornamenti restano.
- **MN-07** LanCache su una macchina della sala è fortemente consigliato: senza, 10 postazioni che aggiornano Warzone insieme saturano la linea.

#### Controllo giornaliero dal pannello

Max controlla ogni giorno gli aggiornamenti dal pannello e li fa partire solo quando servono.

- **MN-08** Pagina "Aggiornamenti" con lo stato di ogni gioco del catalogo (aggiornato, aggiornamento disponibile, da verificare) e l'orario dell'ultimo controllo.
- **MN-09** "Controlla ora": per Epic (e Steam) il controllo avviene da riga di comando, senza aprire il launcher. Riot e Battle.net non lo permettono, quindi il controllo apre il client in manutenzione su una sola postazione e usa quel risultato per tutte.
- **MN-10** Aggiornamento per singolo gioco o "Aggiorna tutto", con tre opzioni: accendere con Wake-on-LAN le postazioni spente, saltare quelle con una sessione in corso (si aggiornano appena si liberano), spegnere le postazioni alla fine.
- **MN-11** Avanzamento in tempo reale per postazione (percentuale, in coda, accensione, completato, errore) e notifica a fine aggiornamento.

### Download da parte dei clienti

- **DL-01** Durante la sessione i clienti possono scaricare e installare giochi da Steam, Epic e dagli altri launcher, sul disco dei giochi.
- **DL-02** Un gioco nuovo non compare nella home finché il gestore non lo approva (PN-11).
- **DL-03** Da verificare sul PC pilota: alcuni installer (prerequisiti, anticheat al primo avvio) chiedono i permessi di amministratore, che l'utente cliente non ha. Per questi giochi si sceglie caso per caso tra l'installazione in manutenzione e un'eccezione mirata.

## Sicurezza

Il rischio principale è che un cliente rubi gli account di chi viene dopo di lui: con un keylogger, copiando i token salvati, o semplicemente trovando un launcher ancora collegato. Le misure sono a strati, perché nessuna basta da sola.

### Utenti e privilegi

- **SC-01** Il cliente usa un utente Windows standard, mai amministratore. Gli anticheat si installano con il gioco e girano come servizi di sistema, quindi per la maggior parte dei giochi non serve altro. Va verificato gioco per gioco sul PC pilota.
- **SC-02** Installazioni di sistema e configurazione solo in manutenzione o con l'account amministratore del gestore.

### Programmi consentiti

- **SC-03** L'utente cliente può eseguire solo i programmi in elenco: shell, launcher, Discord e le cartelle delle librerie dei giochi. Lo impone Windows (AppLocker o WDAC), non la shell.
- **SC-04** Motivo: i launcher hanno finestre di selezione file e funzioni come "Aggiungi un gioco non Steam", da cui si arriva a qualunque eseguibile. Bloccare solo prompt ed Esplora risorse non basta.
- **SC-05** Rischio residuo noto: dato che DL-01 consente i download, le cartelle delle librerie devono essere eseguibili, e un file messo lì potrebbe girare. Si attenua bloccando l'esecuzione dalle cartelle dell'utente e verificando la firma dove possibile.

### Pulizia degli account

- **SC-06** Nessun token, sessione o credenziale di un cliente sopravvive alla chiusura della sessione: Steam, Epic, Riot, Battle.net, Discord.
- **SC-07** Il profilo Windows del cliente viene scartato e ricreato a ogni sessione. In più si fa una pulizia mirata dei launcher che salvano le sessioni fuori dal profilo (Steam, per esempio, nella propria cartella di installazione).
- **SC-08** Il ripristino al riavvio (Deep Freeze o Reboot Restore Rx) sul disco di sistema è la rete di sicurezza finale, con il disco dei giochi escluso.
- **SC-09** Per ogni launcher e per Discord c'è un test scritto: entro, chiudo la sessione, verifico di essere uscito. Si ripete dopo ogni aggiornamento importante del launcher.
- **SC-10** Se la pulizia fallisce, la postazione non torna Pronta e il pannello lo segnala.

### Rete

- **SC-11** Niente navigazione libera: whitelist DNS sul router per launcher, giochi, Discord e server di gestione. È obbligatoria perché Steam, Epic e Discord contengono browser integrati.
- **SC-12** Niente browser installato sulle postazioni: i link aperti dai launcher o da Discord non fanno nulla.
- **SC-13** Server e agenti si autenticano a vicenda (un token per postazione) e il traffico è cifrato, anche in LAN. Altrimenti chiunque in rete potrebbe sbloccare una postazione.
- **SC-14** Il pannello richiede il PIN dell'operatore e scade dopo un periodo di inattività.

Oggi in sala c'è solo il modem Optima, che non permette la whitelist. Serve un router dedicato tra il modem e lo switch delle postazioni (da risolvere più avanti: non blocca lo sviluppo).

- **RT-01** Router dietro al modem con firmware che permetta di forzare il DNS e bloccare il DNS cifrato (OpenWrt, per esempio un GL.iNet, oppure un MikroTik).
- **RT-02** Filtro DNS in modalità "consenti solo" (es. AdGuard Home) sul router o sulla macchina di LanCache.
- **RT-03** Il modem Optima va in modalità bridge, oppure in DMZ verso il router, per evitare il doppio NAT.
- **RT-04** Tablet e postazioni stanno nella stessa rete, perché il Wake-on-LAN viaggia in broadcast. Il tablet e il telefono del gestore sono esclusi dal filtro per indirizzo.

### Rischi fisici

- **SC-15** Un keylogger USB tra tastiera e PC non lo ferma nessun software. Serve un controllo visivo periodico dei collegamenti.

## Requisiti non funzionali

| ID | Area | Requisito |
| --- | --- | --- |
| NF-01 | Compatibilità | Ogni release va provata su Fortnite (EAC), League of Legends (Vanguard), Warzone (Ricochet) e Rocket League prima di arrivare a tutte le postazioni. |
| NF-02 | Reattività | Un comando dal pannello arriva alla postazione in meno di 2 secondi in LAN. |
| NF-03 | Prestazioni | Con un gioco in corso, shell e agente usano meno dell'1% di CPU e meno di 300 MB di RAM. |
| NF-04 | Robustezza | Un crash della shell, dell'agente o del server non fa perdere nessuna sessione né nessun minuto già contato. |
| NF-05 | Disponibilità | Il tablet non va in sospensione. I riavvii per gli aggiornamenti di Windows sono pianificati fuori dall'orario di apertura. |
| NF-06 | Tracciabilità | Registro di ogni comando e cambio di stato, con orario e operatore, conservato almeno 12 mesi. |
| NF-07 | Aggiornamenti | Agente e shell si aggiornano dal server, senza passare a mano dalle 11 postazioni, con ritorno alla versione precedente se qualcosa va storto. |
| NF-08 | Installazione | Un installer unico per postazione, che applica anche criteri, utenti e blocchi in modo ripetibile. |
| NF-09 | Configurabilità | Numero di postazioni, tariffe, catalogo e profili si cambiano senza ricompilare. |
| NF-10 | Lingua | Interfacce in italiano, con i testi in file separati per un'eventuale traduzione. |

## Architettura e stack

C# per agente e server, React per frontend e pannello: due soli linguaggi, modelli dei dati condivisi tra server e agente, interfaccia che riusa le competenze web del sito Underdome. Il server non apre connessioni verso le postazioni: è l'agente a collegarsi, e il server invia solo il pacchetto Wake-on-LAN.

```mermaid
flowchart TB
    subgraph Tablet["Tablet Windows della sala (Surface Pro 5)"]
        Panel["Pannello web<br/>React + TypeScript"] --> Server["Server<br/>ASP.NET Core, servizio Windows<br/>API, SignalR, Wake-on-LAN"]
        Server --> DB[("SQLite<br/>sessioni, eventi<br/>backup giornaliero")]
    end
    subgraph PC["Postazione (x 11)"]
        Agent["Agente<br/>servizio C#, SYSTEM<br/>comandi, conteggio, pulizia"] --> Shell["Shell e frontend<br/>WebView2 + React<br/>utente standard"]
        Shell --> Launchers["Launcher e giochi<br/>Steam, Epic, Riot, Battle.net, Discord"]
    end
    Agent <-- "WebSocket/SignalR cifrato, aperto dall'agente" --> Server
    Server -. "Wake-on-LAN (UDP broadcast)" .-> Agent
    Launchers --> Router["Router con whitelist DNS"]
    Router --> LanCache["LanCache"]
    Router --> Internet((Internet))
```

| Componente | Tecnologia | Perché |
| --- | --- | --- |
| Agente | C# .NET 10, servizio di Windows | Accesso nativo a servizi, sessioni e processi; un solo eseguibile |
| Shell | C# con WebView2 a schermo intero | Ospita il frontend web e comunica con l'agente tramite named pipe locale |
| Frontend | React + TypeScript (Vite) | Animazioni e stile come il sito; la Gamepad API funziona in WebView2 |
| Server | ASP.NET Core con SignalR | Gira come servizio sul tablet, stessi modelli dell'agente |
| Database | SQLite | Un file, nessuna installazione, facile da salvare |
| Pannello | React + TypeScript, servito dal server | Stesso design system del frontend |

Si usa .NET 10 (LTS): .NET 8 è uscito dal supporto a novembre 2026.

## Competenze necessarie

| Competenza | Dove serve | Livello | Fase |
| --- | --- | --- | --- |
| C# e .NET 10 | Agente, server, contratti condivisi | Avanzato | MVP |
| Servizi di Windows e sessioni utente (WTS, avvio di processi nella sessione del cliente) | Agente | Avanzato | MVP |
| Interop Win32 (P/Invoke: finestra in primo piano, processi, spegnimento) | Agente | Intermedio | MVP |
| ASP.NET Core, SignalR, API REST | Server | Intermedio | MVP |
| SQLite e modellazione dati (sessioni, eventi, tariffe) | Server | Intermedio | MVP |
| React e TypeScript | Frontend e pannello | Intermedio | MVP |
| UI "10-foot" e Gamepad API (focus, navigazione spaziale) | Frontend | Intermedio | MVP |
| WebView2 | Shell | Base | MVP |
| Design system e CSS (dal sito Underdome) | Frontend e pannello | Intermedio | MVP |
| Amministrazione Windows: criteri di gruppo, registro, shell personalizzata, profili utente | Lockdown | Avanzato | MVP |
| AppLocker o WDAC | Sicurezza | Intermedio | MVP |
| Reti: Wake-on-LAN (UDP broadcast), DNS, TLS in LAN | Server, infrastruttura | Intermedio | MVP |
| Sicurezza applicativa: threat modeling, credenziali cifrate (DPAPI), autenticazione dei dispositivi | Tutto | Avanzato | MVP |
| Riga di comando dei launcher (Legendary, steamcmd) | Manutenzione | Base | Fase 2 |
| LanCache e router con whitelist DNS | Infrastruttura | Base | Fase 2 |
| Installer (WiX o MSIX) e auto-aggiornamento | Distribuzione | Intermedio | Fase 2 |
| Test con giochi reali e anticheat su PC pilota | Collaudo | Pratico | Tutte |

## Priorità e piano di rilascio

Si parte da una sola postazione pilota mentre Pancafè continua a gestire le altre. Prima ciò che fa incassare (sessioni e conto), poi ciò che fa risparmiare tempo (manutenzione). Dettaglio operativo in `docs/02-piano-di-lavoro.md`.

1. **Fase 0 – Verifiche sul PC pilota.** Utente standard con Fortnite, LoL, Warzone e Rocket League; pulizia di ogni launcher e di Discord; Wake-on-LAN da spento; Secure Boot e TPM attivi. Esito: l'elenco dei giochi che funzionano senza amministratore.
2. **Fase 1 – MVP.** Server e pannello (mappa, richieste di accesso, sessioni, conto, resoconto del giorno, Wake-on-LAN), agente (servizio, shell, comandi, conteggio), frontend (blocco, home, avvio, fine sessione), lockdown e pulizia. Si prova su 1 postazione, poi su 3.
3. **Fase 2 – Gestione completa.** Overlay del controller, aggiornamenti dal pannello e manutenzione, approvazione dei giochi scaricati, installer e auto-aggiornamento, LanCache e whitelist DNS. Si estende a tutte le 11 postazioni e si spegne Pancafè.
4. **Fase 3 – Extra.** Tariffe a fasce orarie, statistiche (incassi, ore di punta, giochi più usati) e vista remota dello schermo delle postazioni, poi l'accesso da fuori sala.

## Punti aperti

- [ ] Modello del router da comprare e verifica della modalità bridge o DMZ sul modem Optima.
- [ ] Switch attuale delle postazioni: modello e porte libere.
- [ ] Macchina per LanCache: un PC spare della sala o un mini-PC da comprare.
- [ ] Licenza del ripristino al riavvio (Deep Freeze o Reboot Restore Rx) e partizione separata per i giochi su ogni PC.
- [ ] Nome esatto del font monospazio dal CSS del sito, e file del logo in alta risoluzione.

## Modifiche

- 2026-12-09: diagramma del ciclo di vita allineato alle decisioni D-19 (pulizia alla chiusura del conto, anche se da pagare) e D-21 (manutenzione all'accensione solo se richiesta). Macchina a stati completa in `04-progettazione-tecnica.md` §3.
