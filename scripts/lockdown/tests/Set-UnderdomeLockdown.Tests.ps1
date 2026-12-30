#Requires -Version 7.4
# Test Pester (>= 6.0) di Set-UnderdomeLockdown.ps1 (piano 072, criteri 1-10).
# REGOLA 6 di CLAUDE.md: lo script gira solo dentro i Mock (LockdownTestSupport.ps1). Registro, utenti, gruppi,
# servizi, ACL, reg.exe e segreto LSA sono simulati; i file (configurazione finta, backup) stanno solo in TestDrive.

BeforeAll {
    . (Join-Path -Path $PSScriptRoot -ChildPath 'LockdownTestSupport.ps1')

    function Get-WriteMockCount {
        # Numero di scritture simulate (registro, ACL, utenti, gruppi, servizi, LSA, profili).
        $script:Fake.Writes.Count
    }

    function Assert-NoSystemWrite {
        Should -Invoke -ModuleName UnderdomeLockdown Set-UdlRegistryValue -Times 0 -Exactly
        Should -Invoke -ModuleName UnderdomeLockdown Remove-UdlRegistryValue -Times 0 -Exactly
        Should -Invoke -ModuleName UnderdomeLockdown Set-UdlRegistryKeySddl -Times 0 -Exactly
        Should -Invoke -ModuleName UnderdomeLockdown New-LocalUser -Times 0 -Exactly
        Should -Invoke -ModuleName UnderdomeLockdown Set-LocalUser -Times 0 -Exactly
        Should -Invoke -ModuleName UnderdomeLockdown New-LocalGroup -Times 0 -Exactly
        Should -Invoke -ModuleName UnderdomeLockdown Add-LocalGroupMember -Times 0 -Exactly
        Should -Invoke -ModuleName UnderdomeLockdown Set-Service -Times 0 -Exactly
        Should -Invoke -ModuleName UnderdomeLockdown Stop-Service -Times 0 -Exactly
        Should -Invoke -ModuleName UnderdomeLockdown Invoke-UdlRegExe -Times 0 -Exactly
        Should -Invoke -ModuleName UnderdomeLockdown Set-LsaDefaultPassword -Times 0 -Exactly
        Should -Invoke -ModuleName UnderdomeLockdown Set-ItemProperty -Times 0 -Exactly
        Should -Invoke -ModuleName UnderdomeLockdown reg.exe -Times 0 -Exactly
        # Piano 080: con -WhatIf nemmeno la lettura con secedit (crea file temporanei).
        Should -Invoke -ModuleName UnderdomeLockdown Invoke-UdlSeceditExe -Times 0 -Exactly
        Should -Invoke -ModuleName UnderdomeLockdown secedit.exe -Times 0 -Exactly
        $script:Fake.Writes.Count | Should -Be 0
        $script:Fake.BackupPath | Should -Not -Exist
    }

    $script:winlogon = "Registry::HKEY_LOCAL_MACHINE\$($script:LockdownSettings.Winlogon.Path)"
    $script:hkuPolicies = "Registry::HKEY_USERS\UnderdomeDefault\$($script:LockdownSettings.Shell.Path)"
}

Describe 'D-15: con -WhatIf Set-UnderdomeLockdown non modifica nulla (criterio 1)' -Tag 'D-15' {
    BeforeEach {
        Reset-LockdownState -Root (Join-Path $TestDrive ([guid]::NewGuid().ToString('N')))
        Initialize-LockdownMock
    }

    It 'PC pulito: nessuna scrittura, nessun montaggio dell hive, nessun backup' {
        Invoke-SetLockdown -Extra @{ WhatIf = $true }
        Assert-NoSystemWrite
    }

    It 'utente esistente con -RotateClientPassword: nessuna nuova password, nessun segreto LSA' {
        $script:Fake.User = New-FakeUser
        Invoke-SetLockdown -Extra @{ WhatIf = $true; RotateClientPassword = $true }
        Assert-NoSystemWrite
    }
}

