---
name: pilot-pc-checklist
description: Checklist di verifica manuale sul PC pilota (Fase 0 e collaudo di ogni milestone) - prerequisiti hardware, giochi e anticheat con utente standard, pulizia account, Wake-on-LAN, prestazioni. Usala per preparare o aggiornare le istruzioni che l'utente esegue sul PC pilota.
---

# Checklist PC pilota

Il PC pilota è **una sola postazione** su cui si prova tutto prima di estenderlo (D-15). Le prove le esegue l'utente o Max. Claude prepara i passi e registra gli esiti in `docs/06-collaudo-pilota.md` (data, versione, esito, note).

## Fase 0 – prima di qualunque codice sulle postazioni
- [ ] `msinfo32`: Avvio protetto "Attivato", TPM 2.0 presente (Vanguard, Ricochet).
- [ ] Wake-on-LAN attivo nel BIOS e nelle proprietà della scheda di rete; "Avvio rapido" di Windows disattivato; accensione da spento riuscita dal tablet (WL-04).
- [ ] Indirizzo MAC e IP annotati.
- [ ] Utente Windows **standard** creato a mano. Con quell'utente: Fortnite, Rocket League, League of Legends e Warzone partono e si gioca una partita ciascuno (SC-01, NF-01). Annotare ogni richiesta di amministratore (DL-03).
- [ ] Per ogni launcher e per Discord: accesso con un account di prova, logout dell'utente Windows, eliminazione del profilo; al nuovo accesso **nessun account resta collegato**. Annotare i file che sopravvivono fuori dal profilo (SC-06, SC-07, SC-09).
- [ ] Un client installa un gioco gratuito di prova da Steam con utente standard: riesce? (DL-01, DL-03)
- [ ] Partizione o disco separato per i giochi disponibile (MN-06).

## Collaudo di ogni milestone che tocca la postazione
- [ ] Installazione con lo script, poi riavvio: compare la schermata di blocco, mai il desktop (AG-06).
- [ ] Richiesta di accesso, accettazione dal pannello, avvio di un gioco: il tempo parte solo al gioco (TR-03).
- [ ] Prova di fuga: Win, Win+R, Ctrl+Shift+Esc, Alt+Tab, Ctrl+Alt+Canc, "Apri file" dei launcher, "Aggiungi gioco non Steam": nessuna porta a desktop, prompt o eseguibili non consentiti (SC-03, SC-04, AG-13).
- [ ] Chiusura della shell da Task Manager (se raggiungibile) o crash simulato: si riavvia entro 3 s (AG-08).
- [ ] Disconnessione del cavo di rete per 2 minuti durante una sessione: il tempo continua e si riconcilia (AG-02, TR-04).
- [ ] Partita completa per ciascun gioco con anticheat, senza kick né errori (NF-01).
- [ ] CPU/RAM di shell e agente durante il gioco: < 1% e < 300 MB (NF-03).
- [ ] Fine sessione: pulizia riuscita, postazione di nuovo Pronta, nessun account rimasto (SC-06, SC-10).
- [ ] Comando dal pannello eseguito in meno di 2 s (NF-02).

Esito "passato" solo con tutte le voci verdi. Altrimenti si apre un problema con l'ID del requisito e non si estende a 3 postazioni.
