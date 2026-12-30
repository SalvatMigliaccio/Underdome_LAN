# Impostazioni e testi degli script di installazione della postazione (piano 046, NF-09, NF-10).
# Letto con Import-PowerShellDataFile da Install-UnderdomeStation.ps1 e Uninstall-UnderdomeStation.ps1.
# Nessun segreto, nessun indirizzo del server, nessun codice di registrazione.
@{
    # Sottocartelle del pacchetto (scripts/publish-station.ps1) e della cartella d'installazione.
    Components        = @{
        Agent    = 'Agent'
        Shell    = 'Shell'
        ClientUi = 'ClientUi'
        # Segnaposto della shell di Winlogon dell'utente cliente (piani 069 e 072, AG-06).
        SessionHost = 'SessionHost'
    }

    # File che devono esistere nel pacchetto: senza, l'installazione si ferma prima di toccare il sistema.
    AgentExecutable   = 'Underdome.Agent.exe'
    ShellExecutable   = 'Underdome.Shell.exe'
    ClientUiEntry     = 'index.html'
    SessionHostExecutable = 'Underdome.SessionHost.exe'

    # File di configurazione locale (mai nel pacchetto, conservato tra un'installazione e l'altra).
    LocalSettingsFile = 'appsettings.Local.json'

    # Marcatore della cartella d'installazione: la disinstallazione rimuove l'intera cartella solo se c'è.
    MarkerFile        = '.underdome-station'

    # Servizio dell'agente (AG-01): testi visibili in services.msc (NF-10).
    Service           = @{
        DisplayName = 'Underdome - agente di postazione'
        Description = 'Collega la postazione al server di sala Underdome, avvia e sorveglia la shell del cliente. Si riavvia da solo dopo un errore.'
        # Azioni di ripristino (sc.exe failure): riavvio dopo 1 s, 1 s, 5 s; azzeramento del conteggio dopo 24 h.
        RecoveryResetSeconds = 86400
        RecoveryActions      = 'restart/1000/restart/1000/restart/5000'
    }

    # Sorgenti del registro eventi (Application) usate da agente e shell.
    EventLogName      = 'Application'
    EventSources      = @('Underdome.Agent', 'Underdome.Shell')

    # Radice dei dati dell'agente (-DataRoot, padre di Agent:DataDirectory; piani 052 e 053, SC-01, SC-07).
    # Stessa ACL di ProtectedDirectories.TraversableAcl nell'agente: protetta, FullControlSids controllo completo
    # ereditato da file e sottocartelle, utente cliente ReadAndExecute solo sulla cartella. Solo SID, mai nomi localizzati.
    DataRoot          = @{
        FullControlSids  = @('S-1-5-18', 'S-1-5-32-544')
        # Proprietari ammessi di una radice (o sottocartella) già esistente: SYSTEM o Administrators.
        TrustedOwnerSids = @('S-1-5-18', 'S-1-5-32-544')
        # Proprietario esplicito impostato dallo script quando crea la radice (piano 055): Administrators. Un amministratore
        # elevato può assegnare il gruppo Administrators come proprietario senza privilegi aggiuntivi (il gruppo è nel suo
        # token con l'attributo di proprietario); SYSTEM richiederebbe SeRestorePrivilege. Senza proprietario esplicito,
        # installando con l'account Administrator integrato il proprietario sarebbe quell'utente e l'agente la rifiuterebbe
        # (untrusted-owner). Le sottocartelle Agent, Cache e media le crea l'agente con proprietario SYSTEM (piano 054).
        CreationOwnerSid = 'S-1-5-32-544'
        # Sottocartella delle immagini dentro Agent:CacheDirectory (nome fisso nell'agente, piano 039).
        MediaFolder      = 'media'
    }

    # Backup del lockdown dentro -DataRoot (piano 080, M-7): con -RemoveData la disinstallazione si ferma, prima di
    # qualunque modifica, se c'è uno di questi file. Solo i backup attivi: gli archivi <nome>-<data>.json non contano.
    # Stessi nomi di BackupFolder/BackupFile (scripts/lockdown/UnderdomeLockdown.psd1) e BackupFile
    # (scripts/lockdown/UnderdomeAppLocker.psd1); la coerenza la controlla Uninstall-UnderdomeStation.Tests.ps1.
    LockdownBackup    = @{
        Folder  = 'Lockdown'
        Files   = @('backup.json', 'applocker-backup.json')
        Message = 'Con -RemoveData la cartella dei dati contiene ancora il backup del lockdown (''{0}''): cancellarla renderebbe impossibile il ripristino. Esegui prima scripts/lockdown/Remove-UnderdomeAppLocker.ps1 e poi scripts/lockdown/Remove-UnderdomeLockdown.ps1 (archiviano il backup), oppure sposta il file a mano se è voluto. Nessuna modifica eseguita.'
    }

    # Chiave del WebView2 Runtime Evergreen installato per la macchina (Q75).
    WebView2ClientKeys = @(
        'HKLM:\SOFTWARE\WOW6432Node\Microsoft\EdgeUpdate\Clients\{F3017226-FE2A-4295-8BDF-00C3A9A7E4C5}'
        'HKLM:\SOFTWARE\Microsoft\EdgeUpdate\Clients\{F3017226-FE2A-4295-8BDF-00C3A9A7E4C5}'
    )
}