Describe 'D-15: controlli iniziali prima di qualunque modifica (criterio 2)' -Tag 'D-15' {
    BeforeEach {
        Reset-LockdownState -Root (Join-Path $TestDrive ([guid]::NewGuid().ToString('N')))
        Initialize-LockdownMock
    }

    It '<Case> → errore, zero scritture' -ForEach @(
        @{ Case = 'non amministratore'; Setup = { $script:Fake.IsAdmin = $false }; Message = '*amministratore*' }
        @{ Case = 'nome del computer diverso'; Setup = { $script:Fake | Add-Member -NotePropertyName ComputerName -NotePropertyValue 'ALTRO-PC' -Force }; Message = '*-ConfirmComputerName*' }
        @{ Case = 'servizio dell agente assente'; Setup = { $script:Fake.AgentService = $false }; Message = '*Underdome.Agent*' }
        @{ Case = 'SessionMode = CurrentUser in appsettings.Local.json'; Setup = { Set-Content -LiteralPath (Join-Path $script:Fake.InstallRoot 'Agent\appsettings.Local.json') -Value '{ "Agent": { "SessionMode": "CurrentUser" } }' -Encoding utf8NoBOM }; Message = '*SessionMode*CurrentUser*' }
        @{ Case = 'configurazione dell agente assente'; Setup = { Remove-Item -LiteralPath (Join-Path $script:Fake.InstallRoot 'Agent\appsettings.json') }; Message = '*Configurazione dell''agente non trovata*' }
        @{ Case = 'hive predefinito già montato'; Setup = { Mock -ModuleName UnderdomeLockdown Test-UdlDefaultHiveMounted { $true } }; Message = '*già montato*' }
        @{ Case = 'segnaposto assente'; Setup = { Remove-Item -LiteralPath $script:Fake.SessionHost }; Message = '*Segnaposto della shell non trovato*' }
    ) {
        . $Setup
        $computer = if ($script:Fake.PSObject.Properties['ComputerName']) { $script:Fake.ComputerName } else { $env:COMPUTERNAME }

        { Invoke-SetLockdown -Extra @{ ConfirmComputerName = $computer } } | Should -Throw -ExpectedMessage $Message
        Assert-NoSystemWrite
    }

    It 'non amministratore: si ferma prima di leggere il servizio' {
        $script:Fake.IsAdmin = $false
        { Invoke-SetLockdown } | Should -Throw
        Should -Invoke -ModuleName UnderdomeLockdown Get-Service -Times 0 -Exactly
    }
}

Describe 'NF-08: seconda esecuzione senza cambiamenti (criterio 3)' -Tag 'NF-08' {
    BeforeEach {
        Reset-LockdownState -Root (Join-Path $TestDrive ([guid]::NewGuid().ToString('N')))
        Initialize-LockdownMock
    }

    It 'la prima esecuzione scrive, la seconda non scrive nulla e non tocca il backup' {
        Invoke-SetLockdown
        (Get-WriteMockCount) | Should -BeGreaterThan 0
        $script:Fake.BackupPath | Should -Exist
        $backupBefore = Get-Content -LiteralPath $script:Fake.BackupPath -Raw
        $script:Fake.Writes.Clear()

        Invoke-SetLockdown

        $script:Fake.Writes | Should -BeNullOrEmpty
        Get-Content -LiteralPath $script:Fake.BackupPath -Raw | Should -BeExactly $backupBefore
    }

    It 'stato già conforme dall inizio: nessuna scrittura e nessun backup creato' {
        # Si prepara lo stato atteso con una prima esecuzione, poi si cancella il backup: nulla da cambiare, nessun backup.
        Invoke-SetLockdown
        Remove-Item -LiteralPath $script:Fake.BackupPath
        $script:Fake.Writes.Clear()

        Invoke-SetLockdown

        $script:Fake.Writes | Should -BeNullOrEmpty
        $script:Fake.BackupPath | Should -Not -Exist
    }

    It 'il backup conserva il valore originale anche se una voce cambia di nuovo' {
        Set-FakeRegistryValue -Path "Registry::HKEY_LOCAL_MACHINE\SOFTWARE\Policies\Microsoft\Windows\GameDVR" -Name 'AllowGameDVR' -Kind 'DWord' -Value 1
        Invoke-SetLockdown
        Set-FakeRegistryValue -Path "Registry::HKEY_LOCAL_MACHINE\SOFTWARE\Policies\Microsoft\Windows\GameDVR" -Name 'AllowGameDVR' -Kind 'DWord' -Value 7
        Invoke-SetLockdown

        $backup = Get-Content -LiteralPath $script:Fake.BackupPath -Raw | ConvertFrom-Json -AsHashtable
        $entry = $backup.Registry['Machine|SOFTWARE\Policies\Microsoft\Windows\GameDVR|AllowGameDVR']
        $entry.Existed | Should -BeTrue
        $entry.Value | Should -Be 1
        (Get-FakeRegistryValue -Path "Registry::HKEY_LOCAL_MACHINE\SOFTWARE\Policies\Microsoft\Windows\GameDVR" -Name 'AllowGameDVR').Value | Should -Be 0
    }
}

