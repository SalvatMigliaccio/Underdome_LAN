# Guida: frontend della postazione sul PC pilota (M5)

Collaudo delle schermate e dell'input della postazione (`web/client-ui`) **sul solo PC pilota** (D-15). Ogni implementatore dei piani di M5 scrive qui la sezione della sua parte (Q96). Installazione e aggiornamento del pacchetto della postazione: guida `pilot-m4-agent-shell.md`.

Annota per ogni passo l'esito (OK / KO, con una riga di descrizione) nel registro `docs/06-collaudo-pilota.md`.

## Piano 059 – Controller, tastiera, mouse, suoni e pausa

Requisiti: FE-04, FE-05, FE-06, FE-07, NF-03, AG-11. Il piano 059 non ha una schermata propria: questi passi si fanno sulle schermate Blocco (piano 061) e Home (piano 062); le direzioni tra le card seguono la regola del piano 068.

### Prerequisiti

- [ ] Pacchetto della postazione aggiornato con una build che contiene i piani 059 e almeno uno tra 061 e 062.
- [ ] Controller a disposizione: Xbox (cavo USB e Bluetooth), DualSense e DualShock 4 (cavo USB).
- [ ] Per il passo 2: postazione 11 (o un PC con il volante Fanatec collegato) e nel pannello, profilo della postazione, la voce `fanatec` tra i dispositivi esclusi (piani 057 e 058).

### 1. Controller standard (FE-05, FE-07)

Per ogni controller (Xbox USB, Xbox Bluetooth, DualSense USB, DualShock 4 USB), uno alla volta:

- [ ] Croce e stick sinistro muovono il focus nella direzione attesa; l'elemento a fuoco è sempre evidenziato e ce n'è uno solo.
- [ ] Tenendo premuta una direzione il focus si sposta una volta, poi dopo circa mezzo secondo continua a scorrere con regolarità.
- [ ] A (Croce su PlayStation) conferma; tenerlo premuto conferma **una sola** volta.
- [ ] B (Cerchio) torna indietro.
- [ ] LB/RB (L1/R1) passano alla sezione precedente/successiva.
- [ ] Ai bordi il focus si ferma: non salta dal lato opposto.

Se un controller non fa nulla, annota modello e collegamento (USB o Bluetooth): probabilmente WebView2 non gli dà la mappatura `standard` (rischio del piano 059, par. 8) e serve una nuova decisione.

### 2. Volante escluso (FE-07, Q102)

- [ ] Con il volante Fanatec collegato e la voce `fanatec` nel profilo, girare il volante e premere i suoi pulsanti e le palette: il focus **non** si muove e nulla viene confermato.
- [ ] Un controller Xbox collegato insieme al volante continua a navigare normalmente.

### 3. Tastiera e mouse in parallelo (FE-06)

- [ ] Frecce spostano il focus, Invio conferma, Esc torna indietro, PagSu/PagGiù cambiano sezione.
- [ ] Passando col mouse su un elemento, il focus va lì; il clic lo conferma.
- [ ] Alternando controller, tastiera e mouse non restano due elementi evidenziati insieme.

### 4. Pausa con il gioco in primo piano (FE-04, NF-03)

- [ ] Avviare un gioco qualsiasi dal catalogo. Con il gioco in primo piano premere più volte A, B e la croce del controller, poi tornare alla shell (chiudendo il gioco o con Alt+Tab se permesso): **nessuna** azione involontaria nella shell (nessun avvio, nessun ritorno indietro, focus dove era).
- [ ] Tenendo premuto A mentre la shell torna in primo piano, non succede nulla finché non lo si rilascia; la pressione successiva conferma normalmente.
- [ ] Con il gioco in primo piano, Gestione attività: il processo di WebView2 della shell non usa CPU in modo apprezzabile (circa 0 %).

### 5. Suoni di navigazione (FE-05, Q103)

