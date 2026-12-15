---
name: pilot-pc-checklist
description: Checklist di verifica manuale sul PC pilota (Fase 0 e collaudo di ogni milestone) - prerequisiti hardware, giochi e anticheat con utente standard, pulizia account, Wake-on-LAN, prestazioni. Usala per preparare o aggiornare le istruzioni che l'utente esegue sul PC pilota.
---

# Checklist PC pilota

Il PC pilota è **una sola postazione** su cui si prova tutto prima di estenderlo (D-15). Le prove le esegue l'utente o Max. Claude prepara i passi e registra gli esiti in `docs/06-collaudo-pilota.md` (data, versione, esito, note).

## Fase 0 – prima di qualunque codice sulle postazioni
- [ ] `msinfo32`: Avvio protetto "Attivato", TPM 2.0 presente (Vanguard, Ricochet).
- [ ] Prerequisiti Wake-on-LAN (WL-04): attivo nel BIOS/UEFI, scheda di rete con "Wake on Magic Packet" e "Consenti al dispositivo di riattivare il computer", **Avvio rapido disattivato** (`powercfg /h off` o Opzioni risparmio energia).
- [ ] Indirizzo MAC e IP del PC pilota annotati (`Get-NetAdapter | Select Name, MacAddress`, `Get-NetIPAddress -AddressFamily IPv4`).
- [ ] Collaudo Wake-on-LAN da spento (Start → Arresta, non sospensione): sul tablet (prompt elevato) `Underdome.Server.exe admin wake --mac <MAC>` accende il PC entro ~10 s; se `255.255.255.255` non funziona, ripetere con `--broadcast <broadcast-sottorete>` (WL-01, WL-04).
- [ ] Collaudo Wake-on-LAN dopo mancanza di corrente simulata (stacco e riattacco spina a PC spento): ripetere l'invio dal tablet e annotare esito e impostazioni BIOS (WL-04).
- [ ] Utente Windows **standard** creato a mano. Con quell'utente: Fortnite, Rocket League, League of Legends e Warzone partono e si gioca una partita ciascuno (SC-01, NF-01). Annotare ogni richiesta di amministratore (DL-03).
- [ ] Per ogni launcher e per Discord: accesso con un account di prova, logout dell'utente Windows, eliminazione del profilo; al nuovo accesso **nessun account resta collegato**. Annotare i file che sopravvivono fuori dal profilo (SC-06, SC-07, SC-09).
- [ ] Un client installa un gioco gratuito di prova da Steam con utente standard: riesce? (DL-01, DL-03)
- [ ] Partizione o disco separato per i giochi disponibile (MN-06).

## M4 – installazione di agente e shell (piano 046, guida `docs/guides/pilot-m4-agent-shell.md`)
- [ ] Prerequisiti: .NET 10 Desktop Runtime x64, WebView2 Runtime Evergreen, PowerShell 7, utente cliente standard, `root.cer` e impronta dal tablet.
- [ ] `Install-UnderdomeStation.ps1 -WhatIf`, poi reale; `enroll` da prompt elevato con il codice digitato (mai `--code`); `Start-Service Underdome.Agent`.
- [ ] Servizio `Auto`, `LocalSystem`, percorso tra virgolette (`Get-CimInstance Win32_Service`); `Running` dopo un riavvio senza accesso e postazione `Online` nel pannello (AG-01).
- [ ] `Stop-Process -Name Underdome.Agent -Force`: il servizio riparte entro pochi secondi (AG-01).
- [ ] `icacls "%ProgramFiles%\Underdome"`: solo SYSTEM e Administrators (F), Users (RX); il cliente non riesce a creare file nella cartella (SC-01).
- [ ] Disinstallazione e reinstallazione senza `-RemoveData`: la postazione torna `Online` senza nuovo `enroll` (NF-08).
- [ ] DA VERIFICARE: `Get-LocalGroupMember` in PowerShell 7 con membri orfani o Entra nel gruppo Administrators (lo script si ferma se non riesce a leggerlo).
- [ ] DA VERIFICARE: con `failureflag` un'uscita con codice ≠ 0 (es. configurazione non valida) fa ripartire il servizio ogni 5 s; annotare il comportamento.
- [ ] DA VERIFICARE (PC di sviluppo): `publish-station.ps1` con `-r win-x64` e i `packages.lock.json`; `dev.ps1 -Only Station` apre l'agente, che si registra via stdin e avvia la shell.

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
- [ ] Wake-on-LAN con agente (M4): accensione da `WakeAsync` → `Online` entro 3 minuti (`WakeSucceeded`); con agente non avviato → `Offline` e avviso `WakeFailed` dopo 3 minuti (WL-01, WL-03).

Esito "passato" solo con tutte le voci verdi. Altrimenti si apre un problema con l'ID del requisito e non si estende a 3 postazioni.