Describe 'SC-01: utente cliente standard nel gruppo dei clienti (criterio 4)' -Tag 'SC-01' {
    BeforeEach {
        Reset-LockdownState -Root (Join-Path $TestDrive ([guid]::NewGuid().ToString('N')))
        Initialize-LockdownMock
    }

    It 'utente assente: gruppo creato, utente creato con password SecureString che non scade e non si cambia, membro di Users e UnderdomeClients' {
        Invoke-SetLockdown

        Should -Invoke -ModuleName UnderdomeLockdown New-LocalGroup -Times 1 -Exactly -ParameterFilter { $Name -eq 'UnderdomeClients' }
        Should -Invoke -ModuleName UnderdomeLockdown New-LocalUser -Times 1 -Exactly -ParameterFilter {
            $Name -eq 'Cliente' -and $Password -is [securestring] -and
            $PasswordNeverExpires -and $UserMayNotChangePassword
        }
        Should -Invoke -ModuleName UnderdomeLockdown Add-LocalGroupMember -Times 1 -Exactly -ParameterFilter { [string]$SID -eq 'S-1-5-32-545' -and @($Member)[0].Name -eq 'Cliente' }
        Should -Invoke -ModuleName UnderdomeLockdown Add-LocalGroupMember -Times 1 -Exactly -ParameterFilter { $Name -eq 'UnderdomeClients' -and @($Member)[0].Name -eq 'Cliente' }
        Should -Invoke -ModuleName UnderdomeLockdown Add-LocalGroupMember -Times 0 -Exactly -ParameterFilter { [string]$SID -eq 'S-1-5-32-544' }
    }

    It 'utente presente in Administrators: errore senza modifiche (nemmeno al gruppo)' {
        $script:Fake.User = New-FakeUser
        $script:Fake.Members['S-1-5-32-544'].Add([pscustomobject]@{ Name = 'PILOTA\Cliente'; SID = 'S-1-5-21-1000-2000-3000-1001' })

        { Invoke-SetLockdown -Extra @{ RotateClientPassword = $true } } | Should -Throw -ExpectedMessage '*Administrators*SC-01*'

        Should -Invoke -ModuleName UnderdomeLockdown Remove-LocalGroupMember -Times 0 -Exactly
        Assert-NoSystemWrite
    }

    It 'utente amministratore riconosciuto per nome (SID diverso): errore' {
        $script:Fake.User = New-FakeUser
        $script:Fake.Members['S-1-5-32-544'].Add([pscustomobject]@{ Name = 'PILOTA\Cliente'; SID = 'S-1-5-21-9-9-9-500' })
        { Invoke-SetLockdown } | Should -Throw -ExpectedMessage '*Administrators*'
        Assert-NoSystemWrite
    }

    It 'membri di Administrators non leggibili: errore, nessuna modifica' {
        $script:Fake.User = New-FakeUser
        Mock -ModuleName UnderdomeLockdown Get-LocalGroupMember { throw 'membro orfano' } -ParameterFilter { [string]$SID -eq 'S-1-5-32-544' }
        { Invoke-SetLockdown } | Should -Throw -ExpectedMessage '*Impossibile leggere i membri*'
        Assert-NoSystemWrite
    }

    It 'utente esistente con password che scade: la imposta come permanente e non modificabile' {
        $user = New-FakeUser
        $user.PasswordExpires = [datetime]::UtcNow.AddDays(30)
        $user.UserMayChangePassword = $true
        $script:Fake.User = $user

        Invoke-SetLockdown

        Should -Invoke -ModuleName UnderdomeLockdown Set-LocalUser -Times 1 -Exactly -ParameterFilter { $PasswordNeverExpires -eq $true -and $UserMayChangePassword -eq $false }
        Should -Invoke -ModuleName UnderdomeLockdown New-LocalUser -Times 0 -Exactly
    }
}

