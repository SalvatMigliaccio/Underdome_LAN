#Requires -Version 7.4
# Test Pester (>= 6.0) di Remove-UnderdomeLockdown.ps1 (piano 072, criteri 1, 2, 11).
# REGOLA 6 di CLAUDE.md: lo script gira solo dentro i Mock (LockdownTestSupport.ps1); backup e configurazione finta solo in TestDrive.

BeforeAll {
    . (Join-Path -Path $PSScriptRoot -ChildPath 'LockdownTestSupport.ps1')

    $script:winlogon = "Registry::HKEY_LOCAL_MACHINE\$($script:LockdownSettings.Winlogon.Path)"
    $script:hkuSystem = "Registry::HKEY_USERS\UnderdomeDefault\$($script:LockdownSettings.Shell.Path)"
    $script:hklmSystem = 'Registry::HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\System'
    $script:gameDvr = 'Registry::HKEY_LOCAL_MACHINE\SOFTWARE\Policies\Microsoft\Windows\GameDVR'

    function Write-TestBackup {
        # Backup finto: voci con valore precedente, voci prima assenti, una voce sensibile, ACL e servizio.
        $winlogonPath = $script:LockdownSettings.Winlogon.Path
        $backup = [ordered]@{
            Version  = 1
            Registry = [ordered]@{
                'Machine|SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\System|HideFastUserSwitching' = [ordered]@{ Scope = 'Machine'; Path = 'SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\System'; Name = 'HideFastUserSwitching'; Existed = $true; Kind = 'DWord'; Value = 1; Sensitive = $false }
                'Machine|SOFTWARE\Policies\Microsoft\Windows\GameDVR|AllowGameDVR'                       = [ordered]@{ Scope = 'Machine'; Path = 'SOFTWARE\Policies\Microsoft\Windows\GameDVR'; Name = 'AllowGameDVR'; Existed = $false; Kind = ''; Value = $null; Sensitive = $false }
                'Machine|SYSTEM\CurrentControlSet\Control\Keyboard Layout|Scancode Map'                   = [ordered]@{ Scope = 'Machine'; Path = 'SYSTEM\CurrentControlSet\Control\Keyboard Layout'; Name = 'Scancode Map'; Existed = $true; Kind = 'Binary'; Value = [Convert]::ToBase64String([byte[]](1, 2, 3)); Sensitive = $false }
                "Machine|$winlogonPath|AutoAdminLogon"                                                     = [ordered]@{ Scope = 'Machine'; Path = $winlogonPath; Name = 'AutoAdminLogon'; Existed = $false; Kind = ''; Value = $null; Sensitive = $false }
                "Machine|$winlogonPath|DefaultUserName"                                                    = [ordered]@{ Scope = 'Machine'; Path = $winlogonPath; Name = 'DefaultUserName'; Existed = $true; Kind = 'String'; Value = 'Max'; Sensitive = $false }
                "Machine|$winlogonPath|DefaultPassword"                                                    = [ordered]@{ Scope = 'Machine'; Path = $winlogonPath; Name = 'DefaultPassword'; Existed = $true; Kind = 'String'; Value = $null; Sensitive = $true }
                'DefaultUser|Software\Microsoft\Windows\CurrentVersion\Policies\System|Shell'             = [ordered]@{ Scope = 'DefaultUser'; Path = 'Software\Microsoft\Windows\CurrentVersion\Policies\System'; Name = 'Shell'; Existed = $false; Kind = ''; Value = $null; Sensitive = $false }
                'DefaultUser|Control Panel\Accessibility\StickyKeys|Flags'                                 = [ordered]@{ Scope = 'DefaultUser'; Path = 'Control Panel\Accessibility\StickyKeys'; Name = 'Flags'; Existed = $true; Kind = 'String'; Value = '510'; Sensitive = $false }
            }
            KeyAcl   = [ordered]@{
                'DefaultUser|Software\Policies|' = [ordered]@{ Scope = 'DefaultUser'; Path = 'Software\Policies'; Sddl = 'O:BAG:SYD:(A;CI;KA;;;SY)(A;CI;KA;;;BA)(A;CI;KR;;;BU)' }
            }
            Services = [ordered]@{ WebClient = [ordered]@{ StartType = 'Manual' } }
        }
        $folder = Split-Path -Parent $script:Fake.BackupPath
        $null = New-Item -ItemType Directory -Path $folder -Force
        Set-Content -LiteralPath $script:Fake.BackupPath -Value ($backup | ConvertTo-Json -Depth 8) -Encoding utf8NoBOM
    }

    function Initialize-LockedState {
        # Stato dopo Set-: valori del lockdown presenti, segreto LSA, WebClient disattivato.
        Set-FakeRegistryValue -Path $script:hklmSystem -Name 'HideFastUserSwitching' -Kind 'DWord' -Value 0
        Set-FakeRegistryValue -Path $script:gameDvr -Name 'AllowGameDVR' -Kind 'DWord' -Value 0
        Set-FakeRegistryValue -Path 'Registry::HKEY_LOCAL_MACHINE\SYSTEM\CurrentControlSet\Control\Keyboard Layout' -Name 'Scancode Map' -Kind 'Binary' -Value ([byte[]](0, 0, 0, 0))
        Set-FakeRegistryValue -Path $script:winlogon -Name 'AutoAdminLogon' -Kind 'String' -Value '1'
        Set-FakeRegistryValue -Path $script:winlogon -Name 'DefaultUserName' -Kind 'String' -Value 'Cliente'
        Set-FakeRegistryValue -Path $script:hkuSystem -Name 'Shell' -Kind 'String' -Value $script:Fake.SessionHost
        Set-FakeRegistryValue -Path 'Registry::HKEY_USERS\UnderdomeDefault\Control Panel\Accessibility\StickyKeys' -Name 'Flags' -Kind 'String' -Value '506'
        $script:Fake.Acl['Registry::HKEY_USERS\UnderdomeDefault\Software\Policies'] = Get-UdlPolicyKeySddl -Settings $script:LockdownSettings
        $script:Fake.Lsa = 'Present'
        $script:Fake.WebClient.StartType = 'Disabled'
        $script:Fake.WebClient.Status = 'Stopped'
        $script:Fake.User = New-FakeUser
    }
}

