#Requires -Version 7.4
# Test Pester (>= 6.0) di Test-UnderdomeLockdown.ps1 (piano 072, criteri 1, 2, 10).
# REGOLA 6 di CLAUDE.md: lo script gira solo dentro i Mock (LockdownTestSupport.ps1).

BeforeAll {
    . (Join-Path -Path $PSScriptRoot -ChildPath 'LockdownTestSupport.ps1')

    function Invoke-TestLockdown {
        param([hashtable]$Extra = @{})
        $arguments = @{ InstallRoot = $script:Fake.InstallRoot }
        foreach ($key in $Extra.Keys) { $arguments[$key] = $Extra[$key] }
        Set-Variable -Name LASTEXITCODE -Value 0 -Scope Global
        $rows = & $script:TestScript @arguments
        [pscustomobject]@{ Rows = @($rows); ExitCode = $LASTEXITCODE }
    }
}

Describe 'SC-12 / AG-13: verifica dopo il lockdown (criterio 10)' -Tag 'SC-12' {
    BeforeEach {
        Reset-LockdownState -Root (Join-Path $TestDrive ([guid]::NewGuid().ToString('N')))
        Initialize-LockdownMock
        Invoke-SetLockdown
        # Gruppo dei manutentori del piano 079 già creato da Set-UnderdomeAppLocker.ps1 -MaintainerUserName.
        $null = Add-FakeMaintainer
        $script:Fake.Writes.Clear()
        $script:Fake.RegExe.Clear()
    }

    It 'tutto applicato e nessun browser: nessun KO, codice di uscita 0, nessuna scrittura' {
        $result = Invoke-TestLockdown

        @($result.Rows | Where-Object { $_.Esito -eq 'KO' }) | Should -BeNullOrEmpty
        $result.ExitCode | Should -Be 0
        $script:Fake.Writes | Should -BeNullOrEmpty
        $script:Fake.RegExe | Should -Be @("load HKU\UnderdomeDefault $(Join-Path $script:Fake.Root 'Default\NTUSER.DAT')", 'unload HKU\UnderdomeDefault')
    }

    It 'ogni riga ha Voce, Esito e Req; le voci di registro portano il requisito' {
        $result = Invoke-TestLockdown

        foreach ($row in $result.Rows) {
            $row.PSObject.Properties.Name | Should -Be @('Voce', 'Esito', 'Req', 'Dettaglio')
        }
        $shell = @($result.Rows | Where-Object { $_.Voce -like 'DefaultUser:*\Shell' })
        $shell.Count | Should -Be 1
        $shell[0].Req | Should -Be 'AG-06'
        $shell[0].Esito | Should -Be 'OK'
        @($result.Rows | Where-Object { $_.Voce -like '*Scancode Map' })[0].Req | Should -Be 'AG-13'
    }

    It 'Chrome installato → riga KO con il nome e codice di uscita 1' {
        $script:Fake.AppPaths.Add('chrome.exe')

        $result = Invoke-TestLockdown

        $row = @($result.Rows | Where-Object { $_.Voce -eq 'Browser Google Chrome' })
        $row.Count | Should -Be 1
        $row[0].Esito | Should -Be 'KO'
        $row[0].Req | Should -Be 'SC-12'
        $result.ExitCode | Should -Be 1
    }

    It 'Edge installato → AVVISO (ammesso se bloccato da AppLocker, piano 073), codice di uscita 0' {
        $script:Fake.Installed.Add('Microsoft Edge')

        $result = Invoke-TestLockdown

        @($result.Rows | Where-Object { $_.Voce -eq 'Browser Microsoft Edge' })[0].Esito | Should -Be 'AVVISO'
        $result.ExitCode | Should -Be 0
    }

    It 'una voce tornata diversa (Shell cambiata) → KO; segreto LSA assente → KO; WebClient riattivato → KO' {
        Set-FakeRegistryValue -Path "Registry::HKEY_USERS\UnderdomeDefault\$($script:LockdownSettings.Shell.Path)" -Name 'Shell' -Kind 'String' -Value 'explorer.exe'
        $script:Fake.Lsa = 'Absent'
        $script:Fake.WebClient.StartType = 'Manual'

        $result = Invoke-TestLockdown

        @($result.Rows | Where-Object { $_.Voce -like 'DefaultUser:*\Shell' })[0].Esito | Should -Be 'KO'
        @($result.Rows | Where-Object { $_.Voce -like 'Segreto LSA*' })[0].Esito | Should -Be 'KO'
        @($result.Rows | Where-Object { $_.Voce -eq 'Servizio WebClient' })[0].Esito | Should -Be 'KO'
        $result.ExitCode | Should -Be 1
    }

    It 'il valore in chiaro DefaultPassword ricomparso → KO senza mostrarne il contenuto' {
        Set-FakeRegistryValue -Path "Registry::HKEY_LOCAL_MACHINE\$($script:LockdownSettings.Winlogon.Path)" -Name 'DefaultPassword' -Kind 'String' -Value 'segreto-da-non-mostrare'

        $result = Invoke-TestLockdown

        $row = @($result.Rows | Where-Object { $_.Voce -like '*\DefaultPassword' })[0]
        $row.Esito | Should -Be 'KO'
        ($result.Rows | Out-String) | Should -Not -Match 'segreto-da-non-mostrare'
    }

    It 'utente amministratore → KO (SC-01, D-04)' {
        $script:Fake.Members['S-1-5-32-544'].Add([pscustomobject]@{ Name = 'PILOTA\Cliente'; SID = [string]$script:Fake.User.SID })

        $result = Invoke-TestLockdown

        @($result.Rows | Where-Object { $_.Voce -eq 'Utente non amministratore' })[0].Esito | Should -Be 'KO'
        $result.ExitCode | Should -Be 1
    }

    It 'con -WhatIf non monta l hive: voci del cliente NON VERIFICATO' {
        $result = Invoke-TestLockdown -Extra @{ WhatIf = $true }

        $script:Fake.RegExe | Should -BeNullOrEmpty
        @($result.Rows | Where-Object { $_.Voce -like 'DefaultUser:*\Shell' })[0].Esito | Should -Be 'NON VERIFICATO'
    }
}

