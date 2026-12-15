# Impostazioni e testi degli script di installazione della postazione (piano 046, NF-09, NF-10).
# Letto con Import-PowerShellDataFile da Install-UnderdomeStation.ps1 e Uninstall-UnderdomeStation.ps1.
# Nessun segreto, nessun indirizzo del server, nessun codice di registrazione.
@{
    # Sottocartelle del pacchetto (scripts/publish-station.ps1) e della cartella d'installazione.
    Components        = @{
        Agent    = 'Agent'
        Shell    = 'Shell'
        ClientUi = 'ClientUi'
    }

    # File che devono esistere nel pacchetto: senza, l'installazione si ferma prima di toccare il sistema.
    AgentExecutable   = 'Underdome.Agent.exe'
    ShellExecutable   = 'Underdome.Shell.exe'
    ClientUiEntry     = 'index.html'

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

    # Chiave del WebView2 Runtime Evergreen installato per la macchina (Q75).
    WebView2ClientKeys = @(
        'HKLM:\SOFTWARE\WOW6432Node\Microsoft\EdgeUpdate\Clients\{F3017226-FE2A-4295-8BDF-00C3A9A7E4C5}'
        'HKLM:\SOFTWARE\Microsoft\EdgeUpdate\Clients\{F3017226-FE2A-4295-8BDF-00C3A9A7E4C5}'
    )
}