Describe 'D-15: con -WhatIf Remove-UnderdomeLockdown non modifica nulla (criterio 1)' -Tag 'D-15' {
    It 'nessuna scrittura, nessun montaggio, backup ancora al suo posto' {
        Reset-LockdownState -Root (Join-Path $TestDrive ([guid]::NewGuid().ToString('N')))
        Initialize-LockdownMock
        Initialize-LockedState
        Write-TestBackup

        Invoke-RemoveLockdown -Extra @{ WhatIf = $true; RemoveClientUser = $true }

        $script:Fake.Writes | Should -BeNullOrEmpty
        $script:Fake.RegExe | Should -BeNullOrEmpty
        $script:Fake.BackupPath | Should -Exist
        Should -Invoke -ModuleName UnderdomeLockdown Clear-LsaDefaultPassword -Times 0 -Exactly
        Should -Invoke -ModuleName UnderdomeLockdown Remove-LocalUser -Times 0 -Exactly
    }
}

Describe 'D-15: controlli iniziali di Remove- (criterio 2)' -Tag 'D-15' {
    BeforeEach {
        Reset-LockdownState -Root (Join-Path $TestDrive ([guid]::NewGuid().ToString('N')))
        Initialize-LockdownMock
        Initialize-LockedState
        Write-TestBackup
    }

    It '<Case> → errore, nessuna modifica' -ForEach @(
        @{ Case = 'non amministratore'; Setup = { $script:Fake.IsAdmin = $false }; Computer = $null; Message = '*amministratore*' }
        @{ Case = 'nome del computer diverso'; Setup = {}; Computer = 'ALTRO-PC'; Message = '*-ConfirmComputerName*' }
        @{ Case = 'servizio dell agente assente'; Setup = { $script:Fake.AgentService = $false }; Computer = $null; Message = '*Underdome.Agent*' }
        @{ Case = 'SessionMode diverso da Wts'; Setup = { Set-Content -LiteralPath (Join-Path $script:Fake.InstallRoot 'Agent\appsettings.json') -Value '{ "Agent": { "SessionMode": "CurrentUser" } }' -Encoding utf8NoBOM }; Computer = $null; Message = '*SessionMode*' }
        @{ Case = 'backup assente'; Setup = { Remove-Item -LiteralPath $script:Fake.BackupPath }; Computer = $null; Message = '*Backup non trovato*' }
    ) {
        . $Setup
        $extra = @{}
        if ($null -ne $Computer) { $extra['ConfirmComputerName'] = $Computer }

        { Invoke-RemoveLockdown -Extra $extra } | Should -Throw -ExpectedMessage $Message

        $script:Fake.Writes | Should -BeNullOrEmpty
        $script:Fake.RegExe | Should -BeNullOrEmpty
    }
}

