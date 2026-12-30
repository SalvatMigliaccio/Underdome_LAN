# Dati e testi degli script di lockdown (piano 072; NF-09, NF-10). Letto con Import-PowerShellDataFile da
# UnderdomeLockdown.psm1 (Get-UdlSetting). Nessun segreto, nessuna password, nessuna lettera di unità fissa.
# I valori delle voci di registro sono valori di partenza: DA VERIFICARE SUL PC PILOTA (guida
# docs/guides/pilot-m6-lockdown.md, paragrafo 2; skill pilot-pc-checklist).
@{
    # --- Utente e gruppo del cliente (SC-01, D-04) -----------------------------------------------------------
    ClientUserName         = 'Cliente'
    ClientUserFullName     = 'Cliente Underdome'
    # Descrizioni: al massimo 48 caratteri (limite di Windows per utenti e gruppi locali).
    ClientUserDescription  = 'Cliente sala Underdome (piano 072)'
    ClientGroupName        = 'UnderdomeClients'
    ClientGroupDescription = 'Clienti sala Underdome (piani 072 e 073)'
    # Gruppo dei manutentori (piano 079, I-5; SC-02): l'account del gestore, amministratore locale, riceve in AppLocker le
    # regole "tutto" anche nella sessione non elevata (Administrators, nel token non elevato, è solo deny-only). Creato da
    # Set-UnderdomeAppLocker.ps1 -MaintainerUserName; mai il cliente. Stesso nome di Agent:ClientGroups:Forbidden
    # dell'agente (piano 077).
    MaintainerGroupName    = 'UnderdomeMaintainers'
    MaintainerGroupDescription = 'Manutentori sala Underdome, AppLocker (079)'
    # Lunghezza della password casuale (Q120 = A): generata in una SecureString, mai mostrata.
    PasswordLength         = 32

    # --- Controlli iniziali (piano 072, par. 5.2) --------------------------------------------------------------
    # Servizio dell'agente (il PC di sviluppo non lo ha) e modalità richiesta nella configurazione installata.
    AgentServiceName       = 'Underdome.Agent'
    AgentComponent         = 'Agent'
    AgentSettingsFiles     = @('appsettings.json', 'appsettings.Local.json')
    RequiredSessionMode    = 'Wts'

    # --- Segnaposto della shell di Winlogon (piano 069, AG-06) -------------------------------------------------
    # Relativo a -InstallRoot (predefinita %ProgramFiles%\Underdome).
    SessionHostRelativePath = 'SessionHost\Underdome.SessionHost.exe'

    # --- Hive del profilo predefinito (Q121 = A) -----------------------------------------------------------------
    # Montato con 'reg.exe load HKU\<nome> <cartella Default>\NTUSER.DAT' e smontato in finally. La cartella del profilo
    # predefinito si legge da ProfileList\Default (nessun percorso fisso).
    DefaultHiveMountName   = 'UnderdomeDefault'
    ProfileListPath        = 'SOFTWARE\Microsoft\Windows NT\CurrentVersion\ProfileList'
    DefaultHiveFile        = 'NTUSER.DAT'

    # --- Backup (piano 072, par. 5.3) -------------------------------------------------------------------------------
    # Relativo a ProgramData (letta dal sistema). Cartella protetta: proprietario Administrators, SYSTEM e
    # Administrators controllo completo, nessun'altra voce. Nessun segreto nel file.
    BackupFolder           = 'Underdome\Lockdown'
    BackupFile             = 'backup.json'
    BackupOwnerSid         = 'S-1-5-32-544'
    BackupFullControlSids  = @('S-1-5-18', 'S-1-5-32-544')
    BackupTrustedOwnerSids = @('S-1-5-18', 'S-1-5-32-544')

    # --- Accesso automatico (Q120 = A, AG-05) -------------------------------------------------------------------------
    # DefaultUserName = utente cliente, DefaultDomainName = nome del computer (calcolati dallo script).
    # La password sta solo nel segreto LSA 'DefaultPassword'; il valore in chiaro del registro si elimina.
    Winlogon               = @{
        Path         = 'SOFTWARE\Microsoft\Windows NT\CurrentVersion\Winlogon'
        Req          = @('AG-05', 'SC-01')
        LsaSecretName = 'DefaultPassword'
        Values       = @(
            @{ Name = 'AutoAdminLogon'; Type = 'String'; Value = '1' }
            @{ Name = 'ForceAutoLogon'; Type = 'String'; Value = '1' }
        )
        # Valori da eliminare. Sensitive: il valore precedente non si salva nel backup (potrebbe essere una password).
        RemovedValues = @(
            @{ Name = 'DefaultPassword'; Sensitive = $true }
            @{ Name = 'AutoLogonCount'; Sensitive = $false }
        )
        # Valore scritto da Remove-UnderdomeLockdown.ps1 al posto del backup (piano 072, par. 5.6).
        DisabledAutoAdminLogon = '0'
    }

    # --- Shell dell'utente cliente (AG-06, Q112 = A, Q121 = A) ----------------------------------------------------------
    # Criterio "Interfaccia utente personalizzata" nell'hive del profilo predefinito.
    Shell                  = @{
        Path = 'Software\Microsoft\Windows\CurrentVersion\Policies\System'
        Name = 'Shell'
        Req  = @('AG-06')
    }

    # --- Tasti Windows (Q122 = A, AG-13) ----------------------------------------------------------------------------------
    # Scancode Map: intestazione (8 byte a zero), 3 voci (2 mappature + terminatore), LWin E05B -> 0, RWin E05C -> 0.
    # Mappatura del driver di tastiera di Windows, non un hook (AG-11). Serve un riavvio.
    ScancodeMap            = @{
        Id    = 'Keyboard.ScancodeMap'
        Path  = 'SYSTEM\CurrentControlSet\Control\Keyboard Layout'
        Name  = 'Scancode Map'
        Type  = 'Binary'
        Value = @(0, 0, 0, 0, 0, 0, 0, 0, 3, 0, 0, 0, 0, 0, 0x5B, 0xE0, 0, 0, 0x5C, 0xE0, 0, 0, 0, 0)
        Req   = @('AG-13')
    }

    # --- Chiavi dei criteri nell'hive predefinito: sola lettura per gli utenti (SC-01) --------------------------------------
    # Dopo la scrittura lo script controlla che siano protette, con proprietario SYSTEM o Administrators e senza diritti
    # di scrittura per altri; se no le riallinea. DA VERIFICARE SUL PC PILOTA: ACL nel profilo creato dal predefinito.
    PolicyKeys             = @(
        'Software\Microsoft\Windows\CurrentVersion\Policies'
        'Software\Policies'
    )
    PolicyKeyOwnerSid      = 'S-1-5-32-544'
    PolicyKeyFullControlSids = @('S-1-5-18', 'S-1-5-32-544')
    # Users, RESTRICTED, ALL APPLICATION PACKAGES: solo lettura.
    PolicyKeyReaderSids    = @('S-1-5-32-545', 'S-1-5-12', 'S-1-15-2-1')

    # --- Criteri e registro (piano 072, par. 5.4) ---------------------------------------------------------------------------
    # Scope: Machine (HKLM) o DefaultUser (hive del profilo predefinito). Ensure: Present (predefinito) o Absent.
    RegistryEntries        = @(
        # Ctrl+Alt+Canc (AG-13; "Cambia utente" resta visibile, Q123 = A)
        @{ Id = 'CAD.DisableTaskMgr'; Scope = 'DefaultUser'; Path = 'Software\Microsoft\Windows\CurrentVersion\Policies\System'; Name = 'DisableTaskMgr'; Type = 'DWord'; Value = 1; Req = @('AG-13') }
        @{ Id = 'CAD.DisableLockWorkstation'; Scope = 'DefaultUser'; Path = 'Software\Microsoft\Windows\CurrentVersion\Policies\System'; Name = 'DisableLockWorkstation'; Type = 'DWord'; Value = 1; Req = @('AG-13') }
        @{ Id = 'CAD.DisableChangePassword'; Scope = 'DefaultUser'; Path = 'Software\Microsoft\Windows\CurrentVersion\Policies\System'; Name = 'DisableChangePassword'; Type = 'DWord'; Value = 1; Req = @('AG-13') }
        @{ Id = 'CAD.NoLogoff'; Scope = 'DefaultUser'; Path = 'Software\Microsoft\Windows\CurrentVersion\Policies\Explorer'; Name = 'NoLogoff'; Type = 'DWord'; Value = 1; Req = @('AG-13') }
        @{ Id = 'CAD.NoClose'; Scope = 'DefaultUser'; Path = 'Software\Microsoft\Windows\CurrentVersion\Policies\Explorer'; Name = 'NoClose'; Type = 'DWord'; Value = 1; Req = @('AG-13') }
        @{ Id = 'CAD.HideFastUserSwitching'; Scope = 'Machine'; Path = 'SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\System'; Name = 'HideFastUserSwitching'; Type = 'DWord'; Value = 0; Req = @('AG-13') }

        # Strumenti (AG-13, SC-03). DisableCMD = 1 blocca anche i file .bat/.cmd: DA VERIFICARE SUL PC PILOTA con i launcher.
        @{ Id = 'Tools.DisableRegistryTools'; Scope = 'DefaultUser'; Path = 'Software\Microsoft\Windows\CurrentVersion\Policies\System'; Name = 'DisableRegistryTools'; Type = 'DWord'; Value = 1; Req = @('AG-13', 'SC-03') }
        @{ Id = 'Tools.DisableCMD'; Scope = 'DefaultUser'; Path = 'Software\Policies\Microsoft\Windows\System'; Name = 'DisableCMD'; Type = 'DWord'; Value = 1; Req = @('AG-13', 'SC-03') }
        @{ Id = 'Tools.NoControlPanel'; Scope = 'DefaultUser'; Path = 'Software\Microsoft\Windows\CurrentVersion\Policies\Explorer'; Name = 'NoControlPanel'; Type = 'DWord'; Value = 1; Req = @('AG-13', 'SC-03') }
        @{ Id = 'Tools.NoRun'; Scope = 'DefaultUser'; Path = 'Software\Microsoft\Windows\CurrentVersion\Policies\Explorer'; Name = 'NoRun'; Type = 'DWord'; Value = 1; Req = @('AG-13', 'SC-03') }
        @{ Id = 'Tools.NoWinKeys'; Scope = 'DefaultUser'; Path = 'Software\Microsoft\Windows\CurrentVersion\Policies\Explorer'; Name = 'NoWinKeys'; Type = 'DWord'; Value = 1; Req = @('AG-13', 'SC-03') }

        # Accessibilità: scorciatoie (Maiusc x5, Bloc Num 5 s, Maiusc destro 8 s) disattivate. Valori stringa.
        @{ Id = 'Access.StickyKeys'; Scope = 'DefaultUser'; Path = 'Control Panel\Accessibility\StickyKeys'; Name = 'Flags'; Type = 'String'; Value = '506'; Req = @('AG-13') }
        @{ Id = 'Access.ToggleKeys'; Scope = 'DefaultUser'; Path = 'Control Panel\Accessibility\ToggleKeys'; Name = 'Flags'; Type = 'String'; Value = '58'; Req = @('AG-13') }
        @{ Id = 'Access.KeyboardResponse'; Scope = 'DefaultUser'; Path = 'Control Panel\Accessibility\Keyboard Response'; Name = 'Flags'; Type = 'String'; Value = '122'; Req = @('AG-13') }

        # Game Bar e tasto Xbox (AG-13, SC-12)
        @{ Id = 'GameBar.AllowGameDVR'; Scope = 'Machine'; Path = 'SOFTWARE\Policies\Microsoft\Windows\GameDVR'; Name = 'AllowGameDVR'; Type = 'DWord'; Value = 0; Req = @('AG-13', 'SC-12') }
        @{ Id = 'GameBar.UseNexus'; Scope = 'DefaultUser'; Path = 'Software\Microsoft\GameBar'; Name = 'UseNexusForGameBarEnabled'; Type = 'DWord'; Value = 0; Req = @('AG-13', 'SC-12') }
        @{ Id = 'GameBar.GameDVREnabled'; Scope = 'DefaultUser'; Path = 'System\GameConfigStore'; Name = 'GameDVR_Enabled'; Type = 'DWord'; Value = 0; Req = @('AG-13', 'SC-12') }

        # Contenuti web di Windows (SC-12)
        @{ Id = 'Web.Widgets'; Scope = 'Machine'; Path = 'SOFTWARE\Policies\Microsoft\Dsh'; Name = 'AllowNewsAndInterests'; Type = 'DWord'; Value = 0; Req = @('SC-12') }
        @{ Id = 'Web.ConsumerFeatures'; Scope = 'Machine'; Path = 'SOFTWARE\Policies\Microsoft\Windows\CloudContent'; Name = 'DisableWindowsConsumerFeatures'; Type = 'DWord'; Value = 1; Req = @('SC-12') }
        @{ Id = 'Web.OneDrive'; Scope = 'Machine'; Path = 'SOFTWARE\Policies\Microsoft\Windows\OneDrive'; Name = 'DisableFileSyncNGSC'; Type = 'DWord'; Value = 1; Req = @('SC-12') }
        @{ Id = 'Web.Copilot'; Scope = 'DefaultUser'; Path = 'Software\Policies\Microsoft\Windows\WindowsCopilot'; Name = 'TurnOffWindowsCopilot'; Type = 'DWord'; Value = 1; Req = @('SC-12') }
        @{ Id = 'Web.OneDriveSetup'; Scope = 'DefaultUser'; Path = 'Software\Microsoft\Windows\CurrentVersion\Run'; Name = 'OneDriveSetup'; Ensure = 'Absent'; Req = @('SC-12') }

        # Primo accesso rapido (AG-05)
        @{ Id = 'Logon.FirstLogonAnimation'; Scope = 'Machine'; Path = 'SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\System'; Name = 'EnableFirstLogonAnimation'; Type = 'DWord'; Value = 0; Req = @('AG-05') }
        @{ Id = 'Logon.PrivacyExperience'; Scope = 'Machine'; Path = 'SOFTWARE\Policies\Microsoft\Windows\OOBE'; Name = 'DisablePrivacyExperience'; Type = 'DWord'; Value = 1; Req = @('AG-05') }

        # Schermata di accesso (piano 080, M-3). Niente pulsante di spegnimento senza accesso (AG-13); nessun nome utente
        # mostrato né elenco degli utenti locali (SC-02). DontDisplayLastUserName = 1 e accesso automatico dopo la pulizia
        # (piano 071): DA VERIFICARE SUL PC PILOTA che Winlogon\DefaultUserName resti valorizzato dopo il logout (guida,
        # paragrafo 2); se si svuota, togliere qui la voce Logon.DontDisplayLastUserName, riapplicare e annotarlo.
        @{ Id = 'Logon.ShutdownWithoutLogon'; Scope = 'Machine'; Path = 'SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\System'; Name = 'ShutdownWithoutLogon'; Type = 'DWord'; Value = 0; Req = @('AG-13') }
        @{ Id = 'Logon.DontDisplayLastUserName'; Scope = 'Machine'; Path = 'SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\System'; Name = 'DontDisplayLastUserName'; Type = 'DWord'; Value = 1; Req = @('SC-02') }
        @{ Id = 'Logon.EnumerateLocalUsers'; Scope = 'Machine'; Path = 'SOFTWARE\Policies\Microsoft\Windows\System'; Name = 'EnumerateLocalUsers'; Type = 'DWord'; Value = 0; Req = @('SC-02') }

        # Niente esecuzione automatica dai supporti (piano 080, M-3; SC-04): 255 = tutti i tipi di unità.
        @{ Id = 'AutoRun.NoDriveTypeAutoRun'; Scope = 'Machine'; Path = 'SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\Explorer'; Name = 'NoDriveTypeAutoRun'; Type = 'DWord'; Value = 255; Req = @('SC-04') }
        @{ Id = 'AutoRun.NoAutorun'; Scope = 'Machine'; Path = 'SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\Explorer'; Name = 'NoAutorun'; Type = 'DWord'; Value = 1; Req = @('SC-04') }
    )

    # --- Soglia di blocco degli account (piano 080, M-3; SC-02) ----------------------------------------------------------
    # Criterio di sicurezza locale, letto e scritto solo con secedit.exe (/export e /configure, /areas SECURITYPOLICY) tramite
    # Invoke-UdlSeceditExe. Valori predefiniti di Windows 11 per le installazioni nuove: 10 tentativi, blocco di 10 minuti,
    # azzeramento del conteggio dopo 10 minuti. Vincolo verificato dal modulo: ResetLockoutCount <= LockoutDuration
    # (LockoutDuration = 0 vuol dire "fino allo sblocco da parte di un amministratore"). L'amministratore predefinito
    # (RID 500) per Windows non si blocca.
    AccountLockout         = @{ LockoutBadCount = 10; LockoutDuration = 10; ResetLockoutCount = 10 }
    AccountLockoutReq      = @('SC-02')
    # Sezione dell'INF di secedit (nomi non localizzati) e cartella temporanea, creata dentro la cartella del backup
    # (BackupFolder) con un suffisso casuale e cancellata in finally.
    SeceditSection         = 'System Access'
    SeceditWorkFolderPrefix = 'secedit-'

    # --- Servizi (rilievo rimandato "WebClient"; SC-12) ---------------------------------------------------------------------
    Services               = @(
        @{ Name = 'WebClient'; StartupType = 'Disabled'; Stop = $true; Req = @('SC-12') }
    )

    # --- Browser (SC-12, Q124 = A) -------------------------------------------------------------------------------------------
    # Solo segnalazione, nessuna disinstallazione. KnownPaths: relativi a Program Files e Program Files (x86).
    # Le installazioni per utente (cartelle del profilo) non si vedono da qui: le blocca AppLocker (piano 073).
    # AppLockerBlockAccepted: ammesso se bloccato per il cliente da AppLocker (piano 073); fino ad allora è un avviso.
    Browsers               = @(
        @{ Name = 'Google Chrome'; Executables = @('chrome.exe'); UninstallPatterns = @('Google Chrome*'); KnownPaths = @('Google\Chrome\Application\chrome.exe'); AppLockerBlockAccepted = $false }
        @{ Name = 'Mozilla Firefox'; Executables = @('firefox.exe'); UninstallPatterns = @('Mozilla Firefox*'); KnownPaths = @('Mozilla Firefox\firefox.exe'); AppLockerBlockAccepted = $false }
        @{ Name = 'Opera'; Executables = @('opera.exe', 'launcher.exe'); UninstallPatterns = @('Opera*'); KnownPaths = @('Opera\launcher.exe'); AppLockerBlockAccepted = $false }
        @{ Name = 'Brave'; Executables = @('brave.exe'); UninstallPatterns = @('Brave*'); KnownPaths = @('BraveSoftware\Brave-Browser\Application\brave.exe'); AppLockerBlockAccepted = $false }
        @{ Name = 'Vivaldi'; Executables = @('vivaldi.exe'); UninstallPatterns = @('Vivaldi*'); KnownPaths = @('Vivaldi\Application\vivaldi.exe'); AppLockerBlockAccepted = $false }
        # Su Windows 11 iexplore.exe esiste sempre e apre Edge: trattato come Edge.
        @{ Name = 'Internet Explorer'; Executables = @('iexplore.exe'); UninstallPatterns = @(); KnownPaths = @('Internet Explorer\iexplore.exe'); AppLockerBlockAccepted = $true }
        @{ Name = 'Microsoft Edge'; Executables = @('msedge.exe'); UninstallPatterns = @('Microsoft Edge'); KnownPaths = @('Microsoft\Edge\Application\msedge.exe'); AppLockerBlockAccepted = $true }
    )

    # --- Testi (NF-10) -------------------------------------------------------------------------------------------------------
    # Segnaposto {0}, {1}, ... come in [string]::Format. Mai segreti nei testi.
    Status                 = @{ Ok = 'OK'; Ko = 'KO'; Warning = 'AVVISO'; Info = 'INFO'; NotChecked = 'NON VERIFICATO'; Absent = 'ASSENTE' }
    Messages               = @{
        NotAdministrator        = 'Serve PowerShell 7 avviato come amministratore (Esegui come amministratore). Lo script non chiede l''elevazione da solo. Nessuna modifica eseguita.'
        ComputerNameMismatch    = '-ConfirmComputerName ''{0}'' non coincide con il nome di questo computer: lo script si esegue solo sul PC pilota, indicandone il nome. Nessuna modifica eseguita.'
        AgentServiceMissing     = 'Il servizio ''{0}'' non è installato: questa non è una postazione Underdome (installa prima l''agente con scripts/station). Nessuna modifica eseguita.'
        SessionModeMismatch     = 'Agent:SessionMode nella configurazione installata (''{0}'') è ''{1}'' invece di ''{2}''. Nessuna modifica eseguita.'
        AgentSettingsMissing    = 'Configurazione dell''agente non trovata in ''{0}'': controlla -InstallRoot. Nessuna modifica eseguita.'
        HiveAlreadyMounted      = 'L''hive HKU\{0} è già montato (esecuzione precedente interrotta?): smontalo con ''reg.exe unload HKU\{0}'' da un prompt amministratore e riprova. Nessuna modifica eseguita.'
        InstallRootInvalid      = '-InstallRoot deve essere un percorso assoluto (ricevuto: ''{0}''). Nessuna modifica eseguita.'
        SessionHostMissing      = 'Segnaposto della shell non trovato: ''{0}''. Aggiorna l''installazione (scripts/station, pacchetto con SessionHost) e riprova. Nessuna modifica eseguita.'
        ClientUserIsAdmin       = 'L''utente cliente ''{0}'' è membro di Administrators: il cliente non deve mai essere amministratore (SC-01). Toglilo dal gruppo a mano e riprova. Nessuna modifica eseguita.'
        GroupMembersUnreadable  = 'Impossibile leggere i membri del gruppo ''{0}'' ({1}): controlla a mano e riprova.'
        BackupFolderUnsafe      = 'La cartella del backup ''{0}'' non è sicura ({1}): controllala e rimuovila a mano. Nessuna modifica eseguita.'
        BackupMissing           = 'Backup non trovato in ''{0}'': non c''è nulla da ripristinare con lo script. Vedi scripts/lockdown/README.md, paragrafo "Rollback senza backup".'
        BackupUnreadable        = 'Backup ''{0}'' non leggibile ({1}): non lo modifico. Controllalo a mano.'
        DefaultProfileMissing   = 'Profilo predefinito non trovato (ProfileList\Default o file ''{0}'').'
        RegExeFailed            = 'reg.exe {0} fallito con codice {1}: {2}'
        HiveUnloadFailed        = 'Impossibile smontare HKU\{0} ({1}): chiudi regedit e altri programmi, poi esegui ''reg.exe unload HKU\{0}'' da un prompt amministratore.'
        LsaFailed               = 'Operazione sul segreto LSA fallita (codice Windows {0}). Accesso automatico non configurato: riesegui Set-UnderdomeLockdown.ps1 con -RotateClientPassword.'
        ExistingUserNoPassword  = 'L''utente ''{0}'' esiste già e la sua password non è nota allo script: accesso automatico non configurato in questa esecuzione. Riesegui con -RotateClientPassword per generarne una nuova (nessuno la vedrà).'
        AutoLogonSkipped        = 'Accesso automatico non configurato in questa esecuzione: password del cliente non disponibile (utente nuovo con -WhatIf, oppure utente esistente senza -RotateClientPassword).'
        ScancodeMapReplaced     = 'Scancode Map esistente con un valore diverso: verrà sostituita (il valore precedente resta nel backup).'
        BrowserFound            = 'Browser trovato: {0} ({1}). Disinstallalo a mano (SC-12).'
        BrowserFoundAppLocker   = 'Browser trovato: {0} ({1}). Ammesso solo se bloccato per il cliente da AppLocker (piano 073).'
        ExistingProfile         = 'Il profilo del cliente esiste già (''{0}''): contiene le impostazioni precedenti e si elimina alla prima pulizia (piano 071: riavvio, accesso automatico, pulizia).'
        ServiceMissing          = 'Servizio ''{0}'' non presente su questo PC: nessuna modifica.'
        WindowsEdition          = 'Edizione di Windows: {0} (annotala: AppLocker, piano 073, richiede Pro, Enterprise o Education).'
        RestartRequired         = 'Fatto. Serve un riavvio perché le modifiche abbiano effetto (Scancode Map, accesso automatico, shell). Poi esegui Test-UnderdomeLockdown.ps1.'
        RemoveRestartRequired   = 'Ripristino completato. Serve un riavvio: dopo, l''accesso è quello normale di Windows con Esplora risorse.'
        SensitiveNotRestored    = 'Il valore Winlogon ''{0}'' esisteva prima del lockdown ma non è stato salvato (dato sensibile): non viene ripristinato.'
        ProfileLoaded           = 'Il profilo del cliente è in uso (sessione aperta): riavvia e riesegui con -RemoveClientUser per eliminarlo.'
        ProfileStillPresent     = 'Il profilo del cliente (''{0}'') contiene ancora i criteri del lockdown: eliminalo con -RemoveClientUser o con la pulizia (piano 071).'
        BackupArchived          = 'Backup archiviato in ''{0}''.'
        UserNotFound            = 'Utente cliente ''{0}'' non presente.'
        PolicyKeyMissing        = 'Chiave dei criteri ''{0}'' assente nell''hive predefinito: nulla da proteggere.'
        # Gruppo dei manutentori (piano 079, I-5)
        MaintainerUserMissing   = 'L''utente ''{0}'' indicato in -MaintainerUserName non è un utente locale di questo PC. Nessuna modifica eseguita.'
        MaintainerIsClient      = '''{0}'' è l''utente cliente: non può essere un manutentore (SC-01). Nessuna modifica eseguita.'
        MaintainerNotAdmin      = 'L''utente ''{0}'' non è membro di Administrators: nel gruppo {1} vanno solo amministratori locali. Nessuna modifica eseguita.'
        MaintainerClientMember  = 'L''utente cliente ''{0}'' è nel gruppo {1}: con AppLocker potrebbe eseguire tutto (SC-01). Toglilo a mano (Remove-LocalGroupMember -Name {1} -Member {0}) e riprova. Nessuna modifica eseguita.'
        MaintainerGroupEmptyEnforce = 'Il gruppo {0} non conterrebbe nessun amministratore locale abilitato: in modalità Applica l''account del gestore, non elevato, non potrebbe eseguire nulla. Riesegui con -MaintainerUserName <account del gestore> (guida docs/guides/pilot-m6-lockdown.md, paragrafo 3). Nessuna modifica eseguita.'
        MaintainerGroupEmptyAudit = 'Il gruppo {0} non contiene nessun amministratore locale abilitato: prima di -Mode Enforce riesegui con -MaintainerUserName <account del gestore> (guida, paragrafo 3).'
        MaintainerGroupPending  = 'Gruppo {0} non ancora creato (-WhatIf o creazione non confermata): il criterio AppLocker non si genera né si applica in questa esecuzione.'
        MaintainerGroupKept     = 'Il gruppo {0} e i suoi membri restano (come il gruppo dei clienti): se non servono più, Remove-LocalGroup -Name {0}.'
        MaintainerGroupMissing  = 'Gruppo {0} assente: esegui Set-UnderdomeAppLocker.ps1 con -MaintainerUserName <account del gestore> (piano 079).'
        MaintainerNoAdmin       = 'nessun amministratore locale abilitato nel gruppo {0}: in Applica l''account del gestore non elevato resterebbe bloccato.'
        # Membri non ammessi nel gruppo dei manutentori (piano 079, m1): ammessi solo utenti locali abilitati e amministratori.
        MaintainerMemberWellKnown = '''{0}'' ({1}) è un gruppo ben noto di cui fa parte anche il cliente: con AppLocker il cliente eseguirebbe tutto (SC-01)'
        MaintainerMemberNotLocalUser = '''{0}'' ({1}) non è un utente locale (gruppo o account di dominio)'
        MaintainerMemberDisabled = '''{0}'' è un utente locale disabilitato'
        MaintainerMemberNotAdmin = '''{0}'' non è membro di Administrators'
        MaintainerMembersInvalidEnforce = 'Il gruppo {0} contiene membri non ammessi (solo amministratori locali abilitati): {1}. Toglili con Remove-LocalGroupMember -Name {0} -Member <nome> e riprova. Nessuna modifica eseguita.'
        MaintainerMembersInvalidAudit = 'Il gruppo {0} contiene membri non ammessi (solo amministratori locali abilitati): {1}. Toglili con Remove-LocalGroupMember -Name {0} -Member <nome> prima di -Mode Enforce.'
        # Soglia di blocco degli account e ripristino prudente (piano 080, M-3, M-4)
        AccountLockoutInvalid   = 'AccountLockout in UnderdomeLockdown.psd1 non valido: {0}. Nessuna modifica eseguita.'
        SeceditRejected         = 'secedit.exe: comando non ammesso ''{0}'' (solo /export e /configure con /areas SECURITYPOLICY).'
        SeceditFailed           = 'secedit.exe {0} fallito con codice {1}: {2}'
        SeceditExportMissing    = 'secedit.exe /export non ha prodotto il file ''{0}''.'
        RestoreIncomplete       = 'Ripristino incompleto: {0} voci non ripristinate ({1}). Il backup resta in ''{2}''. Correggi la causa (vedi gli avvisi) e riesegui Remove-UnderdomeLockdown.ps1: ripristinerà solo ciò che manca.'
        RestoreEntryFailed      = 'Voce ''{0}'' non ripristinata: {1}'
        RestoreWhatIf           = 'Con -WhatIf il backup non viene archiviato.'
    }
}