Describe 'SC-01 / SC-02: gruppo dei manutentori (piano 079, criterio 7)' -Tag 'SC-01', 'SC-02' {
    BeforeEach {
        Reset-LockdownState -Root (Join-Path $TestDrive ([guid]::NewGuid().ToString('N')))
        Initialize-LockdownMock
        Invoke-SetLockdown
        $script:Fake.Writes.Clear()
    }

    It '<Case> → <Voce> KO, codice di uscita 1, nessuna scrittura' -ForEach @(
        @{ Case = 'gruppo assente'; Setup = {}; Voce = 'Gruppo UnderdomeMaintainers' }
        @{ Case = 'nessun amministratore nel gruppo'; Setup = { $null = Add-FakeMaintainer -Administrator $false }; Voce = 'Amministratori in UnderdomeMaintainers' }
        @{ Case = 'solo un amministratore disabilitato'; Setup = { $null = Add-FakeMaintainer -Enabled $false }; Voce = 'Amministratori in UnderdomeMaintainers' }
        @{ Case = 'cliente membro del gruppo'; Setup = { $null = Add-FakeMaintainer; $script:Fake.Members['UnderdomeMaintainers'].Add([pscustomobject]@{ Name = 'PILOTA\Cliente'; SID = [string]$script:Fake.User.SID }) }; Voce = 'Utente non in UnderdomeMaintainers' }
        @{ Case = 'Users nel gruppo (m1)'; Setup = { $null = Add-FakeMaintainer; $script:Fake.Members['UnderdomeMaintainers'].Add([pscustomobject]@{ Name = 'BUILTIN\Users'; SID = 'S-1-5-32-545' }) }; Voce = 'Membri ammessi in UnderdomeMaintainers' }
        @{ Case = 'INTERACTIVE nel gruppo (m1)'; Setup = { $null = Add-FakeMaintainer; $script:Fake.Members['UnderdomeMaintainers'].Add([pscustomobject]@{ Name = 'NT AUTHORITY\INTERACTIVE'; SID = 'S-1-5-4' }) }; Voce = 'Membri ammessi in UnderdomeMaintainers' }
        @{ Case = 'gruppo locale nel gruppo (m1)'; Setup = { $null = Add-FakeMaintainer; $script:Fake.Members['UnderdomeMaintainers'].Add([pscustomobject]@{ Name = 'PILOTA\Altri'; SID = 'S-1-5-21-1000-2000-3000-1030' }) }; Voce = 'Membri ammessi in UnderdomeMaintainers' }
        @{ Case = 'utente disabilitato accanto al gestore (m1)'; Setup = { $null = Add-FakeMaintainer; $null = Add-FakeMaintainer -Name 'Vecchio' -Sid 'S-1-5-21-1000-2000-3000-1004' -Enabled $false }; Voce = 'Membri ammessi in UnderdomeMaintainers' }
        @{ Case = 'cliente membro del gruppo (m1)'; Setup = { $null = Add-FakeMaintainer; $script:Fake.Members['UnderdomeMaintainers'].Add([pscustomobject]@{ Name = 'PILOTA\Cliente'; SID = [string]$script:Fake.User.SID }) }; Voce = 'Membri ammessi in UnderdomeMaintainers' }
    ) {
        . $Setup
        $result = Invoke-TestLockdown

        $row = @($result.Rows | Where-Object { $_.Voce -eq $Voce })
        $row.Count | Should -Be 1
        $row[0].Esito | Should -Be 'KO'
        $row[0].Req | Should -Match 'SC-02'
        $result.ExitCode | Should -Be 1
        $script:Fake.Writes | Should -BeNullOrEmpty
    }

    It 'tutto corretto → quattro righe OK con il nome dell amministratore' {
        $null = Add-FakeMaintainer

        $result = Invoke-TestLockdown

        @($result.Rows | Where-Object { $_.Voce -eq 'Gruppo UnderdomeMaintainers' })[0].Esito | Should -Be 'OK'
        $admins = @($result.Rows | Where-Object { $_.Voce -eq 'Amministratori in UnderdomeMaintainers' })[0]
        $admins.Esito | Should -Be 'OK'
        $admins.Dettaglio | Should -Be 'Gestore'
        $members = @($result.Rows | Where-Object { $_.Voce -eq 'Membri ammessi in UnderdomeMaintainers' })[0]
        $members.Esito | Should -Be 'OK'
        $members.Req | Should -Be 'SC-01, SC-02'
        $client = @($result.Rows | Where-Object { $_.Voce -eq 'Utente non in UnderdomeMaintainers' })[0]
        $client.Esito | Should -Be 'OK'
        $client.Req | Should -Be 'SC-01, SC-02'
    }
}