Describe 'NF-08: Remove- riporta ogni valore a quello del backup (criterio 11)' -Tag 'NF-08' {
    BeforeEach {
        Reset-LockdownState -Root (Join-Path $TestDrive ([guid]::NewGuid().ToString('N')))
        Initialize-LockdownMock
        Initialize-LockedState
        Write-TestBackup
    }

    It 'valori precedenti ripristinati, voci create eliminate, hive montato e smontato' {
        Invoke-RemoveLockdown

        (Get-FakeRegistryValue -Path $script:hklmSystem -Name 'HideFastUserSwitching').Value | Should -Be 1
        Get-FakeRegistryValue -Path $script:gameDvr -Name 'AllowGameDVR' | Should -BeNullOrEmpty
        $map = Get-FakeRegistryValue -Path 'Registry::HKEY_LOCAL_MACHINE\SYSTEM\CurrentControlSet\Control\Keyboard Layout' -Name 'Scancode Map'
        $map.Kind | Should -Be 'Binary'
        @($map.Value) -join ',' | Should -Be '1,2,3'
        (Get-FakeRegistryValue -Path $script:winlogon -Name 'DefaultUserName').Value | Should -Be 'Max'
        Get-FakeRegistryValue -Path $script:hkuSystem -Name 'Shell' | Should -BeNullOrEmpty
        (Get-FakeRegistryValue -Path 'Registry::HKEY_USERS\UnderdomeDefault\Control Panel\Accessibility\StickyKeys' -Name 'Flags').Value | Should -Be '510'
        $script:Fake.RegExe | Should -Be @("load HKU\UnderdomeDefault $(Join-Path $script:Fake.Root 'Default\NTUSER.DAT')", 'unload HKU\UnderdomeDefault')
    }

    It 'AutoAdminLogon = 0, segreto LSA cancellato una volta, DefaultPassword sensibile non ripristinata (avviso)' {
        Invoke-RemoveLockdown

        $value = Get-FakeRegistryValue -Path $script:winlogon -Name 'AutoAdminLogon'
        $value.Value | Should -Be '0'
        $value.Kind | Should -Be 'String'
        Should -Invoke -ModuleName UnderdomeLockdown Clear-LsaDefaultPassword -Times 1 -Exactly
        Get-FakeRegistryValue -Path $script:winlogon -Name 'DefaultPassword' | Should -BeNullOrEmpty
        ($script:Fake.Warnings -join "`n") | Should -Match 'DefaultPassword'
    }

    It 'ACL precedente delle chiavi dei criteri e tipo d avvio di WebClient ripristinati' {
        Invoke-RemoveLockdown

        $script:Fake.Acl['Registry::HKEY_USERS\UnderdomeDefault\Software\Policies'] | Should -Be 'O:BAG:SYD:(A;CI;KA;;;SY)(A;CI;KA;;;BA)(A;CI;KR;;;BU)'
        Should -Invoke -ModuleName UnderdomeLockdown Set-Service -Times 1 -Exactly -ParameterFilter { $Name -eq 'WebClient' -and $StartupType -eq 'Manual' }
        Should -Invoke -ModuleName UnderdomeLockdown Start-Service -Times 0 -Exactly
    }

    It 'senza -RemoveClientUser utente e profilo restano; il backup viene archiviato' {
        Invoke-RemoveLockdown

        Should -Invoke -ModuleName UnderdomeLockdown Remove-LocalUser -Times 0 -Exactly
        Should -Invoke -ModuleName UnderdomeLockdown Remove-CimInstance -Times 0 -Exactly
        $script:Fake.BackupPath | Should -Not -Exist
        @(Get-ChildItem -LiteralPath (Split-Path -Parent $script:Fake.BackupPath) -Filter 'backup-*.json').Count | Should -Be 1
    }

    It 'con -RemoveClientUser elimina profilo e utente, non il gruppo' {
        $script:Fake.Profile = New-FakeProfile -Loaded $false

        Invoke-RemoveLockdown -Extra @{ RemoveClientUser = $true }

        Should -Invoke -ModuleName UnderdomeLockdown Remove-CimInstance -Times 1 -Exactly
        Should -Invoke -ModuleName UnderdomeLockdown Remove-LocalUser -Times 1 -Exactly -ParameterFilter { $Name -eq 'Cliente' }
        Should -Invoke -ModuleName UnderdomeLockdown Remove-LocalGroupMember -Times 0 -Exactly
        $script:Fake.Writes | Should -Not -Contain 'Remove-LocalGroup'
    }

    It 'con -RemoveClientUser e profilo in uso: niente eliminazioni, avviso' {
        $script:Fake.Profile = New-FakeProfile -Loaded $true

        Invoke-RemoveLockdown -Extra @{ RemoveClientUser = $true }

        Should -Invoke -ModuleName UnderdomeLockdown Remove-CimInstance -Times 0 -Exactly
        Should -Invoke -ModuleName UnderdomeLockdown Remove-LocalUser -Times 0 -Exactly
        ($script:Fake.Warnings -join "`n") | Should -Match 'in uso'
    }

    It 'unload chiamato anche se un ripristino nell hive fallisce; il backup resta (piano 080: errore con la chiave, le altre voci proseguono)' {
        $script:Fake.FailOnHkuWrite = $true

        { Invoke-RemoveLockdown } | Should -Throw -ExpectedMessage '*Ripristino incompleto*StickyKeys*'

        $script:Fake.RegExe | Should -Contain 'unload HKU\UnderdomeDefault'
        $script:Fake.BackupPath | Should -Exist
        ($script:Fake.Warnings -join "`n") | Should -Match 'scrittura fallita'
        # Le voci dopo quella fallita sono comunque ripristinate (servizi, accesso automatico).
        $script:Fake.WebClient.StartType | Should -Be 'Manual'
        $script:Fake.Lsa | Should -Be 'Absent'
    }
}