- [ ] Riavviare la postazione (o la shell) e, **senza toccare mouse o tastiera**, usare solo il controller: spostando il focus si sente un breve "tic", confermando due toni, tornando indietro un tono basso; volume basso.
- [ ] Se con il solo controller i suoni restano muti, ma partono dopo un clic o un tasto, annotalo: è la politica di autoplay di WebView2 e si applica il piano 065.
- [ ] Con il gioco in primo piano la shell non emette suoni.

## Piano 060 – Struttura, schermate di stato, messaggio del gestore

Requisiti: FE-01, FE-02, FE-03, FE-04, FE-07, AG-03, TR-07, SC-12. Con il pacchetto completo di M5 (piani 059–064, 067, 068) Blocco, Home, Avvio, Fine sessione e Manutenzione hanno la loro schermata; se compare una schermata di stato con il solo nome dello stato (per esempio "Pronta"), il pacchetto non è aggiornato: annotarlo.

### Prerequisiti

- [ ] Pacchetto della postazione con il piano 060, agente con il piano 058.
- [ ] Pannello del gestore raggiungibile dal tablet, per inviare un messaggio alla postazione.

### 1. Scala dello schermo (FE-03)

- [ ] Monitor a 1920×1080: la schermata occupa tutto lo schermo, nessun taglio ai bordi, nessuna barra di scorrimento.
- [ ] Se disponibile, monitor a 2560×1440 (o risoluzione di Windows cambiata a 2560×1440): stessa composizione più grande, testo nitido (non sfocato) e leggibile da un metro. Se il testo è sfocato, annotalo: il piano prevede di valutare l'alternativa `zoom` (rischio del par. 8).
- [ ] Con un monitor di proporzioni diverse (per esempio 1920×1200) la schermata resta centrata, con bande verdi a scanlines sopra e sotto.

### 2. Collegamento con l'agente (FE-02, FE-09)

- [ ] Avvio della shell con l'agente attivo: dopo qualche istante compare la schermata dello stato (per esempio "Pronta" con "POSTAZIONE NN"), non "Collegamento in corso".
- [ ] Caduta e ritorno dell'agente con la shell aperta: passi della sezione "Piano 066 – Avviso della shell quando l'agente cade o torna" (con il piano 067 "Collegamento in corso" compare da solo, senza azioni del cliente).
- [ ] Se una fotografia fallisce (agente non ancora pronto), "COLLEGAMENTO IN CORSO" resta e si ritenta ogni 3 s: appena l'agente risponde torna la schermata giusta, senza toccare nulla.

### 3. Messaggio del gestore (AG-03)

- [ ] Dal pannello, "Invia messaggio" alla postazione: appare la finestra "MESSAGGIO DALLO STAFF" con il testo; il pulsante OK è evidenziato.
- [ ] A sul controller (oppure Invio, oppure clic su OK) chiude il messaggio. Un secondo messaggio si chiude con B (o Esc).
- [ ] Dopo la chiusura lo stesso messaggio non riappare (per esempio dopo un cambio del catalogo dal pannello).
- [ ] Messaggio inviato mentre un gioco è in primo piano: non compare sopra il gioco; si vede tornando alla shell.

### 4. Stato "Bloccata" e avvio

- [ ] Postazione bloccata dal pannello: "POSTAZIONE NON DISPONIBILE" / "Rivolgiti al banco."
- [ ] Riavvio del PC: durante l'avvio dell'agente, se la shell è già aperta, "POSTAZIONE IN AVVIO" o "COLLEGAMENTO IN CORSO", poi la schermata dello stato.

## Piano 061 – Schermata Blocco e richiesta di accesso

Requisiti: CV-03, D-08, TR-07, TR-01, PN-12, FE-05, FE-06, AG-02. Postazione in stato "Pronta", tablet con il pannello aperto (volume acceso).

### 1. Aspetto

