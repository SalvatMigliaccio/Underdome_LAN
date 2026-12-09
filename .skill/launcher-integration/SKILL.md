---
name: launcher-integration
description: Come avviare giochi tramite Steam, Epic, Riot e Battle.net, riconoscere il gioco in esecuzione, pulire le sessioni dei launcher e di Discord, e aggiornare i giochi da riga di comando. Usala per avvio del catalogo, rilevamento giochi, pulizia account e manutenzione.
---

# Integrazione con launcher e giochi

> Importante: comandi, percorsi e file qui sotto sono **punti di partenza da verificare sul PC pilota**. I launcher cambiano spesso. Ogni voce va confermata e la conferma annotata in `docs/05-tracciabilita.md` o nella checklist del pilota. Nel codice vanno sempre in configurazione (catalogo o impostazioni), mai fissi.

## Giochi del catalogo iniziale

| Gioco | Launcher | Anticheat | Note |
| --- | --- | --- | --- |
| Fortnite | Epic Games | EAC / BattlEye | Gratuito, account di sala Epic |
| Rocket League | Epic Games | — | Gratuito |
| League of Legends | Riot Client | Vanguard (driver all'avvio, richiede riavvio dopo l'installazione) | Gratuito |
| Call of Duty: Warzone | Battle.net | Ricochet | Gratuito, Secure Boot/TPM richiesti |

## Avvio (AG-07)
- Ogni voce del catalogo ha un `LaunchCommand`: un URI di protocollo oppure un eseguibile con argomenti. L'agente lo avvia nella sessione del cliente.
- Forme tipiche, da verificare:
  - Steam: `steam://rungameid/<appid>`
  - Epic: `com.epicgames.launcher://apps/<id>?action=launch&silent=true` (il formato dell'id va letto dall'installazione reale)
  - Riot: `RiotClientServices.exe --launch-product=league_of_legends --launch-patchline=live`
  - Battle.net: avvio tramite `Battle.net.exe` con il codice prodotto (da verificare)
- Il comando esatto si inserisce dalla finestra "Aggiungi gioco" del pannello (PN-10), non si deduce nel codice.

## Riconoscimento del gioco in esecuzione (AG-09, TR-03)
- Ogni voce ha `ExecutablePaths` (percorsi o nomi dei processi del gioco, non del launcher).
- L'agente controlla periodicamente l'elenco dei processi della sessione del cliente (leggero: NF-03) e, al primo processo che corrisponde a una voce di tipo `Game`, emette `FirstGameStarted`.
- Mai ispezionare la memoria dei processi né agganciarsi ad essi (AG-11).

## Pulizia delle sessioni (SC-06, SC-07, SC-09)
Strategia a strati: (1) profilo Windows del cliente scartato a ogni sessione, (2) pulizia mirata di ciò che sta fuori dal profilo, (3) ripristino al riavvio come rete finale.

Dove guardare (da verificare uno per uno con il test "entro → chiudo → verifico di essere uscito"):
- **Steam**: file di login nella cartella di installazione di Steam (es. `config\loginusers.vdf`, `config\config.vdf`, file `ssfn*`) più dati in `%LOCALAPPDATA%\Steam`.
- **Epic**: `%LOCALAPPDATA%\EpicGamesLauncher\Saved\` (config e webcache).
- **Riot**: `%LOCALAPPDATA%\Riot Games\Riot Client\Data\`.
- **Battle.net**: `%APPDATA%\Battle.net` e `%LOCALAPPDATA%\Battle.net`.
- **Discord**: `%APPDATA%\discord` (Local Storage contiene il token).
Le cartelle sotto il profilo spariscono con il profilo usa-e-getta. Le cartelle comuni (installazione di Steam, `ProgramData`) vanno pulite dallo script. Prima di cancellare bisogna chiudere i processi del launcher.

## Aggiornamenti (MN-04, MN-08..11)
- **Epic**: Legendary (CLI open source). Flusso tipico: `legendary auth` (una volta, account di sala), `legendary list-installed --check-updates`, `legendary update <app>`. Verificare la compatibilità con le installazioni fatte dal launcher ufficiale (eventuale `legendary import`/`egl-sync`).
- **Steam**: `steamcmd` può controllare e aggiornare (`app_update`), ma usa la propria cartella: verificare se conviene o se basta aprire il client Steam in manutenzione.
- **Riot e Battle.net**: nessuna CLI di aggiornamento. Si apre il client con l'account di sala in manutenzione e si attende la fine del download, controllando i file o l'attività di rete. Per il controllo giornaliero si usa una sola postazione (MN-09).
- Gli account di sala non hanno 2FA che blocchi l'accesso automatico, oppure si usa "resta connesso" durante la manutenzione, seguito dal logout e dalla pulizia (MN-05).