Describe 'NF-08: Set- poi Remove- riportano il registro allo stato iniziale (criteri 3 e 11)' -Tag 'NF-08' {
    It 'tutte le voci tornano come prima, salvo AutoAdminLogon = 0' {
        Reset-LockdownState -Root (Join-Path $TestDrive ([guid]::NewGuid().ToString('N')))
        Initialize-LockdownMock
        Set-FakeRegistryValue -Path $script:hklmSystem -Name 'HideFastUserSwitching' -Kind 'DWord' -Value 1
        Set-FakeRegistryValue -Path 'Registry::HKEY_USERS\UnderdomeDefault\Software\Microsoft\Windows\CurrentVersion\Run' -Name 'OneDriveSetup' -Kind 'String' -Value 'OneDriveSetup.exe /thfirstsetup'
        $initialRegistry = ($script:Fake.Registry.Keys | Sort-Object | ForEach-Object { "$_=$($script:Fake.Registry[$_].Kind):$(@($script:Fake.Registry[$_].Value) -join ',')" }) -join "`n"
        $initialAcl = ($script:Fake.Acl.Keys | Sort-Object | ForEach-Object { "$_=$($script:Fake.Acl[$_])" }) -join "`n"

        Invoke-SetLockdown
        Invoke-RemoveLockdown

        $null = $script:Fake.Registry.Remove("$($script:winlogon)|AutoAdminLogon")
        $finalRegistry = ($script:Fake.Registry.Keys | Sort-Object | ForEach-Object { "$_=$($script:Fake.Registry[$_].Kind):$(@($script:Fake.Registry[$_].Value) -join ',')" }) -join "`n"
        $finalRegistry | Should -BeExactly $initialRegistry
        ($script:Fake.Acl.Keys | Sort-Object | ForEach-Object { "$_=$($script:Fake.Acl[$_])" }) -join "`n" | Should -BeExactly $initialAcl
        $script:Fake.WebClient.StartType | Should -Be 'Manual'
        $script:Fake.Lsa | Should -Be 'Absent'
        # Soglia di blocco (piano 080): la soglia precedente (0) torna; durata e azzeramento non si applicano con soglia 0.
        $script:Fake.AccountPolicy['LockoutBadCount'] | Should -Be 0
        @(Get-SeceditWorkFolder).Count | Should -Be 0
    }
}