- [ ] Logo, "POSTAZIONE NN" con il numero della postazione, pulsante "❯ RICHIEDI ACCESSO ❮" evidenziato con il bagliore pulsante.
- [ ] Riga in basso: tariffa della postazione (uguale a quella del pannello), "Minimo NN minuti" (uguale al minimo impostato), "Il tempo parte con il primo gioco". Cambiando tariffa o minimo dal pannello, la riga si aggiorna da sola entro pochi secondi.
- [ ] Barra nera in fondo: "Premi A sul controller oppure clicca per chiedere l'accesso".

### 2. Richiesta col controller (D-08, PN-02, NF-02)

- [ ] Premere A una volta: il tablet suona e mostra la richiesta; sulla postazione compare "RICHIESTA INVIATA" con il cursore lampeggiante.
- [ ] Premere A più volte di fila: sul pannello arriva **una sola** richiesta.
- [ ] Accettare dal pannello: la postazione lascia il Blocco entro circa 2 s (misura indicativa).
- [ ] Ripetere con il mouse (clic sul pulsante) e con la tastiera (Invio).

### 3. Rifiuto, scadenza, annullamento (CV-03)

- [ ] Rifiutare dal pannello: "RICHIESTA RIFIUTATA" / "Rivolgiti al banco" con il pulsante "Richiedi di nuovo" evidenziato; dopo circa 10 s torna "RICHIEDI ACCESSO". Premendo A su "Richiedi di nuovo" parte subito una nuova richiesta.
- [ ] Non rispondere dal pannello per tutto il tempo di scadenza: "RICHIESTA SCADUTA" con il testo "Il gestore non ha risposto in tempo…", poi dopo circa 10 s il pulsante iniziale.
- [ ] Con una richiesta in corso premere B (o Esc, o clic su "(B) Annulla richiesta"): il tablet toglie la richiesta e la postazione torna a "RICHIEDI ACCESSO".

### 4. Server non raggiungibile (AG-02)

- [ ] Staccare il cavo di rete della postazione: entro qualche secondo compare la riga arancione "Server non raggiungibile: attendi qualche secondo o rivolgiti al banco"; il pulsante diventa grigio e A non invia nulla.
- [ ] Ricollegare il cavo: la riga sparisce e il pulsante torna attivo.
- [ ] Se l'agente rifiuta una richiesta (per esempio troppe richieste di fila), compare un avviso arancione in italiano, mai un codice tecnico.

## Piano 062 – Home, catalogo, barra tempo/importo e menu sessione

Requisiti: FE-02, FE-12, FE-05, FE-06, FE-09, FE-11, TR-07, TR-05, AG-07, PN-05, FE-04. Sessione aperta dal pannello, catalogo reale con alcune copertine caricate dal pannello (anche da URL, piano 049). Dopo l'avvio di un gioco compare la schermata Avvio (sezione "Piano 063").

### 1. Catalogo e immagini (FE-02, FE-09, FE-11)

- [ ] "❯ ❯ SELEZIONA IL TUO GIOCO" con le card numerate 01, 02… nell'ordine del pannello; sotto "❯ ❯ LAUNCHER E APP" con i riquadri; eventuali righe aggiuntive del pannello come sezioni a parte.
- [ ] Le copertine caricate dal pannello si vedono; un gioco senza copertina mostra il riquadro nero con il nome.
- [ ] Nessuna richiesta verso internet mentre la Home è aperta: dal tablet o dal router (strumenti di rete) oppure, sulla postazione, `Get-NetTCPConnection -OwningProcess (Get-Process msedgewebview2).Id` non mostra indirizzi esterni.
- [ ] Cambiando il catalogo dal pannello (aggiunta o rimozione di un gioco) la Home si aggiorna da sola; l'elemento selezionato resta lo stesso se c'è ancora.

### 2. Navigazione e animazioni (FE-05, FE-12, FE-04)