Describe 'SC-01: la password del cliente non esce mai dalla SecureString (criterio 5)' -Tag 'SC-01' {
    BeforeEach {
        Reset-LockdownState -Root (Join-Path $TestDrive ([guid]::NewGuid().ToString('N')))
        Initialize-LockdownMock
    }

    It 'Set-LsaDefaultPassword chiamato una sola volta con la stessa SecureString usata per l utente' {
        Mock -ModuleName UnderdomeLockdown New-LocalUser {
            $Fake.Created = $Password
            $Fake.Writes.Add("New-LocalUser $Name")
            $Fake.User = [pscustomobject]@{ Name = $Name; SID = 'S-1-5-21-1000-2000-3000-1001'; PasswordExpires = $null; UserMayChangePassword = $false; Enabled = $true }
            $Fake.User
        }

        Invoke-SetLockdown

        Should -Invoke -ModuleName UnderdomeLockdown Set-LsaDefaultPassword -Times 1 -Exactly -ParameterFilter { $Password -is [securestring] }
        $script:Fake.LsaPasswords.Count | Should -Be 1
        [object]::ReferenceEquals($script:Fake.LsaPasswords[0], $script:Fake.Created) | Should -BeTrue
    }

    It 'la password in chiaro non compare nel backup, negli avvisi, nei messaggi né nell output' {
        Mock -ModuleName UnderdomeLockdown Set-LsaDefaultPassword {
            # Solo nel test: si legge il testo per poterlo cercare altrove.
            $Fake.Captured = [System.Net.NetworkCredential]::new('', $Password).Password
            $Fake.Lsa = 'Present'
        }

        $output = @(Invoke-SetLockdown 6>&1 5>&1 4>&1 3>&1 2>&1) | Out-String

        $script:Fake.Captured | Should -Not -BeNullOrEmpty
        $script:Fake.Captured.Length | Should -Be 32
        $output | Should -Not -Match ([regex]::Escape($script:Fake.Captured))
        Get-Content -LiteralPath $script:Fake.BackupPath -Raw | Should -Not -Match ([regex]::Escape($script:Fake.Captured))
        ($script:Fake.Warnings + $script:Fake.Information) -join "`n" | Should -Not -Match ([regex]::Escape($script:Fake.Captured))
        foreach ($value in $script:Fake.Registry.Values) {
            [string]$value.Value | Should -Not -Match ([regex]::Escape($script:Fake.Captured))
        }
    }

    It 'AST: la variabile della password non arriva a output, file, JSON, trascrizioni o programmi esterni' {
        $forbidden = '^(Write-.*|Out-.*|Set-Content|Add-Content|ConvertTo-Json|Export-.*|Start-Transcript|Tee-Object|reg(\.exe)?|net1?(\.exe)?|cmd(\.exe)?|sc(\.exe)?)$'
        $files = @(Get-ChildItem -LiteralPath $script:LockdownFolder -File | Where-Object { $_.Extension -in '.ps1', '.psm1' })
        $files.Count | Should -BeGreaterOrEqual 4
        foreach ($file in $files) {
            $ast = Get-ScriptAst -Path $file.FullName
            $pipelines = $ast.FindAll({ param($n) $n -is [System.Management.Automation.Language.PipelineAst] }, $true)
            foreach ($pipeline in $pipelines) {
                $names = @($pipeline.PipelineElements | Where-Object { $_ -is [System.Management.Automation.Language.CommandAst] } | ForEach-Object { $_.GetCommandName() })
                if (@($names | Where-Object { $_ -match $forbidden }).Count -eq 0) { continue }
                $variables = @($pipeline.FindAll({ param($n) $n -is [System.Management.Automation.Language.VariableExpressionAst] -and $n.VariablePath.UserPath -in @('clientPassword', 'Password') }, $true))
                $variables.Count | Should -Be 0 -Because "$($file.Name), riga $($pipeline.Extent.StartLineNumber): $($pipeline.Extent.Text)"
            }
            $text = Get-Content -LiteralPath $file.FullName -Raw
            $text | Should -Not -Match '(?i)Start-Transcript|ConvertFrom-SecureString|SecureStringToBSTR|PtrToString|NetworkCredential|-AsPlainText'
        }
    }
}