Describe 'NF-08: il backup si archivia solo dopo un ripristino completo (piano 080, M-4, criterio 3)' -Tag 'NF-08' {
    BeforeAll {
        $script:keyA = 'Machine|SOFTWARE\Policies\Microsoft\Windows\GameDVR|AllowGameDVR'
        $script:keyB = 'Machine|SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\System|ShutdownWithoutLogon'
        $script:keyC = 'Machine|SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\Explorer|NoAutorun'

        function Write-ThreeEntryBackup {
            # Backup con tre voci di macchina (una con valore precedente, due prima assenti), senza hive, servizi o LSA.
            $backup = [ordered]@{
                Version  = 1
                Registry = [ordered]@{
                    $script:keyA = [ordered]@{ Scope = 'Machine'; Path = 'SOFTWARE\Policies\Microsoft\Windows\GameDVR'; Name = 'AllowGameDVR'; Existed = $true; Kind = 'DWord'; Value = 1; Sensitive = $false }
                    $script:keyB = [ordered]@{ Scope = 'Machine'; Path = 'SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\System'; Name = 'ShutdownWithoutLogon'; Existed = $false; Kind = ''; Value = $null; Sensitive = $false }
                    $script:keyC = [ordered]@{ Scope = 'Machine'; Path = 'SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\Explorer'; Name = 'NoAutorun'; Existed = $false; Kind = ''; Value = $null; Sensitive = $false }
                }
                KeyAcl   = [ordered]@{}
                Services = [ordered]@{}
            }
            $null = New-Item -ItemType Directory -Path (Split-Path -Parent $script:Fake.BackupPath) -Force
            Set-Content -LiteralPath $script:Fake.BackupPath -Value ($backup | ConvertTo-Json -Depth 8) -Encoding utf8NoBOM
        }

        function Get-ArchivedBackup {
            @(Get-ChildItem -LiteralPath (Split-Path -Parent $script:Fake.BackupPath) -Filter 'backup-*.json')
        }
    }

    BeforeEach {
        Reset-LockdownState -Root (Join-Path $TestDrive ([guid]::NewGuid().ToString('N')))
        Initialize-LockdownMock
        Set-FakeRegistryValue -Path 'Registry::HKEY_LOCAL_MACHINE\SOFTWARE\Policies\Microsoft\Windows\GameDVR' -Name 'AllowGameDVR' -Kind 'DWord' -Value 0
        Set-FakeRegistryValue -Path 'Registry::HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\System' -Name 'ShutdownWithoutLogon' -Kind 'DWord' -Value 0
        Set-FakeRegistryValue -Path 'Registry::HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\Explorer' -Name 'NoAutorun' -Kind 'DWord' -Value 1
        $script:Fake.Lsa = 'Present'
        Write-ThreeEntryBackup
    }

    It 'tutte ripristinate → backup archiviato, nessun errore' {
        Invoke-RemoveLockdown

        $script:Fake.BackupPath | Should -Not -Exist
        @(Get-ArchivedBackup).Count | Should -Be 1
        (Get-FakeRegistryValue -Path 'Registry::HKEY_LOCAL_MACHINE\SOFTWARE\Policies\Microsoft\Windows\GameDVR' -Name 'AllowGameDVR').Value | Should -Be 1
        Get-FakeRegistryValue -Path 'Registry::HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\Explorer' -Name 'NoAutorun' | Should -BeNullOrEmpty
    }

    It 'una voce Failed → backup non archiviato, errore con la chiave (mai il valore), le altre ripristinate' {
        Mock -ModuleName UnderdomeLockdown Remove-UdlRegistryValue -ParameterFilter { $Name -eq 'ShutdownWithoutLogon' } -MockWith { throw 'Test: accesso negato.' }

        { Invoke-RemoveLockdown } | Should -Throw -ExpectedMessage '*Ripristino incompleto: 1 voci*ShutdownWithoutLogon*Failed*'

        $script:Fake.BackupPath | Should -Exist
        @(Get-ArchivedBackup).Count | Should -Be 0
        ($script:Fake.Warnings -join "`n") | Should -Match 'ShutdownWithoutLogon.*accesso negato'
        (Get-FakeRegistryValue -Path 'Registry::HKEY_LOCAL_MACHINE\SOFTWARE\Policies\Microsoft\Windows\GameDVR' -Name 'AllowGameDVR').Value | Should -Be 1
        Get-FakeRegistryValue -Path 'Registry::HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\Explorer' -Name 'NoAutorun' | Should -BeNullOrEmpty
        $script:Fake.Lsa | Should -Be 'Absent'
    }

    It 'dopo la correzione una seconda esecuzione ripristina solo ciò che resta e archivia' {
        # Voce non scrivibile finché DenyWrite è vero (simula l'ACL temporanea del collaudo, guida paragrafo 9).
        $script:Fake | Add-Member -NotePropertyName DenyWrite -NotePropertyValue $true -Force
        Mock -ModuleName UnderdomeLockdown Remove-UdlRegistryValue -ParameterFilter { $Name -eq 'ShutdownWithoutLogon' -and $Fake.DenyWrite } -MockWith { throw 'Test: accesso negato.' }
        { Invoke-RemoveLockdown } | Should -Throw
        $script:Fake.Writes.Clear()
        $script:Fake.DenyWrite = $false

        Invoke-RemoveLockdown

        $script:Fake.Writes | Should -Be @('Remove Registry::HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\System|ShutdownWithoutLogon')
        $script:Fake.BackupPath | Should -Not -Exist
        @(Get-ArchivedBackup).Count | Should -Be 1
    }

    It 'una voce rifiutata con -Confirm (Skipped) → backup non archiviato, errore' {
        # La risposta "No" di -Confirm si simula con l'esito Skipped della voce.
        Mock -ModuleName UnderdomeLockdown Restore-UdlRegistryBackupEntry -ParameterFilter { $Item['Name'] -eq 'NoAutorun' } -MockWith { 'Skipped' }

        { Invoke-RemoveLockdown } | Should -Throw -ExpectedMessage '*NoAutorun*Skipped*'

        $script:Fake.BackupPath | Should -Exist
        @(Get-ArchivedBackup).Count | Should -Be 0
    }

    It '-WhatIf → nessuna scrittura, nessuna archiviazione, nessun errore' {
        { Invoke-RemoveLockdown -Extra @{ WhatIf = $true } } | Should -Not -Throw

        $script:Fake.Writes | Should -BeNullOrEmpty
        $script:Fake.BackupPath | Should -Exist
        @(Get-ArchivedBackup).Count | Should -Be 0
        ($script:Fake.Information -join "`n") | Should -Match 'WhatIf'
    }

    It 'Invoke-UdlRestore restituisce un esito per voce con la chiave' {
        $backup = Read-UdlBackup -Path $script:Fake.BackupPath
        $cmdlet = & { [CmdletBinding(SupportsShouldProcess)] param() $PSCmdlet } -Confirm:$false

        $outcomes = @(Invoke-UdlRestore -Cmdlet $cmdlet -Settings $script:LockdownSettings -Backup $backup)

        $outcomes.Count | Should -Be 3
        @($outcomes | ForEach-Object { $_.Outcome }) | Should -Be @('Restored', 'Restored', 'Restored')
        @($outcomes | ForEach-Object { $_.Key }) | Should -Contain "Registry:$($script:keyB)"
    }
}

