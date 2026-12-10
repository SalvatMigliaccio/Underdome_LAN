# Installazione del server sul tablet (Surface Pro 5)

Guida manuale della M2 (Q12): lo script di installazione arriva in Fase 2 (NF-08). I passi si eseguono **solo sul tablet, dall'utente** (o da Max con l'utente), mai sul PC di sviluppo (`CLAUDE.md`, "Cose che puoi fare solo con l'utente"). PowerShell 7 **come amministratore**, salvo dove indicato.

Piani che estendono questa guida: 008 (certificato e DPAPI), 014 (Wake-on-LAN), 015 (backup). Requisiti: SV-01, SV-04, SV-05, SC-13, MN-03.

| Valore | Predefinito | Dove si cambia |
| --- | --- | --- |
| Nome del servizio e sorgente dell'Event Log | `UnderdomeServer` | `Service:Name` |
| Indirizzo di ascolto | `https://0.0.0.0:5443` | `Kestrel:Endpoints:Https:Url` |
| Cartella dei dati | `%ProgramData%\Underdome\Server` | `Storage:DataDirectory` |
| Cartella del programma | `C:\Program Files\Underdome\Server\` | solo in questa guida |

Il server **non parte** se trova un endpoint `http://`, nessun endpoint in `Kestrel:Endpoints`, oppure `urls`, `ASPNETCORE_URLS`, `DOTNET_URLS`, `ASPNETCORE_HTTP_PORTS`/`HTTPS_PORTS` valorizzati (SC-13). Non usa User Secrets: i segreti stanno cifrati con DPAPI (MN-03, piano 008).

Codici di uscita: `0` arresto normale, `1` errore non gestito (EventId 1000), `2` porta occupata (EventId 1001), `3` configurazione non valida (EventId 1002, oppure 1003 se il server si è trovato in ascolto su un indirizzo non HTTPS).

## 1. Verifica delle porte di Pancafè (Q07, SV-05, D-25)

Con **Pancafè avviato**, in PowerShell (anche non amministratore):

```powershell
Get-NetTCPConnection -State Listen |
    Sort-Object LocalPort |
    Select-Object LocalAddress, LocalPort, OwningProcess,
        @{ n = 'Process'; e = { (Get-Process -Id $_.OwningProcess).ProcessName } }

Get-NetUDPEndpoint |
    Sort-Object LocalPort |
    Select-Object LocalAddress, LocalPort, OwningProcess,
        @{ n = 'Process'; e = { (Get-Process -Id $_.OwningProcess).ProcessName } }
```

- Se `5443` non compare, resta `5443`.
- Altrimenti si sceglie la prima libera tra `5444` e `5449` e la si imposta in `appsettings.Local.json` (passo 3) e nella regola del firewall (passo 7). Nessuna modifica al codice.
- **Annota l'elenco e la porta scelta** nel piano `docs/plans/007-server-host-https-service.md` (§10 Stato).

## 2. Pubblicazione e copia (Q12)

Sul **PC di sviluppo**, dalla radice del repository:

```powershell
dotnet publish src/Underdome.Server -c Release -r win-x64 --self-contained true -o "$env:USERPROFILE\underdome-publish\server"
```