Describe 'AG-05: accesso automatico con ForceAutoLogon, nessuna password in chiaro (criterio 6)' -Tag 'AG-05' {
    BeforeEach {
        Reset-LockdownState -Root (Join-Path $TestDrive ([guid]::NewGuid().ToString('N')))
        Initialize-LockdownMock
    }

    It 'AutoAdminLogon=1, ForceAutoLogon=1, utente e dominio; DefaultPassword e AutoLogonCount eliminati senza salvarne il dato' {
        Set-FakeRegistryValue -Path $script:winlogon -Name 'DefaultPassword' -Kind 'String' -Value 'vecchia-in-chiaro'
        Set-FakeRegistryValue -Path $script:winlogon -Name 'AutoLogonCount' -Kind 'DWord' -Value 2

        Invoke-SetLockdown

        (Get-FakeRegistryValue -Path $script:winlogon -Name 'AutoAdminLogon').Value | Should -Be '1'
        (Get-FakeRegistryValue -Path $script:winlogon -Name 'AutoAdminLogon').Kind | Should -Be 'String'
        (Get-FakeRegistryValue -Path $script:winlogon -Name 'ForceAutoLogon').Value | Should -Be '1'
        (Get-FakeRegistryValue -Path $script:winlogon -Name 'DefaultUserName').Value | Should -Be 'Cliente'
        (Get-FakeRegistryValue -Path $script:winlogon -Name 'DefaultDomainName').Value | Should -Be $env:COMPUTERNAME
        Get-FakeRegistryValue -Path $script:winlogon -Name 'DefaultPassword' | Should -BeNullOrEmpty
        Get-FakeRegistryValue -Path $script:winlogon -Name 'AutoLogonCount' | Should -BeNullOrEmpty
        $backupText = Get-Content -LiteralPath $script:Fake.BackupPath -Raw
        $backupText | Should -Not -Match 'vecchia-in-chiaro'
        $backup = $backupText | ConvertFrom-Json -AsHashtable
        $entry = $backup.Registry["Machine|$($script:LockdownSettings.Winlogon.Path)|DefaultPassword"]
        $entry.Existed | Should -BeTrue
        $entry.Sensitive | Should -BeTrue
        $entry.Value | Should -BeNullOrEmpty
    }

    It 'utente già esistente senza -RotateClientPassword e senza segreto: nessuna voce di Winlogon, avviso' {
        $script:Fake.User = New-FakeUser

        Invoke-SetLockdown

        Should -Invoke -ModuleName UnderdomeLockdown Set-LsaDefaultPassword -Times 0 -Exactly
        Get-FakeRegistryValue -Path $script:winlogon -Name 'AutoAdminLogon' | Should -BeNullOrEmpty
        ($script:Fake.Warnings -join "`n") | Should -Match 'RotateClientPassword'
    }

    It 'utente già esistente con -RotateClientPassword: nuova password SecureString, segreto LSA e Winlogon' {
        $script:Fake.User = New-FakeUser

        Invoke-SetLockdown -Extra @{ RotateClientPassword = $true }

        Should -Invoke -ModuleName UnderdomeLockdown Set-LocalUser -Times 1 -Exactly -ParameterFilter { $Password -is [securestring] }
        Should -Invoke -ModuleName UnderdomeLockdown Set-LsaDefaultPassword -Times 1 -Exactly
        (Get-FakeRegistryValue -Path $script:winlogon -Name 'AutoAdminLogon').Value | Should -Be '1'
    }

    It 'segreto presente ma DefaultUserName di un altro utente: non configura e avvisa' {
        $script:Fake.User = New-FakeUser
        $script:Fake.Lsa = 'Present'
        Set-FakeRegistryValue -Path $script:winlogon -Name 'DefaultUserName' -Kind 'String' -Value 'Max'

        Invoke-SetLockdown

        (Get-FakeRegistryValue -Path $script:winlogon -Name 'DefaultUserName').Value | Should -Be 'Max'
        Get-FakeRegistryValue -Path $script:winlogon -Name 'ForceAutoLogon' | Should -BeNullOrEmpty
    }
}

Describe 'AG-06: shell del cliente nell hive del profilo predefinito, mai HKCU (criterio 7)' -Tag 'AG-06' {
    BeforeEach {
        Reset-LockdownState -Root (Join-Path $TestDrive ([guid]::NewGuid().ToString('N')))
        Initialize-LockdownMock
    }

    It 'Shell = segnaposto sotto HKU\UnderdomeDefault, con load prima e unload dopo' {
        Invoke-SetLockdown

        $value = Get-FakeRegistryValue -Path $script:hkuPolicies -Name 'Shell'
        $value.Value | Should -Be $script:Fake.SessionHost
        $value.Kind | Should -Be 'String'
        $script:Fake.RegExe.Count | Should -Be 2
        $script:Fake.RegExe[0] | Should -BeLike 'load HKU\UnderdomeDefault *NTUSER.DAT'
        $script:Fake.RegExe[1] | Should -Be 'unload HKU\UnderdomeDefault'
        @($script:Fake.Registry.Keys | Where-Object { $_ -match 'HKEY_CURRENT_USER' }).Count | Should -Be 0
    }

    It 'unload chiamato anche se una scrittura nell hive fallisce' {
        $script:Fake.FailOnHkuWrite = $true

        { Invoke-SetLockdown } | Should -Throw -ExpectedMessage '*scrittura fallita*'

        $script:Fake.RegExe | Should -Contain 'unload HKU\UnderdomeDefault'
    }

    It 'chiavi dei criteri dell hive predefinito riportate in sola lettura per gli utenti' {
        Invoke-SetLockdown

        foreach ($key in $script:LockdownSettings.PolicyKeys) {
            $path = "Registry::HKEY_USERS\UnderdomeDefault\$key"
            Test-UdlPolicyKeySddl -Sddl $script:Fake.Acl[$path] -Settings $script:LockdownSettings | Should -BeTrue
        }
        $backup = Get-Content -LiteralPath $script:Fake.BackupPath -Raw | ConvertFrom-Json -AsHashtable
        $backup.KeyAcl.Count | Should -Be $script:LockdownSettings.PolicyKeys.Count
    }

    It 'nessun letterale HKCU: o HKEY_CURRENT_USER negli script e nel modulo' {
        foreach ($file in @(Get-ChildItem -LiteralPath $script:LockdownFolder -File | Where-Object { $_.Extension -in '.ps1', '.psm1', '.psd1' })) {
            Get-Content -LiteralPath $file.FullName -Raw | Should -Not -Match '(?i)HKCU:|HKEY_CURRENT_USER' -Because $file.Name
        }
    }
}