Describe 'SC-02: ripristino della soglia di blocco con secedit (piano 080, criterio 2)' -Tag 'SC-02', 'NF-08' {
    BeforeEach {
        Reset-LockdownState -Root (Join-Path $TestDrive ([guid]::NewGuid().ToString('N')))
        Initialize-LockdownMock
        $script:Fake.AccountPolicy = [ordered]@{ LockoutBadCount = 10; ResetLockoutCount = 10; LockoutDuration = 10 }
    }

    It 'valori precedenti 5/15/20 riscritti tutti con /configure; backup archiviato; nessun file temporaneo' {
        $backup = [ordered]@{ Version = 1; Registry = @{}; KeyAcl = @{}; Services = @{}; AccountLockout = [ordered]@{ LockoutBadCount = 5; ResetLockoutCount = 15; LockoutDuration = 20 } }
        $null = New-Item -ItemType Directory -Path (Split-Path -Parent $script:Fake.BackupPath) -Force
        Set-Content -LiteralPath $script:Fake.BackupPath -Value ($backup | ConvertTo-Json -Depth 8) -Encoding utf8NoBOM

        Invoke-RemoveLockdown

        $script:Fake.AccountPolicy['LockoutBadCount'] | Should -Be 5
        $script:Fake.AccountPolicy['ResetLockoutCount'] | Should -Be 15
        $script:Fake.AccountPolicy['LockoutDuration'] | Should -Be 20
        $script:Fake.BackupPath | Should -Not -Exist
        @(Get-SeceditWorkFolder).Count | Should -Be 0
    }

    It 'soglia precedente 0: si riscrive solo LockoutBadCount' {
        $backup = [ordered]@{ Version = 1; Registry = @{}; KeyAcl = @{}; Services = @{}; AccountLockout = [ordered]@{ LockoutBadCount = 0; ResetLockoutCount = 30; LockoutDuration = 30 } }
        $null = New-Item -ItemType Directory -Path (Split-Path -Parent $script:Fake.BackupPath) -Force
        Set-Content -LiteralPath $script:Fake.BackupPath -Value ($backup | ConvertTo-Json -Depth 8) -Encoding utf8NoBOM

        Invoke-RemoveLockdown

        $script:Fake.SeceditInf.Count | Should -Be 1
        $script:Fake.SeceditInf[0] | Should -Match 'LockoutBadCount = 0'
        $script:Fake.SeceditInf[0] | Should -Not -Match 'LockoutDuration|ResetLockoutCount'
    }

    It '/configure che fallisce → esito Failed, backup non archiviato, file temporanei cancellati' {
        $script:Fake.FailSeceditConfigure = $true
        $backup = [ordered]@{ Version = 1; Registry = @{}; KeyAcl = @{}; Services = @{}; AccountLockout = [ordered]@{ LockoutBadCount = 0; ResetLockoutCount = 30; LockoutDuration = 30 } }
        $null = New-Item -ItemType Directory -Path (Split-Path -Parent $script:Fake.BackupPath) -Force
        Set-Content -LiteralPath $script:Fake.BackupPath -Value ($backup | ConvertTo-Json -Depth 8) -Encoding utf8NoBOM

        { Invoke-RemoveLockdown } | Should -Throw -ExpectedMessage '*AccountLockout:System Access*Failed*'

        $script:Fake.BackupPath | Should -Exist
        @(Get-SeceditWorkFolder).Count | Should -Be 0
    }

    It 'valori già uguali al backup: nessun /configure, esito Restored' {
        $backup = [ordered]@{ Version = 1; Registry = @{}; KeyAcl = @{}; Services = @{}; AccountLockout = [ordered]@{ LockoutBadCount = 10; ResetLockoutCount = 10; LockoutDuration = 10 } }
        $null = New-Item -ItemType Directory -Path (Split-Path -Parent $script:Fake.BackupPath) -Force
        Set-Content -LiteralPath $script:Fake.BackupPath -Value ($backup | ConvertTo-Json -Depth 8) -Encoding utf8NoBOM

        Invoke-RemoveLockdown

        $script:Fake.Secedit | Should -Be @('/export')
        $script:Fake.BackupPath | Should -Not -Exist
    }
}