Describe 'D-15: controlli iniziali di Test- (criterio 2)' -Tag 'D-15' {
    BeforeEach {
        Reset-LockdownState -Root (Join-Path $TestDrive ([guid]::NewGuid().ToString('N')))
        Initialize-LockdownMock
    }

    It '<Case> → errore prima di montare l hive' -ForEach @(
        @{ Case = 'non amministratore'; Setup = { $script:Fake.IsAdmin = $false }; Message = '*amministratore*' }
        @{ Case = 'servizio dell agente assente'; Setup = { $script:Fake.AgentService = $false }; Message = '*Underdome.Agent*' }
    ) {
        . $Setup
        { & $script:TestScript -InstallRoot $script:Fake.InstallRoot } | Should -Throw -ExpectedMessage $Message
        $script:Fake.RegExe | Should -BeNullOrEmpty
    }
}

Describe 'SC-02 / SC-04 / AG-13: verifica delle voci del piano 080 (criteri 1 e 2)' -Tag 'SC-02', 'SC-04', 'AG-13' {
    BeforeEach {
        Reset-LockdownState -Root (Join-Path $TestDrive ([guid]::NewGuid().ToString('N')))
        Initialize-LockdownMock
        Invoke-SetLockdown
        $null = Add-FakeMaintainer
        $script:Fake.Writes.Clear()
        $script:Fake.Secedit.Clear()
    }

    It 'dopo Set-: cinque voci di registro e tre righe della soglia di blocco OK con il requisito; solo /export, nessun file temporaneo' {
        $result = Invoke-TestLockdown

        foreach ($pair in @(@('ShutdownWithoutLogon', 'AG-13'), @('DontDisplayLastUserName', 'SC-02'), @('EnumerateLocalUsers', 'SC-02'), @('NoDriveTypeAutoRun', 'SC-04'), @('NoAutorun', 'SC-04'))) {
            $row = @($result.Rows | Where-Object { $_.Voce -like "Machine:*\$($pair[0])" })
            $row.Count | Should -Be 1 -Because $pair[0]
            $row[0].Esito | Should -Be 'OK' -Because $pair[0]
            $row[0].Req | Should -Be $pair[1] -Because $pair[0]
        }
        $lockout = @($result.Rows | Where-Object { $_.Voce -like 'Blocco degli account:*' })
        $lockout.Count | Should -Be 3
        foreach ($row in $lockout) {
            $row.Esito | Should -Be 'OK' -Because $row.Voce
            $row.Req | Should -Be 'SC-02'
        }
        $result.ExitCode | Should -Be 0
        $script:Fake.Secedit | Should -Be @('/export')
        $script:Fake.Writes | Should -BeNullOrEmpty
        @(Get-SeceditWorkFolder).Count | Should -Be 0
    }

    It 'soglia tornata a 0 e NoAutorun rimossa → KO, codice di uscita 1' {
        $script:Fake.AccountPolicy['LockoutBadCount'] = 0
        $null = $script:Fake.Registry.Remove('Registry::HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\Explorer|NoAutorun')

        $result = Invoke-TestLockdown

        $row = @($result.Rows | Where-Object { $_.Voce -eq 'Blocco degli account: LockoutBadCount' })
        $row[0].Esito | Should -Be 'KO'
        $row[0].Dettaglio | Should -Match 'atteso 10'
        @($result.Rows | Where-Object { $_.Voce -like 'Machine:*\NoAutorun' })[0].Esito | Should -Be 'KO'
        $result.ExitCode | Should -Be 1
    }

    It 'secedit /export che fallisce → tre righe KO con il motivo; nessun file temporaneo' {
        $script:Fake.FailSeceditExport = $true

        $result = Invoke-TestLockdown

        $lockout = @($result.Rows | Where-Object { $_.Voce -like 'Blocco degli account:*' })
        $lockout.Count | Should -Be 3
        @($lockout | Where-Object { $_.Esito -eq 'KO' -and $_.Dettaglio -match 'export fallito' }).Count | Should -Be 3
        $result.ExitCode | Should -Be 1
        @(Get-SeceditWorkFolder).Count | Should -Be 0
    }

    It 'con -WhatIf nessuna lettura con secedit: righe NON VERIFICATO' {
        $result = Invoke-TestLockdown -Extra @{ WhatIf = $true }

        $lockout = @($result.Rows | Where-Object { $_.Voce -like 'Blocco degli account:*' })
        $lockout.Count | Should -Be 3
        @($lockout | Where-Object { $_.Esito -eq 'NON VERIFICATO' }).Count | Should -Be 3
        $script:Fake.Secedit | Should -BeNullOrEmpty
    }
}