Describe 'AG-13: Scancode Map e voci di macchina scritte (criterio 8)' -Tag 'AG-13' {
    BeforeEach {
        Reset-LockdownState -Root (Join-Path $TestDrive ([guid]::NewGuid().ToString('N')))
        Initialize-LockdownMock
    }

    It 'Scancode Map binaria che annulla LWin e RWin in HKLM' {
        Invoke-SetLockdown

        $map = Get-FakeRegistryValue -Path 'Registry::HKEY_LOCAL_MACHINE\SYSTEM\CurrentControlSet\Control\Keyboard Layout' -Name 'Scancode Map'
        $map.Kind | Should -Be 'Binary'
        (@($map.Value) | ForEach-Object { '{0:X2}' -f [int]$_ }) -join '' | Should -Be '00000000000000000300000000005BE000005CE000000000'
    }

    It 'ogni voce del psd1 è scritta nel suo ambito con il valore atteso' {
        Invoke-SetLockdown

        foreach ($entry in $script:LockdownSettings.RegistryEntries) {
            $path = if ($entry.Scope -eq 'Machine') { "Registry::HKEY_LOCAL_MACHINE\$($entry.Path)" } else { "Registry::HKEY_USERS\UnderdomeDefault\$($entry.Path)" }
            $actual = Get-FakeRegistryValue -Path $path -Name $entry.Name
            if ($entry.ContainsKey('Ensure') -and $entry.Ensure -eq 'Absent') {
                $actual | Should -BeNullOrEmpty -Because $entry.Id
            }
            else {
                $actual.Kind | Should -Be $entry.Type -Because $entry.Id
                [string]$actual.Value | Should -Be ([string]$entry.Value) -Because $entry.Id
            }
        }
    }

    It 'Scancode Map diversa già presente: avviso e valore precedente nel backup' {
        $path = 'Registry::HKEY_LOCAL_MACHINE\SYSTEM\CurrentControlSet\Control\Keyboard Layout'
        Set-FakeRegistryValue -Path $path -Name 'Scancode Map' -Kind 'Binary' -Value ([byte[]](0, 0, 0, 0, 0, 0, 0, 0, 2, 0, 0, 0, 0x1D, 0, 0x3A, 0, 0, 0, 0, 0))

        Invoke-SetLockdown

        ($script:Fake.Warnings -join "`n") | Should -Match 'Scancode Map'
        $backup = Get-Content -LiteralPath $script:Fake.BackupPath -Raw | ConvertFrom-Json -AsHashtable
        $entry = $backup.Registry['Machine|SYSTEM\CurrentControlSet\Control\Keyboard Layout|Scancode Map']
        $entry.Kind | Should -Be 'Binary'
        [Convert]::FromBase64String($entry.Value).Length | Should -Be 20
    }
}

Describe 'SC-12: WebClient disattivato e fermo (criterio 9)' -Tag 'SC-12' {
    BeforeEach {
        Reset-LockdownState -Root (Join-Path $TestDrive ([guid]::NewGuid().ToString('N')))
        Initialize-LockdownMock
    }

    It 'Manual e in esecuzione → Disabled e fermato, tipo precedente nel backup' {
        Invoke-SetLockdown

        Should -Invoke -ModuleName UnderdomeLockdown Set-Service -Times 1 -Exactly -ParameterFilter { $Name -eq 'WebClient' -and $StartupType -eq 'Disabled' }
        Should -Invoke -ModuleName UnderdomeLockdown Stop-Service -Times 1 -Exactly -ParameterFilter { $Name -eq 'WebClient' -and $Force }
        $backup = Get-Content -LiteralPath $script:Fake.BackupPath -Raw | ConvertFrom-Json -AsHashtable
        $backup.Services.WebClient.StartType | Should -Be 'Manual'
    }

    It 'già Disabled e fermo: nessuna modifica; servizio assente: nessun errore' {
        $script:Fake.WebClient.StartType = 'Disabled'
        $script:Fake.WebClient.Status = 'Stopped'
        Invoke-SetLockdown
        Should -Invoke -ModuleName UnderdomeLockdown Set-Service -Times 0 -Exactly
        Should -Invoke -ModuleName UnderdomeLockdown Stop-Service -Times 0 -Exactly

        $script:Fake.WebClient = $null
        { Invoke-SetLockdown } | Should -Not -Throw
    }
}