Pubblicazione self-contained: sul tablet non serve il runtime di .NET 10. Copia il contenuto di quella cartella (fuori dal repository) sul tablet in `C:\Program Files\Underdome\Server\` (cartella scrivibile solo dagli amministratori, quindi anche `appsettings.Local.json` è protetto).

> Nota: con `-r win-x64` il ripristino aggiunge una sezione `net10.0/win-x64` ai `packages.lock.json` di `Underdome.Server`, `Underdome.Contracts` e `Underdome.Domain`. Finché la pubblicazione per RID non è stabilizzata (installer, Fase 2) quelle modifiche non si versionano: annullale dopo la pubblicazione (`git restore src/*/packages.lock.json`).

Aggiornamento successivo: `Stop-Service UnderdomeServer`, sostituisci il contenuto della cartella (conservando `appsettings.Local.json`), `Start-Service UnderdomeServer`.

## 3. `appsettings.Local.json` (facoltativo)

Solo se serve cambiare porta o cartella dei dati: copia `appsettings.Local.json.example` del repository in `C:\Program Files\Underdome\Server\appsettings.Local.json` accanto all'eseguibile e togli il commento alle righe necessarie. **Nessun segreto in questo file.** Ogni endpoint deve essere `https://`.

## 4. Sorgente dell'Event Log (Q13)

```powershell
# PowerShell 7 (New-EventLog esiste solo in Windows PowerShell 5.1)
if (-not [System.Diagnostics.EventLog]::SourceExists('UnderdomeServer')) {
    [System.Diagnostics.EventLog]::CreateEventSource('UnderdomeServer', 'Application')
}
# In alternativa, da Windows PowerShell 5.1:  New-EventLog -LogName Application -Source UnderdomeServer
```

Se hai cambiato `Service:Name`, usa lo stesso nome.

## 5. Servizio di Windows (Q10, SV-01)

```powershell
sc.exe create UnderdomeServer binPath= "\"C:\Program Files\Underdome\Server\Underdome.Server.exe\"" obj= "NT SERVICE\UnderdomeServer" start= auto DisplayName= "Underdome LAN – Server"
sc.exe description UnderdomeServer "Server di gestione della sala Underdome LAN: postazioni, sessioni e conto (solo LAN, HTTPS)."
sc.exe failure UnderdomeServer reset= 86400 actions= restart/5000/restart/30000/restart/60000
sc.exe failureflag UnderdomeServer 1
```

- Account virtuale `NT SERVICE\UnderdomeServer`: privilegi minimi, non `LocalSystem`; niente password da gestire.
- Avvio automatico, non ritardato: gli agenti devono trovarlo subito.
- Ripristino dopo 5 s, 30 s, 60 s, azzerato dopo un giorno; `failureflag 1` fa scattare il ripristino anche quando il processo esce con un codice diverso da 0 (porta occupata, configurazione non valida).
- Da verificare (Q34, piano 015): che l'account virtuale possa scrivere sulla chiavetta del backup.

## 6. Cartella dei dati (piano 007, par. 5.4)

Non va creata a mano: la crea il servizio al primo avvio (passo 8) con un'ACL **senza ereditarietà** e controllo completo solo a `SYSTEM`, `BUILTIN\Administrators` e `NT SERVICE\UnderdomeServer`. Dopo il primo avvio verifica:

```powershell
icacls "$env:ProgramData\Underdome\Server"
```

Atteso: solo le tre identità, con `(OI)(CI)(F)`, nessuna riga `(I)` ereditata, nessun `Users`, `Authenticated Users` o `Everyone`. Se la cartella esisteva già con un'ACL più aperta, il servizio non la modifica ma scrive un `Warning` (EventId 1011) a ogni avvio.

## 7. Firewall (Q08, SV-04)

```powershell
New-NetFirewallRule -DisplayName "Underdome Server (HTTPS)" -Direction Inbound -Protocol TCP -LocalPort 5443 `
    -Profile Private -RemoteAddress LocalSubnet `
    -Program "C:\Program Files\Underdome\Server\Underdome.Server.exe" -Action Allow
```

- Usa la porta scelta al passo 1.
- La rete della sala deve essere di tipo **Privata** (`Get-NetConnectionProfile`); se il tablet è anche su un'altra rete (per esempio Wi-Fi di casa), quella deve restare **Pubblica**, così la regola non la apre.

## 8. Avvio

> I passi 8–10 richiedono il certificato del server (piano 008): senza, il servizio non parte (codice di uscita diverso da 0, voce nell'Event Log).

```powershell
Start-Service UnderdomeServer
Get-Service UnderdomeServer
Get-WinEvent -LogName Application -MaxEvents 20 | Where-Object ProviderName -eq 'UnderdomeServer'
```

## 9. Verifica dalla LAN

Da **un altro PC della sala**:

```powershell
Invoke-WebRequest https://<ip-tablet>:5443/health   # atteso: 200, contenuto "ok"
Invoke-WebRequest http://<ip-tablet>:5443/health    # atteso: nessuna risposta HTTP valida
```

(Fino all'installazione del certificato del piano 008 sul PC di prova, aggiungi `-SkipCertificateCheck` alla prima riga.)

## 10. Riavvio senza accesso (SV-01, SV-05)

1. Riavvia il tablet e **non** accedere.
2. Da un altro PC ripeti il passo 9: `/health` risponde.
3. Accedi e controlla `Get-Service UnderdomeServer` → `Running`.
4. Avvia Pancafè e verifica che funzioni come prima (nessun conflitto di porte).

Annota l'esito di 1, 9 e 10 nel piano 007 (criterio 12).