- [ ] All'ingresso è selezionata la card 01: si alza e si ingrandisce, bordo verde con bagliore pulsante, linea "scanner" che scorre sulla copertina, "ENTRA →" che entra da sinistra; le altre card sono attenuate.
- [ ] LB/RB passano tra GIOCHI e LAUNCHER E APP; la sezione attiva è sottolineata nella barra in alto. Il clic su un titolo della barra porta il focus a quella sezione.
- [ ] Croce e stick tra le card e verso i riquadri: verifiche nella sezione "Piano 068" più sotto (navigazione a righe e colonne).
- [ ] Animazioni fluide sul PC meno potente della sala (a occhio, nessuno scatto).
- [ ] Con un catalogo lungo (più di 8 giochi) la griglia scorre seguendo la selezione.

### 3. Tempo e importo (TR-07, TR-05, Q104)

- [ ] Prima del primo gioco la barra mostra "IL TEMPO PARTE CON IL PRIMO GIOCO" e "MINIMO x,xx €" (il minimo della postazione).
- [ ] Avviare un gioco dalla card (A), giocare qualche minuto, tornare alla shell: "TEMPO" e "IMPORTO" uguali a quelli del pannello (tolleranza 1 s; l'importo compare con l'etichetta "stima" finché è una stima dell'agente).
- [ ] Pausa dal pannello: accanto al tempo compare "IN PAUSA". Cavo di rete staccato: compare "offline".

### 4. Avvio e menu sessione (AG-07, PN-05)

- [ ] A su un launcher o su Discord: avviso "Apertura di …" e l'applicazione si apre; la Home resta.
- [ ] Start sul controller (oppure Esc, oppure clic su "START Menu sessione" in basso): si apre "❯ ❯ MENU SESSIONE" con postazione, tempo e importo uguali alla barra. B chiude il menu.
- [ ] "Chiama lo staff": il tablet riceve l'avviso; sulla postazione "Lo staff è stato avvisato".
- [ ] "Termina sessione": chiede conferma con "Annulla" selezionato; con Annulla non succede nulla, con "Conferma" il pannello mostra il conto della sessione.

## Piano 063 – Schermata di avvio del gioco

Requisiti: TR-03, TR-07, D-07, AG-07, FE-04, FE-05, NF-10. Sessione aperta dal pannello, pannello aperto accanto per confrontare il tempo. Prima di ogni prova il tempo della sessione non deve essere partito (sessione nuova), salvo dove indicato.

### 1. Avvio con i launcher (TR-03, TR-07, D-07)

- [ ] Fortnite (Epic), League of Legends (Riot), Warzone (Battle.net), Rocket League: A sulla card apre la schermata con "NN · LAUNCHER", il nome del gioco in grande, "❯ AVVIO IN CORSO_" e la barra che scorre.
- [ ] I passaggi seguono quello che succede a schermo: "1 · Apertura di …" IN CORSO finché il launcher non compare, poi FATTO; "2 · Controllo aggiornamenti del launcher" IN CORSO finché il gioco non si apre; "3 · Avvio del gioco" IN ATTESA fino all'apertura del gioco.
- [ ] Finché il gioco non si apre si legge "Il tempo non è ancora partito: parte quando il gioco si apre." e il pannello non conta il tempo.
- [ ] All'apertura del gioco: tutti i passaggi FATTO, "❯ GIOCO AVVIATO", "Il tempo è partito."; il pannello inizia a contare. Il gioco va in primo piano e la shell si ferma (CPU di `msedgewebview2` ferma in Gestione attività).
- [ ] Tornando alla shell dopo il gioco (chiusura del gioco o Alt+Tab, se consentito) si vede la Home, non più l'avvio.
- [ ] Secondo gioco nella stessa sessione (tempo già partito): la schermata di avvio non dice "Il tempo non è ancora partito".

### 2. Launcher che chiede l'accesso (TR-03)

- [ ] Con un launcher senza account collegato, lasciare la richiesta di accesso aperta oltre il tempo massimo: compare il riquadro arancione "Il gioco non si è ancora aperto." con l'invito a completare l'accesso; la schermata resta.
- [ ] Completare l'accesso e aprire il gioco: i passaggi diventano tutti FATTO e il tempo parte solo ora (confronto col pannello).

### 3. Errore e "Torna alla home" (AG-07, NF-10, Q101)

- [ ] Gioco non installato o percorso sbagliato (catalogo di prova): "❯ AVVIO NON RIUSCITO" con il testo in italiano, mai un codice; "Riprova" selezionato. A riprova l'avvio; B torna alla Home.
- [ ] Durante un avvio normale premere B (o Esc, o clic su "B Torna alla home"): si torna alla Home, il launcher resta aperto e, se il gioco si apre, il tempo parte comunque (pannello).

## Piano 064 – Fine sessione e Manutenzione

Requisiti: TR-07, TR-02, PN-06, D-19, SC-06, MN-01, FE-04, FE-05. Le due schermate non hanno un mockup nel canvas: sono derivate dal design system (Q97). Servono il server e l'agente con il tick finale del piano 058.

### 1. Conto a fine sessione (TR-07, TR-02, PN-06)

- [ ] Sessione con un gioco di circa 20 minuti, terminata dal menu sessione ("Termina sessione" → "Conferma"): compare "❯ ❯ SESSIONE TERMINATA" con "TEMPO TOTALE" e "IMPORTO" uguali al conto aperto sul pannello, la riga "Tariffa x,xx €/h · minimo NN minuti" e il riquadro "PAGA AL BANCO".
- [ ] Con il server raggiungibile non compare "Importo indicativo". Ripetere con il cavo di rete staccato prima di terminare: l'importo resta fermo con "Importo indicativo: il conto definitivo è al banco.".
- [ ] Controller, tastiera e mouse non fanno nulla (nessun suono, nessun cambio).

### 2. Pulizia (D-19, SC-06, CV-02)

- [ ] Chiudere il conto dal pannello ("Pagato" o "Da pagare dopo"): "❯ ❯ PULIZIA IN CORSO" con la barra che scorre e il testo sugli account scollegati, senza importi; poi la schermata di blocco.

### 3. Manutenzione (MN-01)

- [ ] "Manutenzione" dal pannello su una postazione Pronta: "POSTAZIONE IN AGGIORNAMENTO" in arancione, barra a strisce che scorre senza percentuale, nessun pulsante; controller, tastiera e mouse non fanno nulla.
- [ ] Uscita dalla manutenzione dal pannello: pulizia, poi blocco.
- [ ] Con "Riduci animazioni" di Windows attivo (Impostazioni → Accessibilità → Effetti visivi) le strisce sono ferme.

## Piano 066 – Avviso della shell quando l'agente cade o torna

Requisiti: NF-04, AG-08, FE-04, NF-03. La shell manda al frontend `agentLinkChanged` quando la pipe verso l'agente cade e quando si ricollega; la schermata "Collegamento in corso" che ne segue è del piano 067. Con il solo 066 installato (senza 067) il frontend ignora il messaggio e il comportamento visibile resta quello del piano 060: in quel caso si controllano solo i punti marcati "log".

### Prerequisiti

- [ ] Pacchetto della postazione con i piani 066 e 067 (shell e frontend dello stesso pacchetto), agente con il piano 058.
- [ ] PowerShell amministratore sulla postazione; nome del servizio come da installazione (predefinito `Underdome.Agent`, chiave `Agent:ServiceName`).

### 1. Agente fermato senza azioni del cliente (NF-04)

- [ ] Shell aperta sulla schermata Blocco o Home, nessuno tocca controller, tastiera o mouse. `Stop-Service Underdome.Agent`: entro circa 1 s compare "COLLEGAMENTO IN CORSO", senza toccare nulla.
- [ ] (log) Nel log della shell compare `AgentDisconnected` (evento 2102) una sola volta; con l'agente fermo non compaiono altri avvisi a ogni tentativo di collegamento.

### 2. Agente riavviato (AG-08, Q93)

- [ ] `Start-Service Underdome.Agent`: entro pochi secondi l'agente adotta la shell già aperta, la shell si ricollega (log: `AgentConnected`) e la postazione torna sulla schermata giusta per lo stato, senza toccare nulla.
- [ ] (log) Nel log della shell, dopo `AgentConnected` (evento 2101), nessun errore; la fotografia la chiede il frontend, non più la shell (Q107): non c'è un controllo visibile, basta che la schermata torni giusta.

### 3. Gioco in primo piano (FE-04, NF-03)

- [ ] Avviare un gioco e lasciarlo in primo piano. Fermare e riavviare l'agente mentre il gioco resta aperto. In Gestione attività la CPU dei processi `msedgewebview2` resta ferma: l'avviso non risveglia il browser.
- [ ] Tornare alla shell (chiusura del gioco, o Alt+Tab se consentito; Select+Start arriva solo con l'overlay di M8): si vede subito la schermata giusta per lo stato, non "Collegamento in corso".

### 4. Shell chiusa con l'agente fermo (AG-08, 054)

- [ ] `Stop-Service Underdome.Agent`, poi chiudere la shell da Gestione attività (come amministratore).
- [ ] `Start-Service Underdome.Agent`: l'agente avvia una shell nuova, che mostra prima "COLLEGAMENTO IN CORSO" e poi, appena collegata, la schermata giusta.

### 5. Ricaricamento della pagina

- [ ] Se capita un ricaricamento del render (log: `RenderProcessReload`), dopo il caricamento la schermata mostra lo stato giusto del collegamento (con l'agente attivo, non resta su "Collegamento in corso").

### 6. Numero della postazione e cadute brevi (piano 067, Q108)

- [ ] Durante "COLLEGAMENTO IN CORSO" dopo `Stop-Service Underdome.Agent` si legge "POSTAZIONE NN" con il numero della postazione.
- [ ] Riavviare il PC con il servizio dell'agente disattivato (o fermato prima che la shell si colleghi): "COLLEGAMENTO IN CORSO" senza numero.
- [ ] `Restart-Service Underdome.Agent` (caduta breve): se l'agente torna entro circa 1 s la schermata non cambia; in quel secondo controller, tastiera e mouse non fanno nulla. Se ci mette di più compare "COLLEGAMENTO IN CORSO" e poi la schermata giusta.

## Piano 068 – Navigazione a righe e colonne

Requisiti: FE-05, FE-12. Sostituisce la regola di navigazione spaziale del piano 059: sinistra e destra restano nella riga, su e giù vanno alla riga più vicina e, dentro quella riga, alla colonna più vicina. Se il movimento successivo è l'inverso del precedente (giù e poi su, o viceversa) si torna all'elemento di partenza (Q110). Sessione aperta dal pannello con un catalogo di 6 giochi e 5 app (launcher e Discord compresi).

### 1. Bordi delle righe (FE-05)

- [ ] Con croce e stick, "sinistra" dalla card 01 e dalla card 05: il focus non si muove e non suona.
- [ ] "Destra" dalla card 04, dalla card 06 e dall'ultima app: il focus non si muove e non suona.

### 2. Su e giù tra righe incomplete (FE-05, FE-12)

- [ ] "Giù" dalla card 03 e dalla card 04: il focus va alla 06.
- [ ] "Su" dalle ultime due app: il focus va alla 06.
- [ ] Memoria del movimento inverso (Q110): "giù" dalla 03 (va alla 06) e poi "su": torna alla 03. "Giù" dalla 03, poi "destra" (non si muove), poi "su": va alla 02.

### 3. Catalogo lungo e ripetizione (FE-05, FE-12)

- [ ] Catalogo con più di 8 giochi (la griglia scorre): su e giù passano riga per riga e la riga a fuoco resta visibile.
- [ ] Tenendo premuta la croce (ripetizione ogni 120 ms, durante l'animazione della card): nessun salto di riga inatteso.