Describe 'SC-12: browser segnalati, nessuna disinstallazione (criterio 10)' -Tag 'SC-12' {
    BeforeEach {
        Reset-LockdownState -Root (Join-Path $TestDrive ([guid]::NewGuid().ToString('N')))
        Initialize-LockdownMock
    }

    It 'Chrome in App Paths e in Uninstall → avviso con il nome' {
        $script:Fake.AppPaths.Add('chrome.exe')
        $script:Fake.Installed.Add('Google Chrome')

        Invoke-SetLockdown

        $warning = @($script:Fake.Warnings | Where-Object { $_ -match 'Google Chrome' })
        $warning.Count | Should -Be 1
        $warning[0] | Should -Match 'App Paths\\chrome\.exe'
        $warning[0] | Should -Match 'SC-12'
    }

    It 'Edge trovato per percorso noto → avviso che rimanda ad AppLocker (piano 073)' {
        $edge = Join-Path $script:Fake.ProgramFiles 'Microsoft\Edge\Application'
        $null = New-Item -ItemType Directory -Path $edge -Force
        Set-Content -LiteralPath (Join-Path $edge 'msedge.exe') -Value 'finto' -Encoding utf8NoBOM

        Invoke-SetLockdown

        ($script:Fake.Warnings -join "`n") | Should -Match 'Microsoft Edge.*AppLocker'
    }

    It 'il modulo non contiene comandi di disinstallazione' {
        Get-Content -LiteralPath $script:LockdownModulePath -Raw | Should -Not -Match '(?i)Uninstall-Package|msiexec|UninstallString|Remove-AppxPackage'
    }
}

Describe 'SC-06: profilo del cliente già esistente segnalato (piano 072, passo 8)' -Tag 'SC-06' {
    It 'avviso con il percorso del profilo' {
        Reset-LockdownState -Root (Join-Path $TestDrive ([guid]::NewGuid().ToString('N')))
        Initialize-LockdownMock
        $script:Fake.User = New-FakeUser
        $script:Fake.Profile = New-FakeProfile -Loaded $false

        Invoke-SetLockdown -Extra @{ RotateClientPassword = $true }

        ($script:Fake.Warnings -join "`n") | Should -Match 'Profili\\Cliente'
        ($script:Fake.Information -join "`n") | Should -Match 'riavvio'
    }
}

Describe 'AG-13 / SC-02 / SC-04: voci della schermata di accesso e dell esecuzione automatica (piano 080, criterio 1)' -Tag 'AG-13', 'SC-02', 'SC-04' {
    BeforeAll {
        $script:m3 = @(
            @{ Path = 'Registry::HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\System'; Name = 'ShutdownWithoutLogon'; Value = 0 }
            @{ Path = 'Registry::HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\System'; Name = 'DontDisplayLastUserName'; Value = 1 }
            @{ Path = 'Registry::HKEY_LOCAL_MACHINE\SOFTWARE\Policies\Microsoft\Windows\System'; Name = 'EnumerateLocalUsers'; Value = 0 }
            @{ Path = 'Registry::HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\Explorer'; Name = 'NoDriveTypeAutoRun'; Value = 255 }
            @{ Path = 'Registry::HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\Explorer'; Name = 'NoAutorun'; Value = 1 }
        )
    }

    BeforeEach {
        Reset-LockdownState -Root (Join-Path $TestDrive ([guid]::NewGuid().ToString('N')))
        Initialize-LockdownMock
    }

    It 'valori assenti: scritti in HKLM come DWord e salvati nel backup come "assenti"; la seconda esecuzione non scrive' {
        Invoke-SetLockdown

        $backup = Get-Content -LiteralPath $script:Fake.BackupPath -Raw | ConvertFrom-Json -AsHashtable
        foreach ($item in $script:m3) {
            $value = Get-FakeRegistryValue -Path $item.Path -Name $item.Name
            $value.Kind | Should -Be 'DWord' -Because $item.Name
            $value.Value | Should -Be $item.Value -Because $item.Name
            $key = "Machine|$($item.Path -replace '^Registry::HKEY_LOCAL_MACHINE\\', '')|$($item.Name)"
            $backup.Registry.ContainsKey($key) | Should -BeTrue -Because $key
            $backup.Registry[$key].Existed | Should -BeFalse -Because $key
        }
        $script:Fake.Writes.Clear()

        Invoke-SetLockdown

        @($script:Fake.Writes | Where-Object { $_ -match 'ShutdownWithoutLogon|DontDisplayLastUserName|EnumerateLocalUsers|NoDriveTypeAutoRun|NoAutorun' }) | Should -BeNullOrEmpty
    }

    It 'valori già corretti dall inizio: nessuna scrittura di quelle voci' {
        foreach ($item in $script:m3) {
            Set-FakeRegistryValue -Path $item.Path -Name $item.Name -Kind 'DWord' -Value $item.Value
        }

        Invoke-SetLockdown

        @($script:Fake.Writes | Where-Object { $_ -match 'ShutdownWithoutLogon|DontDisplayLastUserName|EnumerateLocalUsers|NoDriveTypeAutoRun|NoAutorun' }) | Should -BeNullOrEmpty
    }

    It 'Remove- le elimina (prima erano assenti)' {
        Invoke-SetLockdown
        Invoke-RemoveLockdown

        foreach ($item in $script:m3) {
            Get-FakeRegistryValue -Path $item.Path -Name $item.Name | Should -BeNullOrEmpty -Because $item.Name
        }
    }
}

Describe 'SC-02: soglia di blocco degli account con secedit (piano 080, criterio 2)' -Tag 'SC-02' {
    BeforeEach {
        Reset-LockdownState -Root (Join-Path $TestDrive ([guid]::NewGuid().ToString('N')))
        Initialize-LockdownMock
    }

    It 'esportazione con LockoutBadCount = 0 → INF con le tre chiavi, un solo /configure, backup con 0; nessun file temporaneo' {
        Invoke-SetLockdown

        @($script:Fake.Secedit | Where-Object { $_ -eq '/configure' }).Count | Should -Be 1
        $script:Fake.SeceditInf.Count | Should -Be 1
        $inf = $script:Fake.SeceditInf[0]
        $inf | Should -Match '(?m)^\[Unicode\]'
        $inf | Should -Match '(?m)^\[System Access\]'
        $inf | Should -Match '(?m)^\[Version\]'
        $inf | Should -Match '(?m)^LockoutBadCount = 10\s*$'
        $inf | Should -Match '(?m)^ResetLockoutCount = 10\s*$'
        $inf | Should -Match '(?m)^LockoutDuration = 10\s*$'
        $inf | Should -Not -Match 'MinimumPasswordAge'
        $backup = Get-Content -LiteralPath $script:Fake.BackupPath -Raw | ConvertFrom-Json -AsHashtable
        $backup.AccountLockout.LockoutBadCount | Should -Be 0
        $backup.AccountLockout.ResetLockoutCount | Should -Be 30
        $backup.AccountLockout.LockoutDuration | Should -Be 30
        $script:Fake.AccountPolicy['LockoutBadCount'] | Should -Be 10
        @(Get-SeceditWorkFolder).Count | Should -Be 0
    }

    It 'valori già attesi → nessun /configure e nessuna voce AccountLockout nel backup' {
        $script:Fake.AccountPolicy = [ordered]@{ LockoutBadCount = 10; ResetLockoutCount = 10; LockoutDuration = 10 }

        Invoke-SetLockdown

        @($script:Fake.Secedit | Where-Object { $_ -eq '/configure' }) | Should -BeNullOrEmpty
        $backup = Get-Content -LiteralPath $script:Fake.BackupPath -Raw | ConvertFrom-Json -AsHashtable
        $backup.ContainsKey('AccountLockout') | Should -BeFalse
        @(Get-SeceditWorkFolder).Count | Should -Be 0
    }

    It 'seconda esecuzione: solo /export, il backup conserva i valori originali' {
        Invoke-SetLockdown
        $script:Fake.Secedit.Clear()

        Invoke-SetLockdown

        $script:Fake.Secedit | Should -Be @('/export')
        (Get-Content -LiteralPath $script:Fake.BackupPath -Raw | ConvertFrom-Json -AsHashtable).AccountLockout.LockoutBadCount | Should -Be 0
    }

    It '/configure che fallisce → errore e file temporanei cancellati' {
        $script:Fake.FailSeceditConfigure = $true

        { Invoke-SetLockdown } | Should -Throw -ExpectedMessage '*secedit /configure fallito*'

        @(Get-SeceditWorkFolder).Count | Should -Be 0
        $script:Fake.AccountPolicy['LockoutBadCount'] | Should -Be 0
    }

    It 'ResetLockoutCount > LockoutDuration nel psd1 → errore prima di qualunque modifica' {
        $broken = $script:LockdownSettings.Clone()
        $broken['AccountLockout'] = @{ LockoutBadCount = 10; LockoutDuration = 10; ResetLockoutCount = 15 }
        Mock Get-UdlSetting { $broken }

        { Invoke-SetLockdown } | Should -Throw -ExpectedMessage '*ResetLockoutCount (15) maggiore di LockoutDuration (10)*'

        $script:Fake.Writes | Should -BeNullOrEmpty
        $script:Fake.Secedit | Should -BeNullOrEmpty
        $script:Fake.BackupPath | Should -Not -Exist
    }
}
